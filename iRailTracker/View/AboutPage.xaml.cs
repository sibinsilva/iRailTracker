namespace iRailTracker.View;

public partial class AboutPage : ContentPage
{
    public AboutPage()
    {
        InitializeComponent();
        VersionLabel.Text = $"Version {AppInfo.VersionString} (Build {AppInfo.BuildString})";
    }

    private async void OnGitHubLinkTapped(object? sender, EventArgs e)
    {
        await Launcher.OpenAsync(new Uri("https://github.com/sibinsilva/iRailTracker"));
    }

    private async void OnCheckForUpdatesClicked(object? sender, EventArgs e)
    {
        CheckUpdateButton.IsEnabled = false;
        UpdateStatusLabel.IsVisible = true;
        UpdateStatusLabel.Text = "Checking...";

        try
        {
            var update = await new Service.UpdateService().CheckAsync(AppInfo.Current.Version);

            if (update is null)
            {
                UpdateStatusLabel.Text = "You're up to date.";
                return;
            }

            UpdateStatusLabel.Text = $"Version {update.Version.ToString(3)} is available.";

            if (await DisplayAlertAsync("Update available", $"Version {update.Version.ToString(3)} is ready to download.", "Download", "Later"))
                await Launcher.OpenAsync(new Uri(update.Url));
        }
        finally
        {
            CheckUpdateButton.IsEnabled = true;
        }
    }
}