using CommunityToolkit.Mvvm.Messaging;
using iRailTracker.Model;
using iRailTracker.Resources.Strings;
using iRailTracker.Service;
using iRailTracker.View;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;

namespace iRailTracker.ViewModel
{
    public class AppHomeViewModel : BaseViewModel,
        IRecipient<AutoRefreshMessage>,
        IRecipient<AutoRefreshSettingsChangedMessage>,
        IRecipient<FavouriteStationsChangedMessage>,
        IRecipient<NavigateToTrackedJourneyMessage>
    {
        public const string AllDirections = "All";

        #region Fields

        private readonly DataService<List<Station>> _stationListService;
        private readonly DataService<Settings> _settings;
        private readonly StationService _stationService;
        private ObservableCollection<string> _stationOptions;
        private ObservableCollection<TrainJourney> _trainJourneys;
        private ObservableCollection<string> _favouriteStations;
        private ObservableCollection<string> _directionOptions;
        private List<TrainJourney> _allJourneys = new();
        private readonly List<Station> stationList;
        private readonly List<string> _stationNames = new List<string>();
        private bool _isFindNearbyStationChecked;
        private bool _isLocateStationChecked;
        private bool _isStationListLoaded;
        private bool _hideSearchButton;
        private bool _isBusy;
        private bool _enableListView;
        private bool _noJourneys;
        private bool _isDataStale;
        private string _selectedStation;
        private string _selectedDirection = AllDirections;
        private string _noJourneyMsg;
        private string _refreshTime;
        private string _buttonText;
        private readonly Dictionary<string, (DateTime fetchedAt, List<StationData> data)> _journeyCache = new();
        private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(60);
        private ICommand? _searchCommand;
        private ICommand? _refreshCommand;
        private ICommand? _searchServiceCommand;
        private ICommand? _openJourneyCommand;
        private ICommand? _openSettingsCommand;
        private ICommand? _selectFavouriteCommand;
        private ICommand? _toggleTrackingCommand;
        private ICommand? _toggleFavouriteCommand;
        private ICommand? _selectModeCommand;
        private ICommand? _selectDirectionCommand;
        private ICommand? _openUpdateCommand;
        private ICommand? _dismissUpdateCommand;
        private UpdateInfo? _availableUpdate;
        private bool _isUpdateAvailable;
        private string _updateText = string.Empty;
        private readonly SemaphoreSlim _searchLock = new(1, 1);
        private bool _isRefreshing;
        private IDispatcherTimer? _countdownTimer;
        private int _refreshCountdown;
        private bool _isAutoRefreshEnabled;
        private bool _isRegisteredForAutoRefreshMessages;
        #endregion

        #region Constructor

        public AppHomeViewModel(DataService<List<Station>> stationListService, DataService<Settings> settingsService)
            : this(stationListService, settingsService, new StationService())
        {
        }

        public AppHomeViewModel(DataService<List<Station>> stationListService, DataService<Settings> settingsService, StationService stationService)
        {
            _stationListService = stationListService;
            _settings = settingsService;
            _stationService = stationService;

            stationList = _stationListService.Data ?? new List<Station>();

            var stationNames = stationList.Select(station => station.StationDesc)
                                          .Distinct()
                                          .OrderBy(name => name)
                                          .ToList();

            _stationNames = stationNames;
            _stationOptions = new ObservableCollection<string>(stationNames);
            _trainJourneys = new ObservableCollection<TrainJourney>();
            _favouriteStations = new ObservableCollection<string>();
            _directionOptions = new ObservableCollection<string>();
            _selectedStation = string.Empty;
            _noJourneyMsg = string.Empty;
            _refreshTime = string.Empty;
            _buttonText = AppStrings.FindServices;
        }

        #endregion

        #region Properties

        public bool IsBusy
        {
            get => _isBusy;
            set { _isBusy = value; OnPropertyChanged(); NotifyViewState(); }
        }

        public string NoJourneyMsg
        {
            get => _noJourneyMsg;
            set { _noJourneyMsg = value; OnPropertyChanged(); }
        }

        public string RefreshTime
        {
            get => _refreshTime;
            set { _refreshTime = value; OnPropertyChanged(); }
        }

        public string ButtonText
        {
            get => _buttonText;
            set { _buttonText = value; OnPropertyChanged(); }
        }

        public bool NoJourneyFound
        {
            get => _noJourneys;
            set { _noJourneys = value; OnPropertyChanged(); NotifyViewState(); }
        }

        public bool EnableListView
        {
            get => _enableListView;
            set
            {
                _enableListView = value;
                OnPropertyChanged();
                NotifyViewState();
            }
        }

        /// <summary>True while there is nothing to show yet, so the home page can offer a friendly empty state.</summary>
        public bool ShowWelcome => !EnableListView && !NoJourneyFound && !IsBusy;

        /// <summary>True when the last refresh failed and the list is showing older data.</summary>
        public bool IsDataStale
        {
            get => _isDataStale;
            private set => SetProperty(ref _isDataStale, value);
        }

        public bool IsFindNearbyStationChecked
        {
            get => _isFindNearbyStationChecked;
            set
            {
                if (_isFindNearbyStationChecked != value)
                {
                    _isFindNearbyStationChecked = value;
                    EnableListView = false;
                    HideSearchButton = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool IsLocateStationChecked
        {
            get => _isLocateStationChecked;
            set
            {
                if (_isLocateStationChecked != value)
                {
                    _isLocateStationChecked = value;
                    IsStationListLoaded = value;
                    EnableListView = false;
                    ButtonText = AppStrings.FindServices;

                    if (_isLocateStationChecked)
                    {
                        StationOptions = new ObservableCollection<string>(_stationNames);
                    }

                    OnPropertyChanged();
                }
            }
        }

        public bool HideSearchButton
        {
            get => _hideSearchButton;
            set
            {
                if (_hideSearchButton != value)
                {
                    _hideSearchButton = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool IsStationListLoaded
        {
            get => _isStationListLoaded;
            set
            {
                if (_isStationListLoaded != value)
                {
                    _isStationListLoaded = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool IsAutoRefreshEnabled
        {
            get => _isAutoRefreshEnabled;
            set
            {
                if (!SetProperty(ref _isAutoRefreshEnabled, value))
                    return;

                OnPropertyChanged(nameof(RefreshStatusText));

                if (value)
                    StartCountdown();
                else
                    StopCountdown();
            }
        }

        public ObservableCollection<string> StationOptions
        {
            get => _stationOptions;
            private set
            {
                if (_stationOptions != value)
                {
                    _stationOptions = value;
                    OnPropertyChanged();
                }
            }
        }

        public ObservableCollection<string> FavouriteStations
        {
            get => _favouriteStations;
            private set
            {
                if (_favouriteStations != value)
                {
                    _favouriteStations = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsSelectedStationFavourite));
                }
            }
        }

        public ObservableCollection<TrainJourney> TrainJourneys
        {
            get => _trainJourneys;
            private set
            {
                if (_trainJourneys != value)
                {
                    _trainJourneys = value;
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>"All" plus every direction present on the current departure board (e.g. Northbound).</summary>
        public ObservableCollection<string> DirectionOptions
        {
            get => _directionOptions;
            private set
            {
                _directionOptions = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasDirectionFilter));
            }
        }

        public bool HasDirectionFilter => DirectionOptions.Count > 2;

        public string SelectedDirection
        {
            get => _selectedDirection;
            set
            {
                if (SetProperty(ref _selectedDirection, value))
                    ApplyDirectionFilter();
            }
        }

        public string SelectedStation
        {
            get => _selectedStation;
            set
            {
                ButtonText = AppStrings.FindServices;
                EnableListView = false;
                IsDataStale = false;
                _selectedStation = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasSelectedStation));
                OnPropertyChanged(nameof(SelectedStationDisplay));
                OnPropertyChanged(nameof(IsSelectedStationFavourite));
            }
        }

        public bool HasSelectedStation => !string.IsNullOrEmpty(_selectedStation);

        public string SelectedStationDisplay =>
            HasSelectedStation ? _selectedStation : AppStrings.SelectStationTitle;

        public bool IsSelectedStationFavourite =>
            !string.IsNullOrEmpty(_selectedStation) && _favouriteStations.Contains(_selectedStation);

        public bool IsRefreshing
        {
            get => _isRefreshing;
            set
            {
                if (_isRefreshing != value)
                {
                    _isRefreshing = value;
                    OnPropertyChanged();
                }
            }
        }

        public int RefreshCountdown
        {
            get => _refreshCountdown;
            set
            {
                if (SetProperty(ref _refreshCountdown, value))
                    OnPropertyChanged(nameof(RefreshStatusText));
            }
        }

        public string RefreshStatusText =>
                                IsAutoRefreshEnabled
                                    ? $"Refreshing in {RefreshCountdown} sec"
                                    : AppStrings.Refresh;

        #endregion

        #region Commands

        /// <summary>True while the first departures are loading, so the page can show placeholder cards.</summary>
        public bool ShowSkeleton => IsBusy && !EnableListView && !NoJourneyFound && HasSelectedStation;

        /// <summary>True when a newer GitHub release than the installed version exists (and wasn't dismissed).</summary>
        public bool IsUpdateAvailable
        {
            get => _isUpdateAvailable;
            private set => SetProperty(ref _isUpdateAvailable, value);
        }

        public string UpdateText
        {
            get => _updateText;
            private set => SetProperty(ref _updateText, value);
        }

        public ICommand OpenUpdateCommand => _openUpdateCommand ??= new Command(async () => await OpenUpdateAsync());
        public ICommand DismissUpdateCommand => _dismissUpdateCommand ??= new Command(DismissUpdate);

        public ICommand SearchCommand => _searchCommand ??= new Command(async () => await ExecuteLocationSearch());
        public ICommand SearchServiceCommand => _searchServiceCommand ??= new Command(async () => await ExecuteTrainServiceSearch());
        public ICommand RefreshCommand => _refreshCommand ??= new Command(async () => await RefreshJourneys());
        public ICommand OpenSettingsCommand => _openSettingsCommand ??= new Command(async () => await GoToSettings());
        public ICommand OpenJourneyCommand => _openJourneyCommand ??= new Command<TrainJourney>(async (journey) => await OpenJourney(journey));
        public ICommand SelectFavouriteCommand => _selectFavouriteCommand ??= new Command<string>(async (station) => await LoadStationAsync(station));
        public ICommand ToggleTrackingCommand => _toggleTrackingCommand ??= new Command<TrainJourney>(async (journey) => await ToggleTracking(journey));
        public ICommand ToggleFavouriteCommand => _toggleFavouriteCommand ??= new Command(ToggleSelectedStationFavourite);
        public ICommand SelectModeCommand => _selectModeCommand ??= new Command<string>(SelectMode);
        public ICommand SelectDirectionCommand => _selectDirectionCommand ??= new Command<string>(direction =>
        {
            if (!string.IsNullOrEmpty(direction))
                SelectedDirection = direction;
        });

        #endregion

        #region Private Methods

        private void SelectMode(string? mode)
        {
            if (mode == "nearby")
            {
                IsLocateStationChecked = false;
                IsFindNearbyStationChecked = true;

                // Go straight to the closest station; the button stays as a retry if location isn't available.
                _ = ExecuteLocationSearch();
            }
            else
            {
                IsFindNearbyStationChecked = false;
                IsLocateStationChecked = true;
            }
        }

        /// <summary>Resolves the picker's display text to a station code, preferring exact matches over partial ones.</summary>
        private string ResolveStationCode(string displayName)
        {
            var wanted = displayName.Trim();

            var names = wanted
                .Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .ToList();

            var match = stationList.FirstOrDefault(s => s.StationDesc.Equals(wanted, StringComparison.OrdinalIgnoreCase))
                ?? stationList.FirstOrDefault(s => names.Any(n => s.StationDesc.Equals(n, StringComparison.OrdinalIgnoreCase)))
                ?? stationList.FirstOrDefault(s => names.Any(n => s.StationDesc.Contains(n, StringComparison.OrdinalIgnoreCase)));

            return match?.StationCode ?? string.Empty;
        }

        private async Task ExecuteTrainServiceSearch(bool waitForLock = false, bool bypassCache = false, bool isBackground = false)
        {
            if (string.IsNullOrEmpty(_selectedStation))
            {
                if (!isBackground)
                    ShowError(AppMessages.SelectStationError);
                return;
            }

            if (waitForLock)
            {
                await _searchLock.WaitAsync();
            }
            else
            {
                if (!await _searchLock.WaitAsync(0))
                    return;
            }

            try
            {
                IsBusy = true;

                var stationCode = ResolveStationCode(_selectedStation);

                if (string.IsNullOrEmpty(stationCode))
                {
                    if (!isBackground)
                        ShowError($"Couldn't find a station called \"{_selectedStation}\".");
                    return;
                }

                if (bypassCache)
                    _journeyCache.Remove(stationCode);

                List<StationData> journeyList;

                if (!bypassCache && _journeyCache.TryGetValue(stationCode, out var cacheEntry) &&
                    DateTime.UtcNow - cacheEntry.fetchedAt < CacheDuration)
                {
                    journeyList = cacheEntry.data.ToList();
                }
                else
                {
                    journeyList = await _stationService.GetTrainServicesAsync(_settings.Data, stationCode, null);
                    _journeyCache[stationCode] = (DateTime.UtcNow, journeyList.ToList());
                }

                if (journeyList.Count > 0)
                {
                    NoJourneyFound = false;
                    EnableListView = true;

                    journeyList.Sort((x, y) => x.Duein.CompareTo(y.Duein));
                    _allJourneys = journeyList.Select(ToJourney).ToList();
                    UpdateDirectionOptions();
                    ApplyDirectionFilter();
                }
                else
                {
                    _allJourneys = new List<TrainJourney>();
                    TrainJourneys = new ObservableCollection<TrainJourney>();
                    EnableListView = false;
                    NoJourneyFound = true;
                    ButtonText = AppStrings.FindServices;
                    NoJourneyMsg = string.Format(AppMessages.NoJourneysForStation, _selectedStation);
                }

                IsDataStale = false;
                RefreshTime = string.Format(AppMessages.CurrentStatusAsOf, DateTime.Now.ToString("hh:mm:ss tt"));
            }
            catch (Exception ex)
            {
                if (EnableListView)
                    IsDataStale = true;

                // Background refreshes fail quietly (the list is flagged as stale); user-initiated ones explain what went wrong.
                if (!isBackground)
                    ShowError(string.Format(AppMessages.TrainServiceError, ex.Message));
            }
            finally
            {
                IsBusy = false;
                NotifyViewState();
                _searchLock.Release();
            }
        }

        /// <summary>Turns the API's raw status into something readable ("No Information" means the train hasn't started yet).</summary>
        private static string DescribeStatus(StationData journey)
        {
            var text = !string.IsNullOrWhiteSpace(journey.Lastlocation) ? journey.Lastlocation : journey.Status;

            return string.IsNullOrWhiteSpace(text) || text.Equals("No Information", StringComparison.OrdinalIgnoreCase)
                ? "Not yet departed"
                : text;
        }

        private static bool IsPlaceholderTime(string? value) =>
            string.IsNullOrWhiteSpace(value) || value == "00:00" || value == "00:00:00";

        private static string FormatClock(string value) =>
            DateTime.TryParseExact(value, new[] { "HH:mm", "HH:mm:ss" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
                ? time.ToString("hh:mm tt").ToLower()
                : value;

        private static TrainJourney ToJourney(StationData journey)
        {
            var late = journey.Late;
            var state = late == 0 ? LateState.OnTime : late < 0 ? LateState.Early : LateState.Delayed;
            var minutes = Math.Abs(late);
            var plural = minutes > 1 ? "s" : "";

            // A train starting at this station has a placeholder "00:00" arrival; show its departure time instead.
            var useDeparture = IsPlaceholderTime(journey.Exparrival) && !IsPlaceholderTime(journey.Expdepart);
            var expected = FormatClock(useDeparture ? journey.Expdepart : journey.Exparrival);

            return new TrainJourney
            {
                TrainCode = journey.Traincode,
                TrainDate = journey.Traindate,
                Origin = journey.Origin,
                Destination = journey.Destination,
                CurrentStatus = DescribeStatus(journey),
                LastLocation = journey.Lastlocation,
                DueIn = journey.Duein <= 0 ? "Due now" : $"{journey.Duein} min{(journey.Duein > 1 ? "s" : "")}",
                DueValue = journey.Duein <= 0 ? "Due" : journey.Duein.ToString(CultureInfo.InvariantCulture),
                DueUnit = journey.Duein <= 0 ? "now" : "min",
                ExpectedArrival = expected,
                ExpectedTimeLabel = $"{(useDeparture ? "Dep" : "Arr")} {expected}",
                Late = minutes.ToString(CultureInfo.InvariantCulture),
                LateState = state,
                LateDisplay = state switch
                {
                    LateState.OnTime => "On time",
                    LateState.Early => $"Early by {minutes} min{plural}",
                    _ => $"Delayed {minutes} min{plural}"
                },
                Direction = journey.Direction,
                TrainType = journey.Traintype,
                IsTracking = JourneyTrackingService.Instance.IsTracking(journey.Traincode)
            };
        }

        private void UpdateDirectionOptions()
        {
            var directions = _allJourneys
                .Select(j => j.Direction)
                .Where(d => !string.IsNullOrWhiteSpace(d))
                .Distinct()
                .OrderBy(d => d)
                .ToList();

            directions.Insert(0, AllDirections);
            DirectionOptions = new ObservableCollection<string>(directions);

            if (!directions.Contains(_selectedDirection))
            {
                _selectedDirection = AllDirections;
                OnPropertyChanged(nameof(SelectedDirection));
            }
        }

        private void ApplyDirectionFilter()
        {
            var filtered = _selectedDirection == AllDirections
                ? _allJourneys
                : _allJourneys.Where(j => j.Direction == _selectedDirection).ToList();

            TrainJourneys = new ObservableCollection<TrainJourney>(filtered);
        }

        private async Task ExecuteLocationSearch()
        {
            if (IsBusy) return;

            try
            {
                IsBusy = true;

                if (IsFindNearbyStationChecked)
                {
                    PlacesService _placesService = new PlacesService(_settings, _stationListService);
                    var nearby = await _placesService.GetNearbyStationList(ShowError);

                    // The user may have switched back to "Pick a station" while we waited for a GPS fix.
                    if (nearby.Count > 0 && IsFindNearbyStationChecked)
                    {
                        StationOptions = new ObservableCollection<string>(nearby);
                        IsStationListLoaded = true;
                        HideSearchButton = false;
                        ButtonText = AppStrings.FindServices;

                        // The list is ordered nearest-first, so open the closest station straight away.
                        SelectedStation = nearby[0];
                        await ExecuteTrainServiceSearch(waitForLock: true);
                    }
                }
            }
            catch (Exception ex)
            {
                ShowError(string.Format(AppMessages.NearbyStationError, ex.Message));
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task RefreshJourneys()
        {
            if (string.IsNullOrEmpty(SelectedStation))
            {
                IsRefreshing = false;
                return;
            }

            try
            {
                IsRefreshing = true;
                await ExecuteTrainServiceSearch(waitForLock: true, bypassCache: true);
            }
            catch (Exception ex)
            {
                ShowError(string.Format(AppMessages.TrainServiceError, ex.Message));
            }
            finally
            {
                IsRefreshing = false;
            }

        }

        private async Task GoToSettings()
        {
            var nav = Application.Current?.Windows[0].Page?.Navigation;

            if (nav is null)
                return;

            var settingsPage = MauiProgram.Current?.GetService<AppSettings>();
            if (settingsPage is null)
                return;

            await nav.PushAsync(settingsPage);
        }

        private async Task ToggleTracking(TrainJourney journey)
        {
            if (journey is null)
                return;

            try
            {
                if (JourneyTrackingService.Instance.IsTracking(journey.TrainCode))
                {
                    await JourneyTrackingService.Instance.StopTracking(journey.TrainCode);
                    journey.IsTracking = false;
                }
                else
                {
                    // Tracking is shown as a notification, so make sure the user has been asked (Android 13+).
                    if (!await EnsureNotificationPermissionAsync())
                        ShowError("Notifications are turned off, so you won't see live status updates. You can enable them in your device settings.");

                    await JourneyTrackingService.Instance.StartTracking(journey, _settings.Data);
                    journey.IsTracking = true;
                }
            }
            catch (Exception ex)
            {
                ShowError($"Couldn't change tracking: {ex.Message}");
            }
        }

        private void NotifyViewState()
        {
            OnPropertyChanged(nameof(ShowWelcome));
            OnPropertyChanged(nameof(ShowSkeleton));
        }

        /// <summary>
        /// Looks for a newer release. Runs on every app start; failures (offline, rate limit, no releases yet) are silent.
        /// </summary>
        public async Task CheckForUpdateAsync(UpdateService? updateService = null)
        {
            try
            {
                System.Diagnostics.Debug.WriteLine($"[Update] checking for a newer release (installed {AppInfo.Current.VersionString})");
                var update = await (updateService ?? new UpdateService()).CheckAsync(AppInfo.Current.Version);
                System.Diagnostics.Debug.WriteLine($"[Update] result: {(update is null ? "up to date / none" : update.Tag)}");

                if (update is null || Preferences.Get(AppPreferences.DismissedUpdateVersion, string.Empty) == update.Tag)
                {
                    IsUpdateAvailable = false;
                    return;
                }

                _availableUpdate = update;
                UpdateText = $"Version {update.Version.ToString(3)} is available";
                IsUpdateAvailable = true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Update check failed: {ex.Message}");
            }
        }

        private async Task OpenUpdateAsync()
        {
            if (_availableUpdate is null)
                return;

            try
            {
                await Launcher.Default.OpenAsync(new Uri(_availableUpdate.Url));
            }
            catch (Exception ex)
            {
                ShowError($"Couldn't open the download page: {ex.Message}");
            }
        }

        private void DismissUpdate()
        {
            // Hide it for this release only; a later release will show the banner again.
            if (_availableUpdate is not null)
                Preferences.Set(AppPreferences.DismissedUpdateVersion, _availableUpdate.Tag);

            IsUpdateAvailable = false;
        }

        private static async Task<bool> EnsureNotificationPermissionAsync()
        {
            try
            {
                var permission = new Plugin.LocalNotification.Core.Models.NotificationPermission();

                if (await Plugin.LocalNotification.LocalNotificationCenter.Current.AreNotificationsEnabled(permission))
                    return true;

                return await Plugin.LocalNotification.LocalNotificationCenter.Current.RequestNotificationPermission(permission);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Notification permission check failed: {ex.Message}");
                return true; // Don't block tracking if the check itself fails.
            }
        }

        private async Task OpenJourney(TrainJourney journey)
        {
            if (journey is null)
                return;

            var nav = Application.Current?.Windows[0].Page?.Navigation;

            if (nav is null)
                return;

            await nav.PushAsync(new TrainLiveStatusPage(journey, stationList));
        }

        private void ToggleSelectedStationFavourite()
        {
            if (string.IsNullOrEmpty(_selectedStation))
                return;

            var favourites = FavouriteStationsStore.Load();

            if (!favourites.Remove(_selectedStation))
                favourites.Add(_selectedStation);

            FavouriteStationsStore.Save(favourites);
            FavouriteStations = new ObservableCollection<string>(favourites);
            WeakReferenceMessenger.Default.Send(new FavouriteStationsChangedMessage(favourites));
        }

        public async void Receive(AutoRefreshMessage message)
        {
            if (IsBusy || IsRefreshing) return;
            if (!EnableListView) return;

            if (!IsAutoRefreshEnabled)
                IsAutoRefreshEnabled = true;

            RefreshCountdown = GetRefreshIntervalSeconds();

            try
            {
                // Auto-refresh must always hit the network; the 60s cache would otherwise serve stale data.
                await ExecuteTrainServiceSearch(bypassCache: true, isBackground: true);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Auto refresh failed: {ex.Message}");
            }
        }

        public void Receive(AutoRefreshSettingsChangedMessage message)
        {
            var intervalSeconds = message.IntervalSeconds < 1 ? 1 : message.IntervalSeconds;

            if (!message.Enabled)
            {
                IsAutoRefreshEnabled = false;
                RefreshCountdown = 0;
                return;
            }

            if (!EnableListView)
                return;

            if (!IsAutoRefreshEnabled)
                IsAutoRefreshEnabled = true;

            RefreshCountdown = intervalSeconds;
        }

        public void OnAppearing()
        {
            if (_isRegisteredForAutoRefreshMessages)
                return;

            WeakReferenceMessenger.Default.RegisterAll(this);
            JourneyTrackingService.Instance.TrackingChanged += OnTrackingChanged;
            _isRegisteredForAutoRefreshMessages = true;

            SyncTrackingState();
        }

        public void OnDisappearing()
        {
            IsAutoRefreshEnabled = false;

            if (_isRegisteredForAutoRefreshMessages)
            {
                WeakReferenceMessenger.Default.UnregisterAll(this);
                JourneyTrackingService.Instance.TrackingChanged -= OnTrackingChanged;
                _isRegisteredForAutoRefreshMessages = false;
            }
        }

        private void OnTrackingChanged(object? sender, EventArgs e) =>
            MainThread.BeginInvokeOnMainThread(SyncTrackingState);

        /// <summary>Keeps each card's bell in step with reality, e.g. when a train finishes its journey and tracking stops by itself.</summary>
        private void SyncTrackingState()
        {
            foreach (var journey in _allJourneys)
                journey.IsTracking = JourneyTrackingService.Instance.IsTracking(journey.TrainCode);
        }

        public async Task LoadFavouriteStationAsync()
        {
            FavouriteStations = new ObservableCollection<string>(FavouriteStationsStore.Load());

            var favourite = FavouriteStations.FirstOrDefault();

            if (string.IsNullOrEmpty(favourite))
                return;

            await LoadStationAsync(favourite);
        }

        public async Task LoadStationAsync(string? station)
        {
            if (string.IsNullOrEmpty(station) || !_stationNames.Contains(station))
                return;

            IsFindNearbyStationChecked = false;
            IsLocateStationChecked = true;
            SelectedStation = station;
            await ExecuteTrainServiceSearch(waitForLock: true);
        }

        public void Receive(FavouriteStationsChangedMessage message)
        {
            FavouriteStations = new ObservableCollection<string>(message.Stations);
        }

        public event EventHandler<TrainJourney>? ScrollToJourneyRequested;

        public void Receive(NavigateToTrackedJourneyMessage message)
        {
            var journey = TrainJourneys.FirstOrDefault(j => j.TrainCode == message.TrainCode);

            if (journey is not null)
                ScrollToJourneyRequested?.Invoke(this, journey);
        }

        private static int GetRefreshIntervalSeconds()
        {
            var interval = Preferences.Get(AppPreferences.RefreshIntervalSeconds, 30);
            return interval < 1 ? 1 : interval;
        }

        private void StartCountdown()
        {
            StopCountdown();

            RefreshCountdown = GetRefreshIntervalSeconds();

            _countdownTimer = Application.Current?.Dispatcher.CreateTimer();
            if (_countdownTimer == null) return;

            _countdownTimer.Interval = TimeSpan.FromSeconds(1);
            _countdownTimer.Tick += OnCountdownTick;
            _countdownTimer.Start();
        }

        private void StopCountdown()
        {
            if (_countdownTimer != null)
            {
                _countdownTimer.Stop();
                _countdownTimer.Tick -= OnCountdownTick;
                _countdownTimer = null;
            }
        }

        private void OnCountdownTick(object? sender, EventArgs e)
        {
            if (RefreshCountdown > 0)
                RefreshCountdown--;
        }

        #endregion
    }
}
