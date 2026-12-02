namespace iRailTracker.View;

public partial class ChangelogPage : ContentPage
{
    private static readonly List<ChangelogEntry> Entries =
    [
        new("Latest update", [
            "A fresh, modern look with light and dark themes",
            "Searchable station picker and a one-tap favourite star",
            "Filter departures by direction",
            "Journey tracking now survives app restarts and reconnects after signal loss",
            "Start-up works offline using the last known station list",
        ]),
        new("2.0", [
            "Live train tracking with interactive map",
            "Favourite station quick access",
            "Auto-refresh for real-time updates",
            "Configurable refresh intervals",
        ]),
        new("1.0", [
            "Initial release",
        ]),
    ];

    public ChangelogPage()
    {
        InitializeComponent();
        VersionLabel.Text = $"Version {AppInfo.VersionString}";
        BuildChangelogUI();
    }

    private void BuildChangelogUI()
    {
        foreach (var entry in Entries)
        {
            var card = new VerticalStackLayout { Spacing = 8 };

            card.Children.Add(new Label
            {
                Text = char.IsDigit(entry.Version[0]) ? $"Version {entry.Version}" : entry.Version,
                FontFamily = "OpenSansSemibold",
                FontSize = 16,
            });

            foreach (var item in entry.Items)
            {
                // A Grid (not a stack) so long lines wrap instead of running off the card.
                var row = new Grid
                {
                    ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star)],
                    ColumnSpacing = 10,
                };
                row.Add(new Label
                {
                    Text = "•",
                    FontSize = 14,
                    VerticalOptions = LayoutOptions.Start,
                    TextColor = (Color)Application.Current!.Resources["Primary"],
                }, 0);
                row.Add(new Label { Text = item, FontSize = 14, LineBreakMode = LineBreakMode.WordWrap }, 1);
                card.Children.Add(row);
            }

            var border = new Border
            {
                Style = (Style)Application.Current!.Resources["Card"],
                Content = card,
            };

            ChangelogEntries.Children.Add(border);
        }
    }

    private async void OnDismissClicked(object? sender, EventArgs e)
    {
        Preferences.Set(AppPreferences.LastSeenChangelogVersion, AppInfo.VersionString);
        await Navigation.PopModalAsync();
    }

    private record ChangelogEntry(string Version, string[] Items);
}
