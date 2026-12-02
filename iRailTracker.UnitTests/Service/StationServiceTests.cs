using System.Net;
using iRailTracker.Service;
using RestSharp;

namespace iRailTracker.UnitTests.Service;

public class StationServiceTests
{
    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request));
        }
    }

    private static (StationService Service, FakeHandler Handler) Create(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var handler = new FakeHandler(respond);
        var client = new RestClient(new HttpClient(handler));
        return (new StationService(client), handler);
    }

    private static Settings TestSettings() => new()
    {
        GetAllStationsUrl = "https://example.test/stations",
        GetServiceByStationCodeURL = "https://example.test/board?StationCode=",
        GetTrainMovementsUrl = "https://example.test/movements"
    };

    private const string BoardXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <ArrayOfObjStationData xmlns="http://api.irishrail.ie/realtime/">
          <objStationData>
            <Traincode>E913</Traincode>
            <Origin>Bray</Origin>
            <Destination>Howth</Destination>
            <Duein>3</Duein>
            <Late>4</Late>
            <Exparrival>10:06</Exparrival>
          </objStationData>
        </ArrayOfObjStationData>
        """;

    private static HttpResponseMessage Ok(string xml) =>
        new(HttpStatusCode.OK) { Content = new StringContent(xml, System.Text.Encoding.UTF8, "text/xml") };

    [Fact]
    public async Task GetTrainServicesAsync_ParsesBoard()
    {
        var (service, _) = Create(_ => Ok(BoardXml));

        var result = await service.GetTrainServicesAsync(TestSettings(), "CNLLY", null);

        var train = Assert.Single(result);
        Assert.Equal("E913", train.Traincode);
        Assert.Equal(3, train.Duein);
        Assert.Equal(4, train.Late);
    }

    [Fact]
    public async Task GetTrainServicesAsync_EscapesStationCodeInUrl()
    {
        var (service, handler) = Create(_ => Ok(BoardXml));

        await service.GetTrainServicesAsync(TestSettings(), "A&B C", null);

        Assert.Contains("StationCode=A%26B%20C", handler.Requests.Single().AbsoluteUri);
    }

    [Fact]
    public async Task GetTrainServicesAsync_ServerError_ThrowsAndReportsOnce()
    {
        var (service, _) = Create(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var reported = new List<string>();

        await Assert.ThrowsAsync<ServiceException>(() =>
            service.GetTrainServicesAsync(TestSettings(), "CNLLY", reported.Add));

        Assert.Single(reported);
    }

    [Fact]
    public async Task GetTrainServicesAsync_InvalidXml_ThrowsServiceException()
    {
        var (service, _) = Create(_ => Ok("<not-xml"));

        var ex = await Assert.ThrowsAsync<ServiceException>(() =>
            service.GetTrainServicesAsync(TestSettings(), "CNLLY", null));

        Assert.Contains("XML", ex.Message);
    }

    [Fact]
    public async Task GetTrainMovementsAsync_Failure_ReturnsEmptyInsteadOfThrowing()
    {
        var (service, _) = Create(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));

        var result = await service.GetTrainMovementsAsync(TestSettings(), "E913", null);

        Assert.Empty(result);
    }

    [Fact]
    public async Task GetTrainMovementsAsync_ParsesMovements()
    {
        const string xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <ArrayOfObjTrainMovements xmlns="http://api.irishrail.ie/realtime/">
              <objTrainMovements>
                <TrainCode>E913</TrainCode>
                <LocationCode>BRAY</LocationCode>
                <LocationFullName>Bray</LocationFullName>
                <LocationOrder>1</LocationOrder>
                <LocationType>O</LocationType>
              </objTrainMovements>
            </ArrayOfObjTrainMovements>
            """;
        var (service, _) = Create(_ => Ok(xml));

        var result = await service.GetTrainMovementsAsync(TestSettings(), "E913", null);

        var stop = Assert.Single(result);
        Assert.Equal("Bray", stop.LocationFullName);
        Assert.Equal("O", stop.LocationType);
    }

    [Fact]
    public async Task GetTrainMovementsOrThrowAsync_NetworkFailure_Throws()
    {
        var (service, _) = Create(_ => new HttpResponseMessage(HttpStatusCode.BadGateway));

        await Assert.ThrowsAsync<ServiceException>(() =>
            service.GetTrainMovementsOrThrowAsync(TestSettings(), "E913", null));
    }

    [Fact]
    public async Task GetTrainMovementsOrThrowAsync_ValidEmptyAnswer_ReturnsEmptyList()
    {
        const string xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <ArrayOfObjTrainMovements xmlns="http://api.irishrail.ie/realtime/" />
            """;
        var (service, _) = Create(_ => Ok(xml));

        var result = await service.GetTrainMovementsOrThrowAsync(TestSettings(), "E913", null);

        Assert.Empty(result);
    }

    [Fact]
    public async Task GetTrainMovementsAsync_UsesTheServiceDateWhenGiven()
    {
        var (service, handler) = Create(_ => Ok("<ArrayOfObjTrainMovements xmlns=\"http://api.irishrail.ie/realtime/\" />"));

        await service.GetTrainMovementsAsync(TestSettings(), "E913", null, "01 Dec 2026");

        Assert.Contains("TrainDate=01%20Dec%202026", handler.Requests.Single().AbsoluteUri);
    }
}
