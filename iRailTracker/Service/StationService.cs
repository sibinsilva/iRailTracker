using iRailTracker.Model;
using RestSharp;
using System.Diagnostics.CodeAnalysis;
using System.Xml;
using System.Xml.Serialization;

namespace iRailTracker.Service
{
    public class StationService
    {
        // One RestClient (and therefore one pooled HttpClient) for the whole app. Creating a client per
        // request leaks sockets and repeats TLS handshakes.
        private static readonly RestClient SharedClient = new();

        private static readonly XmlSerializer StationSerializer = new(typeof(StationCollection));
        private static readonly XmlSerializer ServiceSerializer = new(typeof(TrainService));
        private static readonly XmlSerializer MovementSerializer = new(typeof(TrainMovementsResponse));

        private readonly RestClient _restClient;

        public StationService() : this(SharedClient) { }

        public StationService(RestClient restClient)
        {
            _restClient = restClient;
        }

        [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(StationCollection))]
        [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(Station))]
        public async Task<List<Station>> GetAllStationsAsync(Settings settings, Action<string>? errorCallback)
        {
            var result = await FetchAsync<StationCollection>(settings.GetAllStationsUrl, StationSerializer, errorCallback);
            return result?.Stations ?? [];
        }

        [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(TrainService))]
        [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(StationData))]
        public async Task<List<StationData>> GetTrainServicesAsync(Settings settings, string stationCode, Action<string>? errorCallback)
        {
            var url = settings.GetServiceByStationCodeURL + Uri.EscapeDataString(stationCode);
            var result = await FetchAsync<TrainService>(url, ServiceSerializer, errorCallback);
            return result?.ObjStationData ?? [];
        }

        /// <summary>
        /// Train movements are best-effort: any failure is reported through the callback and an empty list is returned.
        /// </summary>
        [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(TrainMovementsResponse))]
        [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(TrainMovement))]
        public async Task<List<TrainMovement>> GetTrainMovementsAsync(
            Settings settings, string trainCode, Action<string>? errorCallback, string? trainDate = null)
        {
            try
            {
                return await GetTrainMovementsOrThrowAsync(settings, trainCode, errorCallback, trainDate);
            }
            catch (ServiceException)
            {
                return [];
            }
        }

        /// <summary>
        /// Like <see cref="GetTrainMovementsAsync"/> but lets network/parse failures surface, so callers can tell
        /// "the server couldn't be reached" apart from "this train has no movements" (finished or unknown).
        /// </summary>
        /// <param name="trainDate">
        /// The service date ("dd MMM yyyy") the train belongs to. Trains running past midnight belong to the
        /// previous day, so prefer the date Irish Rail reported over "today".
        /// </param>
        public async Task<List<TrainMovement>> GetTrainMovementsOrThrowAsync(
            Settings settings, string trainCode, Action<string>? errorCallback, string? trainDate = null)
        {
            var date = string.IsNullOrWhiteSpace(trainDate)
                ? DateTime.Now.ToString("dd MMM yyyy", System.Globalization.CultureInfo.InvariantCulture)
                : trainDate.Trim();
            var url = $"{settings.GetTrainMovementsUrl}?TrainId={Uri.EscapeDataString(trainCode)}&TrainDate={Uri.EscapeDataString(date)}";

            var result = await FetchAsync<TrainMovementsResponse>(url, MovementSerializer, errorCallback);
            return result?.Movements ?? [];
        }
        /// <summary>
        /// Downloads <paramref name="url"/> and deserializes the XML body. Failures are reported to
        /// <paramref name="errorCallback"/> once and surfaced as a <see cref="ServiceException"/>.
        /// </summary>
        private async Task<T?> FetchAsync<T>(string url, XmlSerializer serializer, Action<string>? errorCallback) where T : class
        {
            string message;

            try
            {
                var response = await _restClient.ExecuteAsync(new RestRequest(url, Method.Get));

                if (!response.IsSuccessful)
                {
                    message = $"Error fetching data from {url}. Status: {response.StatusCode}, Message: {response.ErrorMessage}";
                }
                else if (string.IsNullOrEmpty(response.Content))
                {
                    message = $"Empty response from {url}.";
                }
                else
                {
                    using var reader = new StringReader(response.Content);
                    return serializer.Deserialize(reader) as T;
                }
            }
            catch (Exception ex) when (ex is XmlException or InvalidOperationException)
            {
                message = $"XML deserialization error: {ex.Message}";
            }
            catch (Exception ex)
            {
                message = $"Unexpected error: {ex.Message}";
            }

            errorCallback?.Invoke(message);
            throw new ServiceException(message);
        }
    }

    public class ServiceException(string message) : Exception(message);
}
