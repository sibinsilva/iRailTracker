using iRailTracker.Converters;
using iRailTracker.Model;
using iRailTracker.Service;
using iRailTracker.ViewModel;

namespace iRailTracker.UnitTests.ViewModel;

public class AppHomeViewModelModeTests
{
    private static AppHomeViewModel CreateViewModel() =>
        new(new DataService<List<Station>>
            {
                Data =
                [
                    new() { StationDesc = "Dublin Connolly", StationCode = "CNLLY" },
                    new() { StationDesc = "Cork", StationCode = "CORK" }
                ]
            },
            new DataService<Settings> { Data = new Settings() });

    [Fact]
    public void SelectMode_Pick_ChecksLocateAndUnchecksNearby()
    {
        var vm = CreateViewModel();

        vm.SelectModeCommand.Execute("pick");

        Assert.True(vm.IsLocateStationChecked);
        Assert.False(vm.IsFindNearbyStationChecked);
        Assert.True(vm.IsStationListLoaded);
    }

    [Fact]
    public void SelectMode_PickAfterNearby_SwitchesBack()
    {
        var vm = CreateViewModel();
        vm.IsFindNearbyStationChecked = true;

        vm.SelectModeCommand.Execute("pick");

        Assert.False(vm.IsFindNearbyStationChecked);
        Assert.True(vm.IsLocateStationChecked);
    }

    [Fact]
    public void ShowWelcome_IsTrueUntilSomethingHappens()
    {
        var vm = CreateViewModel();

        Assert.True(vm.ShowWelcome);
        Assert.False(vm.ShowSkeleton);
    }

    [Fact]
    public void ShowSkeleton_RequiresASelectedStationWhileBusy()
    {
        var vm = CreateViewModel();

        vm.IsBusy = true;
        Assert.False(vm.ShowSkeleton);

        vm.SelectedStation = "Cork";
        vm.IsBusy = true;
        Assert.True(vm.ShowSkeleton);
        Assert.False(vm.ShowWelcome);
    }

    [Fact]
    public void SelectedStationDisplay_FallsBackToPrompt()
    {
        var vm = CreateViewModel();
        Assert.False(vm.HasSelectedStation);
        Assert.False(string.IsNullOrWhiteSpace(vm.SelectedStationDisplay));

        vm.SelectedStation = "Cork";

        Assert.Equal("Cork", vm.SelectedStationDisplay);
        Assert.True(vm.HasSelectedStation);
    }

    [Fact]
    public void SelectDirectionCommand_UpdatesSelectedDirection()
    {
        var vm = CreateViewModel();

        vm.SelectDirectionCommand.Execute("Northbound");

        Assert.Equal("Northbound", vm.SelectedDirection);
    }

    [Fact]
    public void BoolToOpacityConverter_DimsWhenFalse()
    {
        var converter = new BoolToOpacityConverter();

        Assert.Equal(1.0, converter.Convert(true, typeof(double), null, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(0.4, converter.Convert(false, typeof(double), null, System.Globalization.CultureInfo.InvariantCulture));
    }
}
