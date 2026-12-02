using iRailTracker.Service;
using iRailTracker.ViewModel;
using Microsoft.Maui.ApplicationModel;

namespace iRailTracker.View;

public partial class AppHome : ContentPage
{
    private readonly AppHomeViewModel _viewModel;
    private bool _isErrorHandlerSubscribed;
    private bool _isScrollHandlerSubscribed;
    private bool _favouriteLoaded;
    private bool _changelogChecked;
    public AppHome()
    {
        InitializeComponent();
        var serviceProvider = MauiProgram.Current;
        if (serviceProvider == null)
        {
            throw new InvalidOperationException("Service provider is not initialized.");
        }
        var viewModel = serviceProvider.GetService<AppHomeViewModel>();
        if (viewModel == null)
        {
            throw new InvalidOperationException("AppHomeViewModel service is not registered.");
        }
        _viewModel = viewModel;
        BindingContext = _viewModel;
    }

    private CancellationTokenSource? _toastCts;
    private DateTime _lastBackPress = DateTime.MinValue;

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AppHomeViewModel.ShowSkeleton))
            return;

        if (_viewModel.ShowSkeleton)
        {
            // Gentle breathing pulse while placeholders are visible.
            new Animation(v => SkeletonPanel.Opacity = 1 - 0.55 * Math.Sin(v * Math.PI), 0, 1)
                .Commit(this, "skeletonPulse", 16, 1100, Easing.Linear, repeat: () => true);
        }
        else
        {
            this.AbortAnimation("skeletonPulse");
            SkeletonPanel.Opacity = 1;
        }
    }

    private async void OnErrorOccurred(object? sender, string errorMessage)
    {
        await ShowToastAsync(errorMessage);
    }

    /// <summary>Shows a transient, non-blocking message at the bottom of the page.</summary>
    private async Task ShowToastAsync(string message)
    {
        _toastCts?.Cancel();
        var cts = _toastCts = new CancellationTokenSource();

        ToastLabel.Text = message;
        ToastBorder.IsVisible = true;
        SemanticScreenReader.Announce(message);

        try
        {
            await ToastBorder.FadeToAsync(1, 180);
            await Task.Delay(TimeSpan.FromSeconds(4.5), cts.Token);
            await ToastBorder.FadeToAsync(0, 220);
            ToastBorder.IsVisible = false;
        }
        catch (TaskCanceledException)
        {
            // A newer toast replaced this one.
        }
    }

    private async void OnMoreTapped(object? sender, TappedEventArgs e)
    {
        var choice = await DisplayActionSheetAsync("iRailTracker", "Cancel", null, "What's new", "About");

        if (choice == "About")
            await Navigation.PushAsync(new AboutPage());
        else if (choice == "What's new")
            await Navigation.PushModalAsync(new NavigationPage(new ChangelogPage()));
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();

        _viewModel.OnAppearing();

        if (!_isErrorHandlerSubscribed)
        {
            _viewModel.ErrorOccurred += OnErrorOccurred;
            _isErrorHandlerSubscribed = true;
        }

        if (!_isScrollHandlerSubscribed)
        {
            _viewModel.ScrollToJourneyRequested += OnScrollToJourneyRequested;
            _isScrollHandlerSubscribed = true;
        }

        var enabled = Preferences.Get(AppPreferences.AutoRefreshEnabled, false);
        var interval = Preferences.Get(AppPreferences.RefreshIntervalSeconds, 30);

        AutoRefreshService.Instance.Start(enabled, interval);

        if (!_favouriteLoaded)
        {
            _favouriteLoaded = true;
            _ = LoadInitialStateAsync();

            // Every app start: look for a newer release in the background (never blocks the UI).
            _ = _viewModel.CheckForUpdateAsync();
        }

        if (!_changelogChecked)
        {
            _changelogChecked = true;
            ShowChangelogIfNeeded();
        }
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        AutoRefreshService.Instance.Stop();

        _viewModel.OnDisappearing();

        if (_isErrorHandlerSubscribed)
        {
            _viewModel.ErrorOccurred -= OnErrorOccurred;
            _isErrorHandlerSubscribed = false;
        }

        if (_isScrollHandlerSubscribed)
        {
            _viewModel.ScrollToJourneyRequested -= OnScrollToJourneyRequested;
            _isScrollHandlerSubscribed = false;
        }
    }

    private void OnScrollToJourneyRequested(object? sender, Model.TrainJourney journey)
    {
        JourneysListView.ScrollTo(journey);
    }

    protected override bool OnBackButtonPressed()
    {
        // Press back twice quickly to leave the app, rather than interrupting with a dialog.
        if (DateTime.UtcNow - _lastBackPress < TimeSpan.FromSeconds(2))
        {
            try
            {
                Application.Current?.Quit();
            }
            catch
            {
#if ANDROID
                Platform.CurrentActivity?.FinishAffinity();
#endif
            }

            return true;
        }

        _lastBackPress = DateTime.UtcNow;
        _ = ShowToastAsync("Press back again to exit");
        return true;
    }

    private async Task LoadInitialStateAsync()
    {
        try
        {
            await _viewModel.LoadFavouriteStationAsync();

            // No favourite to open? Default to the station picker so the page is ready to use.
            if (!_viewModel.IsLocateStationChecked && !_viewModel.IsFindNearbyStationChecked)
                _viewModel.SelectModeCommand.Execute("pick");
        }
        catch (Exception ex)
        {
            await ShowToastAsync($"Couldn't load your favourite station: {ex.Message}");
        }
    }

    private async void ShowChangelogIfNeeded()
    {
        var lastSeen = Preferences.Get(AppPreferences.LastSeenChangelogVersion, string.Empty);
        if (lastSeen == AppInfo.VersionString)
            return;

        await Navigation.PushModalAsync(new NavigationPage(new ChangelogPage()));
    }
}