namespace CovenPad.Server.Tests;

public sealed class ClientPlatformDetectorTests
{
    [Theory]
    [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) AppleWebKit/605.1.15 Version/17.0 Mobile/15E148 Safari/604.1", "iPhone · Safari")]
    [InlineData("Mozilla/5.0 (Linux; Android 14) AppleWebKit/537.36 Chrome/120.0 Mobile Safari/537.36", "Android · Chrome")]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/120.0 Safari/537.36", "Windows · Chrome")]
    public void Detect_ReturnsShortLabel(string userAgent, string expected) =>
        Assert.Equal(expected, ClientPlatformDetector.Detect(userAgent));

    [Fact]
    public void Detect_ReturnsNullWithoutUserAgent() => Assert.Null(ClientPlatformDetector.Detect(null));
}
