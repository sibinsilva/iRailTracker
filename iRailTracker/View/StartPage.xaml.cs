namespace iRailTracker.View;

public partial class StartPage : ContentPage
{
    private TaskCompletionSource? _retry;

    public StartPage()
    {
        InitializeComponent();
    }

    public void ShowLoading()
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            ErrorPanel.IsVisible = false;
            LoadingPanel.IsVisible = true;
        });
    }

    /// <summary>Shows the error and completes when the user taps "Try again".</summary>
    public Task WaitForRetryAsync(string message)
    {
        var retry = _retry = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        MainThread.BeginInvokeOnMainThread(() =>
        {
            ErrorLabel.Text = message;
            LoadingPanel.IsVisible = false;
            ErrorPanel.IsVisible = true;
            SemanticScreenReader.Announce(message);
        });

        return retry.Task;
    }

    private void OnRetryClicked(object? sender, EventArgs e) => _retry?.TrySetResult();
}
