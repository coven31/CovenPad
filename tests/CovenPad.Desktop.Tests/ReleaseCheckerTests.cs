using System.IO;
using System.Net;
using System.Net.Http;
using CovenPad.Core;
using CovenPad.Desktop.Services;

namespace CovenPad.Desktop.Tests;

public sealed class ReleaseCheckerTests
{
    private sealed class FakeGitHub(string json, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public int Requests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal(ReleaseChecker.Api, request.RequestUri!.AbsoluteUri);
            Assert.Null(request.Headers.Authorization);
            Assert.Null(request.Content);
            Assert.Equal($"CovenPad/{AppInfo.Version}", request.Headers.UserAgent.ToString());
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(json) });
        }
    }

    [Theory]
    [InlineData("v0.1.0", false)]
    [InlineData("v999.10.0", true)]
    [InlineData(null, false)]
    public async Task ManualCheckComparesNumericVersions(string? tag, bool expected)
    {
        tag ??= "v" + AppInfo.Version;
        var client = new FakeGitHub($$"""{"draft":false,"prerelease":false,"tag_name":"{{tag}}","html_url":"https://example.invalid/"}""");
        using var checker = new ReleaseChecker(client);
        Assert.Equal(0, client.Requests);
        var result = await checker.CheckAsync();
        Assert.Equal(1, client.Requests);
        Assert.Equal(expected, result.IsNewer);
        Assert.Equal(tag[1..], result.Version.ToString());
        Assert.Equal("https://api.github.com/repos/coven31/CovenPad/releases/latest", ReleaseChecker.Api);
        Assert.Equal("https://github.com/coven31/CovenPad/releases/latest", ReleaseChecker.Releases);
    }

    [Theory]
    [InlineData("""{"draft":true,"prerelease":false,"tag_name":"v9.0.0"}""")]
    [InlineData("""{"draft":false,"prerelease":true,"tag_name":"v9.0.0"}""")]
    [InlineData("""{"draft":false,"prerelease":false,"tag_name":"v9.0.0-beta"}""")]
    [InlineData("""{"draft":false,"prerelease":false,"tag_name":"v9.0.0.1"}""")]
    [InlineData("""{"draft":false,"prerelease":false,"tag_name":"v9"}""")]
    [InlineData("""{}""")]
    public async Task RejectsUnknownAndNonStableReleases(string json)
    {
        using var checker = new ReleaseChecker(new FakeGitHub(json));
        await Assert.ThrowsAsync<InvalidDataException>(() => checker.CheckAsync());
    }

    [Fact]
    public async Task ABlockedRequestIsNotReportedAsAnUpToDateInstall()
    {
        using var checker = new ReleaseChecker(new FakeGitHub("", HttpStatusCode.TooManyRequests));
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => checker.CheckAsync());
        Assert.Equal(HttpStatusCode.TooManyRequests, error.StatusCode);
    }
}
