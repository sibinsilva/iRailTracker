using iRailTracker.ViewModel;

namespace iRailTracker.View;

public partial class AppSettings : ContentPage
{
	private readonly AppSettingsViewModel _viewModel;

	public AppSettings(AppSettingsViewModel viewModel)
	{
		InitializeComponent();
		_viewModel = viewModel;
		BindingContext = viewModel;
	}

	protected override void OnAppearing()
	{
		base.OnAppearing();
		_viewModel.ErrorOccurred += OnErrorOccurred;
	}

	protected override void OnDisappearing()
	{
		base.OnDisappearing();
		_viewModel.ErrorOccurred -= OnErrorOccurred;
	}

	private async void OnErrorOccurred(object? sender, string message)
	{
		await DisplayAlertAsync("Settings", message, "OK");
	}

	private async void OnAddFavouriteClicked(object? sender, EventArgs e)
	{
		var station = await StationPickerPage.PickAsync(
			Navigation,
			_viewModel.StationNames,
			null,
			_viewModel.FavouriteStations);

		if (string.IsNullOrEmpty(station))
			return;

		_viewModel.SelectedStationToAddIndex = _viewModel.StationNames.IndexOf(station);
		_viewModel.AddFavouriteCommand.Execute(null);
	}
}
