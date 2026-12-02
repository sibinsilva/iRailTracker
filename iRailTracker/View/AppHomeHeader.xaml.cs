using iRailTracker.ViewModel;

namespace iRailTracker.View;

public partial class AppHomeHeader : ContentView
{
	public AppHomeHeader()
	{
		InitializeComponent();
	}

	private async void OnStationFieldTapped(object? sender, TappedEventArgs e)
	{
		if (BindingContext is not AppHomeViewModel viewModel || Navigation is null)
			return;

		var selected = await StationPickerPage.PickAsync(
			Navigation,
			viewModel.StationOptions,
			viewModel.SelectedStation,
			viewModel.FavouriteStations);

		if (string.IsNullOrEmpty(selected))
			return;

		viewModel.SelectedStation = selected;
		viewModel.SearchServiceCommand.Execute(null);
	}
}
