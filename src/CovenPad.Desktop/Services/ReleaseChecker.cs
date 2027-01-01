using System.IO;
using System.Net.Http;
using System.Text.Json;
using CovenPad.Core;

namespace CovenPad.Desktop.Services;

public sealed record ReleaseResult(Version Version, bool IsNewer);

/// <summary>Manual, metadata-only check. Never execute a URL received from a release.</summary>
public sealed class ReleaseChecker : IDisposable
{
    internal const string Api = "https://api.github.com/repos/coven31/CovenPad/releases/latest";
    public const string Releases = "https://github.com/coven31/CovenPad/releases/latest";
    private readonly HttpClient _http;

    public ReleaseChecker() : this(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false }) { }

    internal ReleaseChecker(HttpMessageHandler handler)
    {
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 512 * 1024 };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"CovenPad/{AppInfo.Version}");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public async Task<ReleaseResult> CheckAsync(CancellationToken ct = default)
    {
        using var response = await _http.GetAsync(Api, ct);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        var root = doc.RootElement;
        if (!root.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False ||
            !root.TryGetProperty("prerelease", out var preview) || preview.ValueKind != JsonValueKind.False ||
            !root.TryGetProperty("tag_name", out var name) || name.ValueKind != JsonValueKind.String ||
            name.GetString() is not { Length: > 1 } tag || tag[0] != 'v' ||
            !Version.TryParse(tag.AsSpan(1), out var version) || version.Build < 0 ||
            version.Revision != -1 || "v" + version != tag)
            throw new InvalidDataException("Expected a stable CovenPad release tag.");
        return new ReleaseResult(version, version > Version.Parse(AppInfo.Version));
    }

    public void Dispose() => _http.Dispose();
}
