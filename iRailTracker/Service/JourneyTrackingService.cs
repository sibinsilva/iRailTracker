using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.Messaging;
using iRailTracker.Model;
using Plugin.LocalNotification;
using Plugin.LocalNotification.Core.Models;
using Plugin.LocalNotification.Core.Models.AndroidOption;

namespace iRailTracker.Service
{
    public class JourneyTrackingService
    {
        private static JourneyTrackingService? _instance;
        public static JourneyTrackingService Instance =>
            _instance ??= new JourneyTrackingService();

        private const string StorageKey = "tracked_journeys";

        /// <summary>Id of the "Stop tracking" button on the status notification (registered in MauiProgram).</summary>
        public const int StopTrackingActionId = 100;
        private const int FirstNotificationId = 5000;
        private static readonly TimeSpan JourneyEndGrace = TimeSpan.FromMinutes(5);

        /// <summary>What gets saved to Preferences so tracking survives the app being killed.</summary>
        public sealed record TrackedJourneyInfo(string TrainCode, string Origin, string Destination, DateTime TrainDate);

        private sealed class TrackedJourney
        {
            public required TrackedJourneyInfo Info { get; init; }
            public required int NotificationId { get; init; }
            public CancellationTokenSource Cts { get; } = new();
            public string TrainCode => Info.TrainCode;

            /// <summary>Consecutive polls where Irish Rail answered but had no movements for this train.</summary>
            public int EmptyPolls { get; set; }
        }

        private readonly ConcurrentDictionary<string, TrackedJourney> _tracked = new();
        private readonly SemaphoreSlim _serviceLock = new(1, 1);
        private int _nextNotificationId = FirstNotificationId;
        private bool _restored;

        public JourneyTrackingService() { }

        public bool IsTracking(string trainCode) => _tracked.ContainsKey(trainCode);

        /// <summary>True if journeys were saved for resuming (checked by the boot receiver).</summary>
        public static bool HasSavedJourneys() => LoadSaved().Count > 0;

        public Task StartTracking(TrainJourney journey, Settings settings) =>
            StartTracking(new TrackedJourneyInfo(journey.TrainCode, journey.Origin, journey.Destination, journey.TrainDate.Date), settings);

        /// <summary>
        /// Resumes tracking of journeys saved before the app was last closed or killed. Journeys
        /// whose service date is more than a day old are dropped; finished ones stop on their first poll.
        /// </summary>
        public async Task RestoreAsync(Settings settings)
        {
            if (_restored)
                return;
            _restored = true;

            var cutoff = IrishTime.Today.AddDays(-1);
            foreach (var info in LoadSaved().Where(j => j.TrainDate >= cutoff))
                await StartTracking(info, settings);

            Save();
        }

        public async Task StopTracking(string trainCode)
        {
            if (!_tracked.TryRemove(trainCode, out var tracked))
                return;

            tracked.Cts.Cancel();
            Save();
            WeakReferenceMessenger.Default.Send(new TrackingStoppedMessage(trainCode));

            LocalNotificationCenter.Current.Cancel(tracked.NotificationId);

            await _serviceLock.WaitAsync();
            try
            {
                if (_tracked.IsEmpty)
                    await StopForegroundServiceAsync();
            }
            finally
            {
                _serviceLock.Release();
            }
        }

        private async Task StartTracking(TrackedJourneyInfo info, Settings settings)
        {
            var tracked = new TrackedJourney
            {
                Info = info,
                NotificationId = Interlocked.Increment(ref _nextNotificationId)
            };

            if (!_tracked.TryAdd(info.TrainCode, tracked))
                return;

            Save();

            await _serviceLock.WaitAsync();
            try
            {
                if (_tracked.Count == 1)
                    await StartForegroundServiceAsync(tracked);
            }
            finally
            {
                _serviceLock.Release();
            }

            _ = PollLoop(tracked, settings);
        }

        private async Task PollLoop(TrackedJourney tracked, Settings settings)
        {
            try
            {
                var untilNextStop = await PollOnce(tracked, settings);

                while (!tracked.Cts.IsCancellationRequested)
                {
                    var userSeconds = Preferences.Get(AppPreferences.RefreshIntervalSeconds, 30);
                    await Task.Delay(TrackingPollPolicy.NextDelay(untilNextStop, userSeconds), tracked.Cts.Token);
                    untilNextStop = await PollOnce(tracked, settings);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                // A fire-and-forget loop must never crash the app; the next start will retry.
                System.Diagnostics.Debug.WriteLine($"Journey tracking for {tracked.TrainCode} stopped: {ex}");
            }
        }

        /// <summary>Updates the notification; returns how long until the train reaches its next stop, if known.</summary>
        private async Task<TimeSpan?> PollOnce(TrackedJourney tracked, Settings settings)
        {
            if (tracked.Cts.IsCancellationRequested)
                return null;

            var info = tracked.Info;
            var stationService = new StationService();
            var result = await stationService.GetTrainMovementsOrNullAsync(settings, info.TrainCode, info.TrainDate, _ => { });

            // null: the request failed (offline, timeout). Keep tracking and try again next poll.
            if (result is null || tracked.Cts.IsCancellationRequested)
                return null;

            // Empty: the server answered but has nothing for this train - it has finished, or never ran on that date.
            if (result.Count == 0)
            {
                if (TrackingPollPolicy.ShouldGiveUp(++tracked.EmptyPolls))
                    await StopTracking(info.TrainCode);

                return null;
            }

            tracked.EmptyPolls = 0;
            var movements = result;

            var now = IrishTime.Now;

            if (TrainMovementAnalysis.HasJourneyEnded(movements, now, info.TrainDate, JourneyEndGrace))
            {
                await StopTracking(info.TrainCode);
                return null;
            }

            var currentStop = TrainMovementAnalysis.DetermineCurrentStop(movements, now, info.TrainDate);
            var currentLocation = currentStop?.LocationFullName ?? info.Origin;
            var lateMinutes = await GetOfficialDelayMinutes(stationService, settings, info, movements, now);

            if (tracked.Cts.IsCancellationRequested)
                return null;

            await ShowStatusNotification(tracked, currentLocation, lateMinutes);

            if (Preferences.Get(AppPreferences.DelayNotificationsEnabled, false))
            {
                var threshold = Preferences.Get(AppPreferences.DelayNotificationThresholdMinutes, 5);
                var delay = new TrainDelayInfo(info.TrainCode, info.Origin, info.Destination, lateMinutes);
                await DelayNotificationService.Instance.CheckAndNotify(delay, threshold);
            }

            var nextStop = TrainMovementAnalysis.ResolveTimes(movements, info.TrainDate)
                .FirstOrDefault(x => x.EffectiveTime > now);
            return nextStop.EffectiveTime - now;
        }

        /// <summary>
        /// Looks up the train's official, live "Late" value from the departure board of the next
        /// station it hasn't reached yet - the same field and endpoint the Home page cards use, so the
        /// tracking notification always agrees with what's shown there.
        /// </summary>
        private static async Task<int> GetOfficialDelayMinutes(
            StationService stationService, Settings settings, TrackedJourneyInfo info, List<TrainMovement> movements, DateTime now)
        {
            var nextStop = TrainMovementAnalysis.DetermineNextStop(movements, now, info.TrainDate);
            if (nextStop is null)
                return 0;

            var board = await stationService.GetTrainServicesAsync(settings, nextStop.LocationCode, _ => { });
            var match = board.FirstOrDefault(s => s.Traincode.Trim() == info.TrainCode.Trim());

            return match?.Late ?? 0;
        }

        private void Save()
        {
            var infos = _tracked.Values.Select(t => t.Info).ToList();
            Preferences.Set(StorageKey, JsonSerializer.Serialize(infos, TrackingJsonContext.Default.ListTrackedJourneyInfo));
        }

        private static List<TrackedJourneyInfo> LoadSaved()
        {
            var json = Preferences.Get(StorageKey, string.Empty);
            if (string.IsNullOrEmpty(json))
                return [];

            try
            {
                return JsonSerializer.Deserialize(json, TrackingJsonContext.Default.ListTrackedJourneyInfo) ?? [];
            }
            catch (JsonException)
            {
                return [];
            }
        }

        private static NotificationRequest BuildNotification(TrackedJourney tracked, string description) => new()
        {
            NotificationId = tracked.NotificationId,
            Title = $"{tracked.Info.Origin} → {tracked.Info.Destination}",
            Description = description,
            ReturningData = tracked.TrainCode,
            CategoryType = NotificationCategoryType.Status,
            Android =
            {
                ChannelId = "journey_status",
                Ongoing = true,
                OnlyAlertOnce = true,
                AutoCancel = false
            }
        };

        private static async Task ShowStatusNotification(TrackedJourney tracked, string currentLocation, int lateMinutes)
        {
            var statusText = lateMinutes switch
            {
                > 0 => $"Near {currentLocation} · Delayed {lateMinutes} min",
                < 0 => $"Near {currentLocation} · Early by {Math.Abs(lateMinutes)} min",
                _ => $"Near {currentLocation} · On time"
            };

            await LocalNotificationCenter.Current.Show(BuildNotification(tracked, statusText));
        }

        private static async Task StartForegroundServiceAsync(TrackedJourney tracked)
        {
#if ANDROID
            if (LocalNotificationCenter.Current is not IAndroidNotificationService androidService)
                return;

            // Android 15+ limits dataSync foreground services to about 6 hours a day, which a long
            // day of tracking can exceed. specialUse (Android 14+) has no time limit; older
            // versions keep dataSync. Both types are declared in AndroidManifest.xml.
            //
            // Don't use AndroidForegroundServiceType.SpecialUse: Plugin.LocalNotification 14.x defines
            // it as 0x80000000, but Android's value is 0x40000000. The plugin passes the number
            // straight to startForeground(), which rejects it; the plugin swallows that and stops the
            // service, and Android then kills the app for not calling startForeground() in time.
            var serviceType = OperatingSystem.IsAndroidVersionAtLeast(34)
                ? (AndroidForegroundServiceType)(int)global::Android.Content.PM.ForegroundService.TypeSpecialUse
                : AndroidForegroundServiceType.DataSync;

            await androidService.StartForegroundServiceAsync(new AndroidForegroundServiceRequest
            {
                ForegroundServiceType = serviceType,
                Notification = BuildNotification(tracked, "Tracking journey…")
            });
#else
            await Task.CompletedTask;
#endif
        }

        private static async Task StopForegroundServiceAsync()
        {
#if ANDROID
            if (LocalNotificationCenter.Current is IAndroidNotificationService androidService)
                await androidService.StopForegroundServiceAsync();
#else
            await Task.CompletedTask;
#endif
        }
    }

    [JsonSerializable(typeof(List<JourneyTrackingService.TrackedJourneyInfo>))]
    internal partial class TrackingJsonContext : JsonSerializerContext
    {
    }
}
