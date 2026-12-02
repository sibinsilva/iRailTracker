using System.Collections.Concurrent;
using System.Text.Json;
using iRailTracker.Model;
using Plugin.LocalNotification;
using Plugin.LocalNotification.Core.Models;
using Plugin.LocalNotification.Core.Models.AndroidOption;

namespace iRailTracker.Service
{
    public class JourneyTrackingService
    {
        private const int MinimumPollSeconds = 15;
        private const int MaximumBackoffSeconds = 120;
        private static readonly TimeSpan BoardCacheDuration = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan ArrivalGrace = TimeSpan.FromMinutes(5);

        private static JourneyTrackingService? _instance;
        public static JourneyTrackingService Instance =>
            _instance ??= new JourneyTrackingService();

        private sealed class TrackedJourney
        {
            public required string TrainCode { get; init; }
            public required string Origin { get; init; }
            public required string Destination { get; init; }
            public required int NotificationId { get; init; }
            public string? TrainDate { get; init; }
            public int EmptyPolls { get; set; }
            public CancellationTokenSource Cts { get; } = new();
        }

        private sealed record PersistedJourney(string TrainCode, string Origin, string Destination, string? TrainDate = null);

        private readonly ConcurrentDictionary<string, TrackedJourney> _tracked = new();
        private readonly ConcurrentDictionary<string, (DateTime FetchedAt, List<StationData> Board)> _boardCache = new();
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly StationService _stationService;
        private readonly ConcurrentDictionary<string, byte> _arrivalNotified = new();
        private int _nextNotificationId = 5000;
        private string? _foregroundOwner;

        public JourneyTrackingService() : this(new StationService()) { }

        public JourneyTrackingService(StationService stationService)
        {
            _stationService = stationService;
        }

        /// <summary>Raised on any thread whenever the set of tracked trains changes.</summary>
        public event EventHandler? TrackingChanged;

        public bool IsTracking(string trainCode) => _tracked.ContainsKey(trainCode);

        public IReadOnlyCollection<string> TrackedTrainCodes => _tracked.Keys.ToList();

        public async Task StartTracking(TrainJourney journey, Settings settings)
        {
            await StartTracking(journey.TrainCode, journey.Origin, journey.Destination, settings, journey.TrainDate);
        }

        public async Task StartTracking(string trainCode, string origin, string destination, Settings settings, string? trainDate = null)
        {
            TrackedJourney tracked;

            await _gate.WaitAsync();
            try
            {
                if (_tracked.ContainsKey(trainCode))
                    return;

                tracked = new TrackedJourney
                {
                    TrainCode = trainCode,
                    Origin = origin,
                    Destination = destination,
                    TrainDate = trainDate,
                    NotificationId = Interlocked.Increment(ref _nextNotificationId)
                };
                _tracked[trainCode] = tracked;

                if (_foregroundOwner is null)
                {
                    _foregroundOwner = trainCode;
                    await StartForegroundServiceAsync(tracked);
                }

                Persist();
            }
            finally
            {
                _gate.Release();
            }

            TrackingChanged?.Invoke(this, EventArgs.Empty);
            _ = Task.Run(() => PollLoop(tracked, settings));
        }

        public async Task StopTracking(string trainCode)
        {
            await _gate.WaitAsync();
            try
            {
                if (!_tracked.TryRemove(trainCode, out var tracked))
                    return;

                tracked.Cts.Cancel();
                _arrivalNotified.TryRemove(trainCode, out _);
                LocalNotificationCenter.Current.Cancel(tracked.NotificationId);

                if (_foregroundOwner == trainCode)
                {
                    _foregroundOwner = null;
                    await StopForegroundServiceAsync();

                    // Hand the foreground service to another tracked train so the app keeps running in the background.
                    var next = _tracked.Values.FirstOrDefault();
                    if (next is not null)
                    {
                        _foregroundOwner = next.TrainCode;
                        await StartForegroundServiceAsync(next);
                    }
                }

                Persist();
            }
            finally
            {
                _gate.Release();
            }

            TrackingChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Re-starts tracking for journeys that were being tracked when the app was last closed.
        /// Trains that have since finished are dropped by their first poll.
        /// </summary>
        public async Task RestoreAsync(Settings settings)
        {
            var json = Preferences.Get(AppPreferences.TrackedJourneys, string.Empty);
            if (string.IsNullOrEmpty(json))
                return;

            List<PersistedJourney>? saved;
            try
            {
                saved = JsonSerializer.Deserialize<List<PersistedJourney>>(json);
            }
            catch (JsonException)
            {
                Preferences.Remove(AppPreferences.TrackedJourneys);
                return;
            }

            foreach (var journey in saved ?? [])
            {
                // A journey from an earlier day can only be finished; don't resurrect it.
                if (DateTime.TryParseExact(journey.TrainDate, "dd MMM yyyy", System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out var serviceDate) &&
                    serviceDate.Date < DateTime.Today.AddDays(-1))
                {
                    continue;
                }

                await StartTracking(journey.TrainCode, journey.Origin, journey.Destination, settings, journey.TrainDate);
            }

        }

        private void Persist()
        {
            var snapshot = _tracked.Values
                .Select(t => new PersistedJourney(t.TrainCode, t.Origin, t.Destination, t.TrainDate))
                .ToList();

            if (snapshot.Count == 0)
                Preferences.Remove(AppPreferences.TrackedJourneys);
            else
                Preferences.Set(AppPreferences.TrackedJourneys, JsonSerializer.Serialize(snapshot));
        }

        private async Task PollLoop(TrackedJourney tracked, Settings settings)
        {
            var failures = 0;
            var token = tracked.Cts.Token;

            try
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        await PollOnce(tracked, settings);
                        failures = 0;
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        failures++;
                        System.Diagnostics.Debug.WriteLine($"Tracking poll failed for {tracked.TrainCode}: {ex.Message}");
                        await TryShowStatusAsync(tracked, "Connection lost · retrying…");
                    }

                    // Re-read the interval every iteration so settings changes apply to trains already being tracked.
                    var interval = Math.Max(Preferences.Get(AppPreferences.RefreshIntervalSeconds, 30), MinimumPollSeconds);
                    var delay = failures == 0
                        ? interval
                        : Math.Min(interval * (1 << Math.Min(failures, 3)), MaximumBackoffSeconds);

                    await Task.Delay(TimeSpan.FromSeconds(delay), token);
                }
            }
            catch (OperationCanceledException)
            {
                // Tracking was stopped.
            }
        }

        private async Task PollOnce(TrackedJourney tracked, Settings settings)
        {
            if (tracked.Cts.IsCancellationRequested)
                return;

            // Network/parse failures throw (the poll loop backs off and retries). An empty list means the server
            // answered but has no movements for this train - it has finished, or never existed for that date.
            var movements = await _stationService.GetTrainMovementsOrThrowAsync(settings, tracked.TrainCode, _ => { }, tracked.TrainDate);

            if (movements.Count == 0)
            {
                if (++tracked.EmptyPolls >= 3)
                    await StopTracking(tracked.TrainCode);

                return;
            }

            tracked.EmptyPolls = 0;

            if (tracked.Cts.IsCancellationRequested)
                return;

            var destinationStop = movements.FirstOrDefault(m => m.LocationType == "D");

            if (destinationStop is not null &&
                TrainMovementAnalysis.HasArrivedAndDeparted(destinationStop.ExpectedArrival, DateTime.Now, ArrivalGrace))
            {
                await StopTracking(tracked.TrainCode);
                return;
            }

            var currentStop = TrainMovementAnalysis.DetermineCurrentStop(movements, DateTime.Now);
            var currentLocation = currentStop?.LocationFullName ?? tracked.Origin;
            var lateMinutes = await GetOfficialDelayMinutes(settings, tracked, movements);

            if (tracked.Cts.IsCancellationRequested)
                return;

            await ShowStatusNotification(tracked, currentLocation, lateMinutes);

            // One-off heads-up when the destination is the next stop.
            var nextStop = TrainMovementAnalysis.DetermineNextStop(movements, DateTime.Now);
            if (nextStop?.LocationType == "D" &&
                Preferences.Get(AppPreferences.ArrivalAlertsEnabled, true) &&
                _arrivalNotified.TryAdd(tracked.TrainCode, 0))
            {
                await ShowArrivalNotification(tracked);
            }

            if (Preferences.Get(AppPreferences.DelayNotificationsEnabled, false))
            {
                var threshold = Preferences.Get(AppPreferences.DelayNotificationThresholdMinutes, 5);
                var delay = new TrainDelayInfo(tracked.TrainCode, tracked.Origin, tracked.Destination, lateMinutes);
                await DelayNotificationService.Instance.CheckAndNotify(delay, threshold);
            }
        }

        /// <summary>
        /// Looks up the train's official, live "Late" value from the departure board of the next
        /// station it hasn't reached yet - the same field and endpoint the Home page cards use, so the
        /// tracking notification always agrees with what's shown there. Boards are cached briefly so
        /// several trains approaching the same station share one request.
        /// </summary>
        private async Task<int> GetOfficialDelayMinutes(Settings settings, TrackedJourney tracked, List<TrainMovement> movements)
        {
            var nextStop = TrainMovementAnalysis.DetermineNextStop(movements, DateTime.Now);
            if (nextStop is null)
                return 0;

            var board = await GetBoardAsync(settings, nextStop.LocationCode);
            var match = board.FirstOrDefault(s => s.Traincode.Trim() == tracked.TrainCode.Trim());

            return match?.Late ?? 0;
        }

        private async Task<List<StationData>> GetBoardAsync(Settings settings, string stationCode)
        {
            if (_boardCache.TryGetValue(stationCode, out var cached) &&
                DateTime.UtcNow - cached.FetchedAt < BoardCacheDuration)
            {
                return cached.Board;
            }

            var board = await _stationService.GetTrainServicesAsync(settings, stationCode, _ => { });
            _boardCache[stationCode] = (DateTime.UtcNow, board);
            return board;
        }

        private static string FormatStatus(string currentLocation, int lateMinutes) => lateMinutes switch
        {
            > 0 => $"Near {currentLocation} · Delayed {lateMinutes} min",
            < 0 => $"Near {currentLocation} · Early by {Math.Abs(lateMinutes)} min",
            _ => $"Near {currentLocation} · On time"
        };

        private static Task ShowStatusNotification(TrackedJourney tracked, string currentLocation, int lateMinutes) =>
            ShowNotification(tracked, FormatStatus(currentLocation, lateMinutes));

        private static async Task TryShowStatusAsync(TrackedJourney tracked, string text)
        {
            try
            {
                if (!tracked.Cts.IsCancellationRequested)
                    await ShowNotification(tracked, text);
            }
            catch
            {
                // Best effort only.
            }
        }

        private static async Task ShowArrivalNotification(TrackedJourney tracked)
        {
            var notification = new NotificationRequest
            {
                NotificationId = tracked.NotificationId + 100000,
                Title = "Arriving soon",
                Description = $"{tracked.Destination} is your next stop.",
                ReturningData = tracked.TrainCode
            };

            await LocalNotificationCenter.Current.Show(notification);
        }

        private static async Task ShowNotification(TrackedJourney tracked, string description)
        {
            var notification = new NotificationRequest
            {
                NotificationId = tracked.NotificationId,
                Title = $"{tracked.Origin} → {tracked.Destination}",
                Description = description,
                ReturningData = tracked.TrainCode,
                Android =
                {
                    ChannelId = "journey_tracking",
                    Ongoing = true,
                    AutoCancel = false
                }
            };

            await LocalNotificationCenter.Current.Show(notification);
        }

        private static async Task StartForegroundServiceAsync(TrackedJourney tracked)
        {
#if ANDROID
            if (LocalNotificationCenter.Current is not IAndroidNotificationService androidService)
                return;

            await androidService.StartForegroundServiceAsync(new AndroidForegroundServiceRequest
            {
                ForegroundServiceType = AndroidForegroundServiceType.DataSync,
                Notification = new NotificationRequest
                {
                    NotificationId = tracked.NotificationId,
                    Title = $"{tracked.Origin} → {tracked.Destination}",
                    Description = "Tracking journey…",
                    ReturningData = tracked.TrainCode,
                    Android =
                    {
                        ChannelId = "journey_tracking",
                        Ongoing = true,
                        AutoCancel = false
                    }
                }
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
}
