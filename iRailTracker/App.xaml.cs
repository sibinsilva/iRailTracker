using CommunityToolkit.Mvvm.Messaging;
using iRailTracker.Service;
using iRailTracker.View;
using Microsoft.Extensions.Configuration;
using Plugin.LocalNotification;
using Plugin.LocalNotification.EventArgs;

namespace iRailTracker
{
    public partial class App : Application
    {
        private readonly IConfiguration _config;
        private readonly ConfigLoader _configLoader;
        private readonly DataService<Settings> _settings;

        public App(IConfiguration config, ConfigLoader configLoader, DataService<Settings> settings)
        {
            InitializeComponent();
            _config = config;
            _configLoader = configLoader;
            _settings = settings;

            ApplyTheme(Preferences.Get(AppPreferences.ThemeMode, (int)AppTheme.Unspecified));

            LocalNotificationCenter.Current.NotificationActionTapped += OnNotificationActionTapped;
        }

        /// <summary>Applies the user's theme choice (0 = follow system, 1 = light, 2 = dark).</summary>
        public static void ApplyTheme(int mode)
        {
            if (Current is null)
                return;

            Current.UserAppTheme = mode switch
            {
                (int)AppTheme.Light => AppTheme.Light,
                (int)AppTheme.Dark => AppTheme.Dark,
                _ => AppTheme.Unspecified
            };
        }

        protected override Window CreateWindow(IActivationState? activationState)
        {
            var startPage = new StartPage();
            var window = new Window(startPage);

            // Hand the window over directly: with a cached station list start-up can finish before CreateWindow
            // returns, so looking it up through Application.Windows would find nothing yet.
            InitializeAsync(startPage, window).ContinueWith(
                task => System.Diagnostics.Debug.WriteLine($"App start-up failed: {task.Exception}"),
                TaskContinuationOptions.OnlyOnFaulted);
            return window;
        }

        private async Task InitializeAsync(StartPage startPage, Window window)
        {
            // Keep trying until we have stations (from the network or the offline cache); the user decides when to retry.
            while (true)
            {
                startPage.ShowLoading();

                string? error = null;
                var loaded = await _configLoader.LoadSettingsAsync(_config, message => error = message);

                if (loaded)
                    break;

                await startPage.WaitForRetryAsync(error ?? "Something went wrong while starting the app.");
            }

            window.Page = new NavigationPage(new AppHome());

            try
            {
                await JourneyTrackingService.Instance.RestoreAsync(_settings.Data);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Restoring tracked journeys failed: {ex.Message}");
            }

            var launchDetails = LocalNotificationCenter.LaunchNotificationDetails;
            if (launchDetails is { DidNotificationLaunchApp: true })
                HandleNotificationTap(launchDetails.Request?.ReturningData);
        }

        private void OnNotificationActionTapped(NotificationActionEventArgs e)
        {
            if (e.IsTapped)
                HandleNotificationTap(e.Request?.ReturningData);
        }

        private void HandleNotificationTap(string? trainCode)
        {
            if (string.IsNullOrEmpty(trainCode))
                return;

            MainThread.BeginInvokeOnMainThread(async () =>
            {
                var nav = Windows.Count > 0 ? Windows[0].Page?.Navigation : null;
                if (nav is null)
                    return;

                while (nav.ModalStack.Count > 0)
                    await nav.PopModalAsync(false);

                while (nav.NavigationStack.Count > 1)
                    await nav.PopAsync(false);

                WeakReferenceMessenger.Default.Send(new NavigateToTrackedJourneyMessage(trainCode));
            });
        }
    }
}
