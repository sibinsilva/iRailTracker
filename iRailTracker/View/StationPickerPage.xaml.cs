namespace iRailTracker.View;

/// <summary>A searchable full-screen station chooser, shown modally.</summary>
public partial class StationPickerPage : ContentPage
{
    private sealed record StationItem(string Name, bool IsFavourite);

    private readonly List<StationItem> _all;
    private readonly TaskCompletionSource<string?> _result = new();

    private StationPickerPage(IEnumerable<string> stations, IEnumerable<string> favourites)
    {
        InitializeComponent();

        var favouriteSet = new HashSet<string>(favourites);

        // Favourites float to the top, the rest stay alphabetical.
        _all = stations
            .Select(name => new StationItem(name, favouriteSet.Contains(name)))
            .OrderByDescending(item => item.IsFavourite)
            .ThenBy(item => item.Name)
            .ToList();

        StationList.ItemsSource = _all;
    }

    /// <summary>Shows the picker and returns the chosen station, or <c>null</c> if it was dismissed.</summary>
    public static async Task<string?> PickAsync(
        INavigation navigation,
        IEnumerable<string> stations,
        string? current,
        IEnumerable<string> favourites)
    {
        var page = new StationPickerPage(stations, favourites);
        await navigation.PushModalAsync(page);

        var chosen = await page._result.Task;

        if (navigation.ModalStack.Contains(page))
            await navigation.PopModalAsync();

        return chosen;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        SearchEntry.Focus();
    }

    protected override bool OnBackButtonPressed()
    {
        _result.TrySetResult(null);
        return true;
    }

    private void OnCloseTapped(object? sender, TappedEventArgs e) => _result.TrySetResult(null);

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs e)
    {
        var query = e.NewTextValue?.Trim();

        StationList.ItemsSource = string.IsNullOrEmpty(query)
            ? _all
            : _all.Where(item => item.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private void OnStationSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (e.CurrentSelection.FirstOrDefault() is StationItem item)
            _result.TrySetResult(item.Name);
    }
}
