using iRailTracker.Model;
using iRailTracker.Service;
using Mapsui;
using Mapsui.Layers;
using Mapsui.Projections;
using Mapsui.Tiling;
using MapsuiBrush = Mapsui.Styles.Brush;
using MapsuiColor = Mapsui.Styles.Color;
using MapsuiMap = Mapsui.Map;
using MapsuiSymbolStyle = Mapsui.Styles.SymbolStyle;

namespace iRailTracker.View;

public partial class TrainLiveStatusPage : ContentPage
{
    private readonly IReadOnlyList<Station> _stations;
    private IDispatcherTimer? _blinkTimer;
    private MemoryLayer? _currentStationLayer;
    private bool _mapBuilt;

    public TrainLiveStatusPage(TrainJourney journey, IReadOnlyList<Station> stations)
    {
        InitializeComponent();
        BindingContext = journey;
        _stations = stations;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        if (BindingContext is not TrainJourney journey)
            return;

        TrainMapControl.Info -= OnMapInfo;
        TrainMapControl.Info += OnMapInfo;

        OfflineBanner.IsVisible = Connectivity.Current.NetworkAccess != NetworkAccess.Internet;

        // The map is only built once; returning to the page just resumes the blinking marker.
        if (_mapBuilt)
        {
            StartBlinking();
            return;
        }
        _mapBuilt = true;

        var map = TrainMapControl.Map;
        // OpenStreetMap's tile servers reject anonymous clients (HTTP 403); the policy requires an identifying User-Agent.
        map.Layers.Add(OpenStreetMap.CreateTileLayer($"iRailTracker/{AppInfo.VersionString} (+https://github.com/sibinsilva/iRailTracker)"));

        var allPoints = new List<MPoint>();
        var movements = await FetchMovementsAsync(journey.TrainCode, journey.TrainDate);

        if (movements.Count > 0)
        {
            ShowProgress(movements);

            foreach (var movement in movements.OrderBy(m => m.LocationOrder))
            {
                var station = FindStation(movement.LocationCode);
                if (station is null)
                    continue;

                var (x, y) = SphericalMercator.FromLonLat(
                    station.StationLongitude, station.StationLatitude);
                var point = new MPoint(x, y);
                allPoints.Add(point);

                bool isOrigin = movement.LocationType == "O";
                bool isDestination = movement.LocationType == "D";
                bool isCurrent = !string.IsNullOrWhiteSpace(journey.LastLocation) &&
                    IsCurrentStation(movement.LocationFullName, journey.LastLocation);

                if (isCurrent)
                    AddCurrentStationPin(point, map);

                var color = isOrigin ? new MapsuiColor(34, 139, 34)
                          : isDestination ? new MapsuiColor(220, 20, 60)
                          : new MapsuiColor(65, 105, 225);
                var scale = (isOrigin || isDestination) ? 0.45 : 0.25;
                AddStationPin(point, movement.LocationFullName, color, scale, map, movement);
            }
        }
        else
        {
            AddFallbackPin(journey.Origin, new MapsuiColor(34, 139, 34), 0.45, map, allPoints);
            AddFallbackPin(journey.Destination, new MapsuiColor(220, 20, 60), 0.45, map, allPoints);

            if (!string.IsNullOrWhiteSpace(journey.LastLocation))
            {
                var station = FindStation(journey.LastLocation);
                if (station is not null)
                {
                    var (x, y) = SphericalMercator.FromLonLat(
                        station.StationLongitude, station.StationLatitude);
                    var point = new MPoint(x, y);
                    allPoints.Add(point);
                    AddCurrentStationPin(point, map);
                }
            }
        }

        if (allPoints.Count == 0)
            return;

        var extent = new MRect(
            allPoints.Min(p => p.X), allPoints.Min(p => p.Y),
            allPoints.Max(p => p.X), allPoints.Max(p => p.Y));
        // Pad the box so end pins aren't jammed against the edge (and a single point doesn't zoom to nothing).
        map.Navigator.ZoomToBox(extent.Grow(Math.Max(extent.Width, extent.Height) * 0.12 + 1500), MBoxFit.Fit);

        StartBlinking();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        StopBlinking();
        TrainMapControl.Info -= OnMapInfo;
    }

    private void OnMapInfo(object? sender, MapInfoEventArgs e)
    {
        var mapInfo = e.GetMapInfo?.Invoke(TrainMapControl.Map.Layers);
        var feature = mapInfo?.Feature;

        if (feature is null)
        {
            PinInfoOverlay.IsVisible = false;
            return;
        }

        var label = feature["Label"]?.ToString();
        if (string.IsNullOrWhiteSpace(label) || label == "Current")
        {
            PinInfoOverlay.IsVisible = false;
            return;
        }

        PinStationLabel.Text = label;

        var locationType = feature["LocationType"]?.ToString();
        var arrival = feature["ExpectedArrival"]?.ToString();
        var departure = feature["ExpectedDeparture"]?.ToString();

        var details = locationType switch
        {
            "O" => !string.IsNullOrWhiteSpace(departure) ? $"Dep: {departure}" : "Origin",
            "D" => !string.IsNullOrWhiteSpace(arrival) ? $"Arr: {arrival}" : "Destination",
            _ => FormatArrivalDeparture(arrival, departure)
        };

        PinArrivalLabel.Text = details;
        PinInfoOverlay.IsVisible = true;
    }

    /// <summary>Shows "Stop 5 of 12 - Next: Dalkey" and a progress bar from the train's movement list.</summary>
    private void ShowProgress(List<TrainMovement> movements)
    {
        var stops = movements
            .Where(m => !string.IsNullOrWhiteSpace(m.LocationFullName) && m.LocationType != "T")
            .OrderBy(m => m.LocationOrder)
            .ToList();

        if (stops.Count < 2)
            return;

        var now = DateTime.Now;
        var current = TrainMovementAnalysis.DetermineCurrentStop(stops, now);
        var next = TrainMovementAnalysis.DetermineNextStop(stops, now);
        var index = current is null ? 0 : stops.IndexOf(current);

        ProgressLabel.Text = next is null
            ? $"Journey complete - {stops[^1].LocationFullName}"
            : $"Stop {index + 1} of {stops.Count} - Next: {next.LocationFullName}";
        JourneyProgress.Progress = next is null ? 1 : (double)(index + 1) / stops.Count;
        ProgressLabel.IsVisible = true;
        JourneyProgress.IsVisible = true;
    }

    private static string FormatArrivalDeparture(string? arrival, string? departure)
    {
        bool hasArr = !string.IsNullOrWhiteSpace(arrival);
        bool hasDep = !string.IsNullOrWhiteSpace(departure);

        return (hasArr, hasDep) switch
        {
            (true, true) => $"Arr: {arrival}  Dep: {departure}",
            (true, false) => $"Arr: {arrival}",
            (false, true) => $"Dep: {departure}",
            _ => string.Empty
        };
    }

    private async Task<List<TrainMovement>> FetchMovementsAsync(string trainCode, string trainDate)
    {
        try
        {
            var settingsService = MauiProgram.Current?.GetService<DataService<Settings>>();
            if (settingsService?.Data is null)
                return [];

            var stationService = MauiProgram.Current?.GetService<StationService>() ?? new StationService();
            return await stationService.GetTrainMovementsAsync(
                settingsService.Data, trainCode, _ => { }, trainDate);
        }
        catch
        {
            return [];
        }
    }

    private static void AddStationPin(MPoint point, string label, MapsuiColor color, double scale, MapsuiMap map, TrainMovement? movement = null)
    {
        var feature = new PointFeature(point);
        feature["Label"] = label;

        if (movement is not null)
        {
            feature["ExpectedArrival"] = movement.ExpectedArrival;
            feature["ExpectedDeparture"] = movement.ExpectedDeparture;
            feature["LocationType"] = movement.LocationType;
        }

        var layer = new MemoryLayer
        {
            Name = $"Stop_{label}",
            Features = [feature],
            Style = new MapsuiSymbolStyle
            {
                SymbolScale = scale,
                Fill = new MapsuiBrush(color),
            }
        };
        map.Layers.Add(layer);
    }

    private void AddCurrentStationPin(MPoint point, MapsuiMap map)
    {
        var feature = new PointFeature(point);
        feature["Label"] = "Current";

        _currentStationLayer = new MemoryLayer
        {
            Name = "CurrentStation",
            Features = [feature],
            Style = new MapsuiSymbolStyle
            {
                SymbolScale = 0.6,
                Fill = new MapsuiBrush(new MapsuiColor(255, 165, 0)),
            }
        };
        map.Layers.Add(_currentStationLayer);
    }

    private void AddFallbackPin(string stationName, MapsuiColor color, double scale, MapsuiMap map, List<MPoint> points)
    {
        var station = FindStation(stationName);
        if (station is null)
            return;

        var (x, y) = SphericalMercator.FromLonLat(
            station.StationLongitude, station.StationLatitude);
        var point = new MPoint(x, y);
        points.Add(point);
        AddStationPin(point, stationName, color, scale, map);
    }

    private void StartBlinking()
    {
        if (_currentStationLayer is null)
            return;

        _blinkTimer = Dispatcher.CreateTimer();
        _blinkTimer.Interval = TimeSpan.FromMilliseconds(600);
        _blinkTimer.Tick += (_, _) =>
        {
            _currentStationLayer.Enabled = !_currentStationLayer.Enabled;
            TrainMapControl.Map.RefreshGraphics();
        };
        _blinkTimer.Start();
    }

    private void StopBlinking()
    {
        _blinkTimer?.Stop();
        _blinkTimer = null;

        if (_currentStationLayer is not null)
            _currentStationLayer.Enabled = true;
    }

    private static bool IsCurrentStation(string movementStationName, string lastLocation)
    {
        return lastLocation.Contains(movementStationName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Irish Rail lists some stations (e.g. the Northern Ireland ones on the Belfast line) with 0,0 coordinates.
    /// Plotting those drags the map out into the Atlantic, so only stations with a plausible Irish position are used.
    /// </summary>
    private static bool HasUsableCoordinates(Station s) =>
        s.StationLatitude is > 51 and < 56 && s.StationLongitude is > -11 and < -5;

    private Station? FindStation(string name)
    {
        var normalized = name.Trim();
        var plottable = _stations.Where(HasUsableCoordinates).ToList();

        return plottable.FirstOrDefault(s => s.StationCode.Equals(normalized, StringComparison.OrdinalIgnoreCase))
            ?? plottable.FirstOrDefault(s => s.StationDesc.Equals(normalized, StringComparison.OrdinalIgnoreCase))
            // Status text such as "Departed Tara Street": take the longest station name it contains.
            ?? plottable
                .Where(s => !string.IsNullOrWhiteSpace(s.StationDesc) && normalized.Contains(s.StationDesc, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(s => s.StationDesc.Length)
                .FirstOrDefault()
            ?? plottable.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s.StationAlias) && s.StationAlias.Equals(normalized, StringComparison.OrdinalIgnoreCase));
    }
}