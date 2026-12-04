#if SELF_UPDATE
using Android.App;
using Android.Content;
using iRailTracker.Service;

// Lets the app hand a downloaded APK to the system installer. Only in the sideloaded APK: the
// Play Store restricts this permission and doesn't allow apps to update themselves.
[assembly: UsesPermission("android.permission.REQUEST_INSTALL_PACKAGES")]

namespace iRailTracker
{
    /// <summary>Downloads a release APK and opens the system installer on it.</summary>
    public static class AppUpdater
    {
        private const string ApkMimeType = "application/vnd.android.package-archive";
        private const string DownloadIdKey = "update_download_id";
        private const string DownloadTagKey = "update_download_tag";

        private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);

        private static string UpdatesDirectory => Path.Combine(FileSystem.Current.CacheDirectory, "updates");

        private static DownloadManager Downloads =>
            (DownloadManager)Android.App.Application.Context.GetSystemService(Context.DownloadService)!;

        /// <summary>
        /// Downloads the APK with Android's DownloadManager, which keeps going (with its own progress
        /// notification) while the app is in the background or closed, then copies it into the cache
        /// (covered by MAUI's FileProvider) and returns its path. Calling this again for the same
        /// release picks up the download already in progress. Cancelling stops the download.
        /// </summary>
        public static async Task<string> DownloadAsync(ReleaseInfo release, IProgress<double> progress, CancellationToken ct)
        {
            var fileName = $"iRailTracker-{release.Tag}.apk";
            var path = Path.Combine(UpdatesDirectory, fileName);
            if (IsComplete(path, release))
                return path;

            var id = Preferences.Get(DownloadTagKey, string.Empty) == release.Tag ? Preferences.Get(DownloadIdKey, -1L) : -1L;
            if (id < 0 || Query(id) is not { Status: not DownloadStatus.Failed })
                id = Enqueue(release, fileName);

            try
            {
                while (true)
                {
                    ct.ThrowIfCancellationRequested();

                    var state = Query(id) ?? throw new IOException("The download was cancelled.");
                    if (state.Status == DownloadStatus.Failed)
                        throw new IOException($"The download failed (reason {state.Reason}).");

                    var total = state.Total > 0 ? state.Total : release.ApkSize;
                    if (total > 0)
                        progress.Report(Math.Min(1.0, (double)state.Received / total));

                    if (state.Status == DownloadStatus.Successful)
                        break;

                    await Task.Delay(PollInterval, ct);
                }

                await CopyToCacheAsync(id, path, ct);
                if (!IsComplete(path, release))
                {
                    TryDelete(path);
                    throw new IOException("The download was incomplete. Please try again.");
                }
            }
            catch
            {
                Forget(id);
                throw;
            }

            Forget(id);
            return path;
        }

        private static long Enqueue(ReleaseInfo release, string fileName)
        {
            if (Preferences.Get(DownloadIdKey, -1L) is var previous and >= 0)
                Forget(previous);

            var context = Android.App.Application.Context;

            // Only the newest download is ever needed
            if (Directory.Exists(UpdatesDirectory))
                foreach (var old in Directory.EnumerateFiles(UpdatesDirectory))
                    TryDelete(old);
            if (context.GetExternalFilesDir("updates")?.AbsolutePath is { } external && Directory.Exists(external))
                foreach (var old in Directory.EnumerateFiles(external))
                    TryDelete(old);

            var request = new DownloadManager.Request(Android.Net.Uri.Parse(release.ApkUrl)!);
            request.SetTitle($"iRailTracker {release.Version}");
            request.SetMimeType(ApkMimeType);
            request.SetNotificationVisibility(DownloadVisibility.VisibleNotifyCompleted);
            request.SetDestinationInExternalFilesDir(context, "updates", fileName);

            var id = Downloads.Enqueue(request);
            Preferences.Set(DownloadIdKey, id);
            Preferences.Set(DownloadTagKey, release.Tag);
            return id;
        }

        private sealed record DownloadState(DownloadStatus Status, int Reason, long Received, long Total);

        /// <summary>Null when DownloadManager no longer knows the download.</summary>
        private static DownloadState? Query(long id)
        {
            var query = new DownloadManager.Query();
            query.SetFilterById(id);

            using var cursor = Downloads.InvokeQuery(query);
            if (cursor is null || !cursor.MoveToFirst())
                return null;

            long Column(string name) => cursor.GetLong(cursor.GetColumnIndexOrThrow(name));

            return new DownloadState(
                (DownloadStatus)Column(DownloadManager.ColumnStatus),
                (int)Column(DownloadManager.ColumnReason),
                Column(DownloadManager.ColumnBytesDownloadedSoFar),
                Column(DownloadManager.ColumnTotalSizeBytes));
        }

        private static async Task CopyToCacheAsync(long id, string path, CancellationToken ct)
        {
            Directory.CreateDirectory(UpdatesDirectory);

            using var descriptor = Downloads.OpenDownloadedFile(id)
                ?? throw new IOException("The downloaded file is missing.");
            using var input = new Java.IO.FileInputStream(descriptor.FileDescriptor);
            await using var target = File.Create(path);

            var buffer = new byte[81920];
            int read;
            while ((read = await input.ReadAsync(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                await target.WriteAsync(buffer.AsMemory(0, read), ct);
            }
        }

        private static bool IsComplete(string path, ReleaseInfo release) =>
            release.ApkSize > 0 && File.Exists(path) && new FileInfo(path).Length == release.ApkSize;

        /// <summary>Removes the download, its notification and DownloadManager's copy of the file.</summary>
        private static void Forget(long id)
        {
            Downloads.Remove(id);
            Preferences.Remove(DownloadIdKey);
            Preferences.Remove(DownloadTagKey);
        }

        /// <summary>Waits until the app is on screen: Android won't let a background app open the installer.</summary>
        public static async Task WaitForForegroundAsync()
        {
            while (Platform.CurrentActivity is not AndroidX.Activity.ComponentActivity activity ||
                   !activity.Lifecycle.CurrentState.IsAtLeast(AndroidX.Lifecycle.Lifecycle.State.Resumed!))
            {
                await Task.Delay(PollInterval);
            }
        }

        /// <summary>
        /// Opens the system installer on the APK. If installing from this app isn't allowed yet, the
        /// installer itself explains that and links to the setting.
        /// </summary>
        public static void Install(string apkPath)
        {
            var context = Platform.CurrentActivity ?? Android.App.Application.Context;
            var file = new Java.IO.File(apkPath);
            var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(context, context.PackageName + ".fileProvider", file);

            var intent = new Intent(Intent.ActionView);
            intent.SetDataAndType(uri, ApkMimeType);
            intent.AddFlags(ActivityFlags.GrantReadUriPermission);
            if (context is not Activity)
                intent.AddFlags(ActivityFlags.NewTask);

            context.StartActivity(intent);
        }

        /// <summary>False until the user allows "Install unknown apps" for iRailTracker (Android 8+).</summary>
        public static bool CanInstallPackages =>
            !OperatingSystem.IsAndroidVersionAtLeast(26) ||
            Android.App.Application.Context.PackageManager?.CanRequestPackageInstalls() == true;

        private static void TryDelete(string path)
        {
            try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
#endif
