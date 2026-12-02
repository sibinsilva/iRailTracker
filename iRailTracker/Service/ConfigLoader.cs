using iRailTracker.Model;
using Microsoft.Extensions.Configuration;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace iRailTracker.Service
{
    public class ConfigLoader
    {
        private const string StationCacheFileName = "stations-cache.json";

        private readonly DataService<Settings> _settingsService;
        private readonly DataService<List<Station>> _stationListService;

        public ConfigLoader(DataService<Settings> settingsService, DataService<List<Station>> stationListService)
        {
            _settingsService = settingsService;
            _stationListService = stationListService;
        }

        /// <summary>
        /// Loads app settings and the station list. If the network is unavailable the last cached
        /// station list is used so the app still starts offline.
        /// </summary>
        /// <returns><c>true</c> when the app has a usable station list.</returns>
        [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(Settings))]
        public async Task<bool> LoadSettingsAsync(IConfiguration configuration, Action<string>? errorCallback = null)
        {
            try
            {
                var settings = configuration.GetRequiredSection("Settings").Get<Settings>();
                if (settings == null)
                {
                    errorCallback?.Invoke("Failed to load settings from configuration.");
                    return false;
                }

                _settingsService.Data = settings;

                // Fast path: a recent cached list lets the app open straight away; refresh it quietly for next time.
                var fresh = LoadFreshStationCache();
                if (fresh.Count > 0)
                {
                    _stationListService.Data = fresh;
                    _ = RefreshStationCacheAsync(settings);
                    return true;
                }

                try
                {
                    var stationService = new StationService();
                    var stationList = await stationService.GetAllStationsAsync(settings, null);

                    if (stationList.Count > 0)
                    {
                        _stationListService.Data = stationList;
                        SaveStationCache(stationList);
                        return true;
                    }
                }
                catch (Exception ex)
                {
                    var cached = LoadStationCache();
                    if (cached.Count > 0)
                    {
                        _stationListService.Data = cached;
                        return true;
                    }

                    errorCallback?.Invoke($"Couldn't load the station list. Check your connection and try again.\n\n{ex.Message}");
                    return false;
                }

                var fallback = LoadStationCache();
                if (fallback.Count > 0)
                {
                    _stationListService.Data = fallback;
                    return true;
                }

                errorCallback?.Invoke("The station list came back empty. Please try again.");
                return false;
            }
            catch (Exception ex)
            {
                errorCallback?.Invoke($"An error occurred while loading settings: {ex.Message}");
                return false;
            }
        }

        private static readonly TimeSpan CacheMaxAge = TimeSpan.FromDays(7);

        private static async Task RefreshStationCacheAsync(Settings settings)
        {
            try
            {
                var latest = await new StationService().GetAllStationsAsync(settings, null);
                if (latest.Count > 0)
                    SaveStationCache(latest);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Background station refresh failed: {ex.Message}");
            }
        }

        private static List<Station> LoadFreshStationCache() =>
            File.Exists(CachePath) && DateTime.UtcNow - File.GetLastWriteTimeUtc(CachePath) < CacheMaxAge
                ? LoadStationCache()
                : [];

        private static string CachePath => Path.Combine(FileSystem.AppDataDirectory, StationCacheFileName);

        private static void SaveStationCache(List<Station> stations)
        {
            try
            {
                File.WriteAllText(CachePath, JsonSerializer.Serialize(stations));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Station cache write failed: {ex.Message}");
            }
        }

        private static List<Station> LoadStationCache()
        {
            try
            {
                return File.Exists(CachePath)
                    ? JsonSerializer.Deserialize<List<Station>>(File.ReadAllText(CachePath)) ?? []
                    : [];
            }
            catch
            {
                return [];
            }
        }
    }
}
