using System.Net;
using iRailTracker.Service;

namespace iRailTracker.UnitTests.Service;

public class UpdateServiceTests
{
    private sealed class FakeHandler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond());
    }

    private static UpdateService Create(Func<HttpResponseMessage> respond) =>
        new(new HttpClient(new FakeHandler(respond)));

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };

    [Theory]
    [InlineData("v2.1.0", 2, 1, 0)]
    [InlineData("2.1", 2, 1, 0)]
    [InlineData("release-3.0.4", 3, 0, 4)]
    public void ParseVersion_HandlesCommonTagFormats(string tag, int major, int minor, int build)
    {
        Assert.Equal(new Version(major, minor, build), UpdateService.ParseVersion(tag));
    }

    [Theory]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData(null)]
    public void ParseVersion_NoNumbers_ReturnsNull(string? tag)
    {
        Assert.Null(UpdateService.ParseVersion(tag));
    }

    [Fact]
    public async Task CheckAsync_NewerRelease_ReturnsUpdate()
    {
        var service = Create(() => Json("""{"tag_name":"v2.1.0","html_url":"https://github.com/x/y/releases/tag/v2.1.0","body":"notes"}"""));

        var update = await service.CheckAsync(new Version(2, 0, 0));

        Assert.NotNull(update);
        Assert.Equal(new Version(2, 1, 0), update!.Version);
        Assert.Equal("v2.1.0", update.Tag);
        Assert.Contains("releases/tag", update.Url);
    }

    [Fact]
    public async Task CheckAsync_SameVersion_ReturnsNull()
    {
        var service = Create(() => Json("""{"tag_name":"v2.0.0","html_url":"u"}"""));

        Assert.Null(await service.CheckAsync(new Version(2, 0, 0)));
    }

    [Fact]
    public async Task CheckAsync_OlderRelease_ReturnsNull()
    {
        var service = Create(() => Json("""{"tag_name":"v1.9.0","html_url":"u"}"""));

        Assert.Null(await service.CheckAsync(new Version(2, 0, 0)));
    }

    [Fact]
    public async Task CheckAsync_FourPartInstalledVersion_StillComparesFirstThreeParts()
    {
        var service = Create(() => Json("""{"tag_name":"v2.0.0","html_url":"u"}"""));

        Assert.Null(await service.CheckAsync(new Version(2, 0, 0, 5)));
    }

    [Theory]
    [InlineData("""{"tag_name":"v9.0.0","html_url":"u","prerelease":true}""")]
    [InlineData("""{"tag_name":"v9.0.0","html_url":"u","draft":true}""")]
    public async Task CheckAsync_PrereleaseOrDraft_IsIgnored(string json)
    {
        var service = Create(() => Json(json));

        Assert.Null(await service.CheckAsync(new Version(2, 0, 0)));
    }

    [Fact]
    public async Task CheckAsync_NoReleasesYet_404_ReturnsNull()
    {
        var service = Create(() => Json("""{"message":"Not Found"}""", HttpStatusCode.NotFound));

        Assert.Null(await service.CheckAsync(new Version(2, 0, 0)));
    }

    [Fact]
    public async Task CheckAsync_RateLimitedOrServerError_ReturnsNullQuietly()
    {
        var service = Create(() => new HttpResponseMessage(HttpStatusCode.Forbidden));

        Assert.Null(await service.CheckAsync(new Version(2, 0, 0)));
    }

    [Fact]
    public async Task CheckAsync_Offline_ReturnsNullInsteadOfThrowing()
    {
        var service = Create(() => throw new HttpRequestException("no network"));

        Assert.Null(await service.CheckAsync(new Version(2, 0, 0)));
    }

    [Fact]
    public async Task CheckAsync_MalformedJson_ReturnsNull()
    {
        var service = Create(() => Json("<html>not json</html>"));

        Assert.Null(await service.CheckAsync(new Version(2, 0, 0)));
    }
}
