using CovenPad.Core.Abstractions;
using CovenPad.Core.Models;
using CovenPad.Server.Auth;
using CovenPad.Server.Hubs;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Security.Cryptography;

namespace CovenPad.Server;

/// <summary>
/// In-process Kestrel host for CovenPad. Runs inside the WPF process.
/// API endpoints capture application services via closures over the app's IServiceProvider.
/// </summary>
public sealed class CovenPadServer : IAsyncDisposable
{
    private readonly IServiceProvider _appServices;
    private readonly ILogger<CovenPadServer> _logger;
    private readonly StateBroadcaster _broadcaster;
    private WebApplication? _app;
    private ServerState _state = ServerState.Stopped;
    private readonly object _lock = new();

    public event Action? StateChanged;

    private void SetState(ServerState state)
    {
        lock (_lock) _state = state;
        StateChanged?.Invoke();
    }

    public CovenPadServer(IServiceProvider appServices, ILogger<CovenPadServer>? logger = null)
    {
        _appServices = appServices;
        _logger = logger ?? NullLogger<CovenPadServer>.Instance;

        // Create the state broadcaster once and wire it to application service events
        // so backend changes push SignalR notifications to connected clients.
        var revision = appServices.GetService<StateRevisionCounter>() ?? new StateRevisionCounter();
        _broadcaster = new StateBroadcaster(
            revision,
            appServices.GetService<IDeviceRepository>(),
            appServices.GetService<ILogger<StateBroadcaster>>());
        if (appServices.GetService<IMediaService>() is { } media)
        {
            media.SnapshotChanged += _ => _broadcaster.Publish("MediaChanged");
            media.SessionsChanged += () => _broadcaster.Publish("MediaSessionsChanged");
        }
        if (appServices.GetService<IAudioService>() is { } audio)
        {
            audio.SnapshotChanged += _ => _broadcaster.Publish("AudioChanged");
            audio.SessionsChanged += () => _broadcaster.Publish("AudioSessionsChanged");
        }
        if (appServices.GetService<IFileTransferService>() is { } files)
        {
            files.HistoryCleared += deviceId => _broadcaster.Publish("TransferHistoryCleared", deviceId: deviceId);
            files.TransferChanged += transfer => _broadcaster.Publish(
                transfer.State switch
                {
                    TransferState.Created => "TransferCreated",
                    TransferState.Completed => "TransferCompleted",
                    TransferState.Failed => "TransferFailed",
                    TransferState.Cancelled => "TransferCancelled",
                    _ => "TransferProgress"
                },
                deviceId: transfer.DeviceId);
        }
        if (appServices.GetService<ITextExchangeService>() is { } exchange)
        {
            exchange.MessageReceived += message => _broadcaster.Publish("TextReceived", deviceId: message.DeviceId);
            exchange.MessagesRemoved += deviceId => _broadcaster.Publish("TextRemoved", deviceId: deviceId);
        }
        if (appServices.GetService<ITimerService>() is { } timer)
            timer.TimerChanged += _ => _broadcaster.Publish("TimerChanged");
        if (appServices.GetService<IPairingService>() is { } pairing)
        {
            if (appServices.GetService<IRemoteDesktopService>() is { } desktop)
            {
                pairing.PermissionsChanged += desktop.ReleasePointer;
                pairing.DeviceRevoked += desktop.ReleasePointer;
            }
            pairing.PermissionsChanged += id => _broadcaster.Publish("PermissionsChanged", deviceId: id);
            pairing.DeviceRevoked += deviceId => _broadcaster.Publish("ConnectionTerminated", deviceId: deviceId);
        }
    }

    public ServerState GetState() { lock (_lock) return _state; }

    public async Task StartAsync(ServerOptions options, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            if (_state is ServerState.Starting or ServerState.Ready or ServerState.Stopping)
                throw new InvalidOperationException("Server already running");
            _state = ServerState.Starting;
        }
        StateChanged?.Invoke();
        try
        {
            if (options.UseHttps && options.Certificate?.HasPrivateKey != true)
                throw new InvalidOperationException("Для HTTPS нужен сертификат с закрытым ключом.");
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                Args = Array.Empty<string>(),
                ApplicationName = typeof(CovenPadServer).Assembly.GetName().Name,
                ContentRootPath = AppContext.BaseDirectory,
                WebRootPath = options.WebRootPath
            });
            builder.Logging.ClearProviders();
            var appLoggerFactory = _appServices.GetService<ILoggerFactory>();
            if (appLoggerFactory is not null)
                builder.Logging.AddProvider(new ForwardingLoggerProvider(appLoggerFactory));

            // Share the application's Data Protection key ring so session cookies
            // stay valid across application restarts. Always register DP (cookie auth
            // requires it); persist to a stable directory when provided.
            var dpBuilder = builder.Services.AddDataProtection().SetApplicationName("CovenPad");
            if (!string.IsNullOrWhiteSpace(options.DataProtectionKeysPath))
            {
                Directory.CreateDirectory(options.DataProtectionKeysPath);
                dpBuilder.PersistKeysToFileSystem(new DirectoryInfo(options.DataProtectionKeysPath));
                if (OperatingSystem.IsWindows()) dpBuilder.ProtectKeysWithDpapi();
            }

            // Unified cookie authentication scheme for all private endpoints.
            var devicesRepo = _appServices.GetService<IDeviceRepository>();
            if (devicesRepo is not null) builder.Services.AddSingleton<IDeviceRepository>(devicesRepo);
            builder.Services.AddAuthentication(Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme)
                .AddCookie(Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme, o =>
                {
                    o.Cookie.Name = options.UseHttps ? HttpsSessionCookieManager.HttpsName : HttpsSessionCookieManager.HttpName;
                    if (options.UseHttps) o.CookieManager = new HttpsSessionCookieManager();
                    o.Cookie.HttpOnly = true;
                    o.Cookie.SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Lax;
                    o.Cookie.SecurePolicy = options.UseHttps ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
                    o.Cookie.Path = "/";
                    o.Cookie.IsEssential = true;
                    o.ExpireTimeSpan = CovenPadAuth.DeviceSessionLifetime;
                    o.SlidingExpiration = true;
                    o.Events.OnValidatePrincipal = ctx => OnValidatePrincipalAsync(ctx, devicesRepo);
                });
            builder.Services.AddAuthorization();
            builder.Services.AddSignalR();
            // Serialize enums as strings (e.g. TransferState -> "Completed") for a stable
            // C# <-> TypeScript contract.
            builder.Services.ConfigureHttpJsonOptions(o =>
                o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));

            var listenIp = string.IsNullOrWhiteSpace(options.LocalIp) ? "127.0.0.1" : options.LocalIp;
            builder.WebHost.ConfigureKestrel(k =>
            {
                var ip = System.Net.IPAddress.Parse(listenIp);
                if (options.Port == 0 && !ip.Equals(System.Net.IPAddress.Loopback))
                    throw new ArgumentException("Dynamic ports require a single IPv4 loopback endpoint.", nameof(options));
                void Configure(Microsoft.AspNetCore.Server.Kestrel.Core.ListenOptions endpoint)
                {
                    if (options.UseHttps) endpoint.UseHttps(options.Certificate!);
                }
                k.Listen(ip, options.Port, Configure);
                // Also keep localhost reachable for local access/diagnostics.
                if (!ip.Equals(System.Net.IPAddress.Loopback))
                    k.Listen(System.Net.IPAddress.Loopback, options.Port, Configure);
            });

            var app = builder.Build();
            _app = app;
            _broadcaster.SetHub(app.Services.GetRequiredService<IHubContext<StateHub>>());

            // Centralized error handling -> ProblemDetails JSON (no stack traces to clients).
            app.Use(async (ctx, next) =>
            {
                ctx.Response.Headers.XContentTypeOptions = "nosniff";
                ctx.Response.Headers.XFrameOptions = "DENY";
                ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
                if (ctx.Request.Path.StartsWithSegments("/api"))
                    ctx.Response.Headers.CacheControl = "private, no-store";
                try { await next(); }
                catch (Exception ex) when (ctx.RequestAborted.IsCancellationRequested && ex is OperationCanceledException or IOException)
                {
                    // Closing a page or cancelling an upload is a normal client disconnect.
                }
                catch (BadHttpRequestException ex) when (!ctx.Response.HasStarted)
                {
                    ctx.Response.StatusCode = ex.StatusCode;
                }
                catch (Exception ex)
                {
                    var log = ctx.RequestServices.GetService<ILogger<CovenPadServer>>()
                        ?? _appServices.GetService<ILogger<CovenPadServer>>();
                    log?.LogError(ex, "Unhandled error for {Path}", ctx.Request.Path);
                    if (!ctx.Response.HasStarted)
                    {
                        ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
                        await ctx.Response.WriteAsJsonAsync(new
                        {
                            type = "internal_error",
                            title = "Внутренняя ошибка",
                            status = 500,
                            detail = "Внутренняя ошибка сервера",
                            traceId = ctx.TraceIdentifier
                        });
                    }
                }
            });

            app.Use(async (ctx, next) =>
            {
                var isUnsafe = HttpMethods.IsPost(ctx.Request.Method)
                    || HttpMethods.IsPut(ctx.Request.Method)
                    || HttpMethods.IsDelete(ctx.Request.Method)
                    || HttpMethods.IsPatch(ctx.Request.Method);
                var origins = ctx.Request.Headers.Origin;
                if (origins.Count > 0 && ((ctx.Request.Path.StartsWithSegments("/api/v1") && isUnsafe)
                    || ctx.Request.Path.StartsWithSegments("/hubs")))
                {
                    var expectedOrigin = $"{ctx.Request.Scheme}://{ctx.Request.Host}";
                    if (origins.Count != 1 || !string.Equals(origins[0], expectedOrigin, StringComparison.OrdinalIgnoreCase))
                    {
                        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                        await ctx.Response.WriteAsJsonAsync(new
                        {
                            type = "origin_forbidden",
                            title = "Запрос запрещён по политике same-origin",
                            status = 403
                        });
                        return;
                    }
                }
                await next();
            });

            app.UseAuthentication();
            app.UseAuthorization();

            app.MapGet("/health", () => Results.Json(new
            {
                application = options.ApplicationName,
                version = options.Version,
                status = "ready"
            })).AllowAnonymous();

            app.MapApiV1(_appServices);
            app.MapHub<StateHub>("/hubs/state").RequireAuthorization();

            var staticFiles = new StaticFileOptions
            {
                OnPrepareResponse = response =>
                {
                    // Bookmarks and old QR links must pick up the current version's asset names.
                    if (response.File.Name.Equals("index.html", StringComparison.OrdinalIgnoreCase))
                        response.Context.Response.Headers.CacheControl = "no-store";
                }
            };
            app.UseDefaultFiles();
            app.UseStaticFiles(staticFiles);
            app.MapFallbackToFile("index.html", staticFiles);

            await app.StartAsync(cancellationToken);

            // Let Kestrel own the socket continuously, including during the readiness check.
            if (options.Port == 0) options.Port = new Uri(app.Urls.Single()).Port;
            var ready = await WaitForHealthAsync(options, cancellationToken);
            SetState(ready ? ServerState.Ready : ServerState.Failed);
            if (!ready) _logger.LogWarning("Health check did not confirm readiness");
        }
        catch (Exception ex) when (ex.GetBaseException() is System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.AddressAlreadyInUse })
        {
            SetState(ServerState.PortInUse);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Kestrel start failed");
            SetState(ServerState.Failed);
            throw;
        }
    }

    private async Task<bool> WaitForHealthAsync(ServerOptions options, CancellationToken ct)
    {
        var scheme = options.UseHttps ? "https" : "http";
        var ip = string.IsNullOrWhiteSpace(options.LocalIp) ? "127.0.0.1" : options.LocalIp;
        using var handler = new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false };
        if (options.UseHttps)
        {
            // The local issuer need not be trusted system-wide on the host. Pin the running server's certificate.
            var expected = options.Certificate!.GetCertHashString(HashAlgorithmName.SHA256);
            handler.ServerCertificateCustomValidationCallback = (_, peer, _, _) =>
                peer?.GetCertHashString(HashAlgorithmName.SHA256) == expected;
        }
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(2) };
        var url = $"{scheme}://{ip}:{options.Port}/health";
        var deadline = DateTime.UtcNow.AddSeconds(10);
        var delay = TimeSpan.FromMilliseconds(200);
        while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            try
            {
                using var resp = await client.GetAsync(url, ct);
                if (resp.IsSuccessStatusCode)
                {
                    var body = await resp.Content.ReadAsStringAsync(ct);
                    if (body.Contains(options.ApplicationName, StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            catch { /* retry with backoff */ }
            await Task.Delay(delay, ct);
            delay = TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds * 2, 1000));
        }
        return false;
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            if (_state == ServerState.Stopped) return;
        }
        SetState(ServerState.Stopping);
        _appServices.GetService<IRemoteDesktopService>()?.ReleasePointer();
        _broadcaster.SetHub(null);
        if (_app is not null)
        {
            await _app.StopAsync(cancellationToken);
            await _app.DisposeAsync();
            _app = null;
        }
        SetState(ServerState.Stopped);
    }

    public async Task RestartAsync(ServerOptions options, CancellationToken cancellationToken = default)
    {
        await StopAsync(cancellationToken);
        await StartAsync(options, cancellationToken);
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    /// <summary>
    /// Validates the session principal on every request: if the device no longer exists
    /// or trust was revoked, the session is rejected (=> 401), which terminates active
    /// connections of a revoked device.
    /// </summary>
    private static async Task OnValidatePrincipalAsync(
        Microsoft.AspNetCore.Authentication.Cookies.CookieValidatePrincipalContext context,
        IDeviceRepository? devices)
    {
        var deviceId = context.Principal?.FindFirst(CovenPadAuth.DeviceIdClaim)?.Value;
        if (deviceId is null || devices is null) { context.RejectPrincipal(); return; }
        var device = await devices.GetByIdAsync(deviceId, context.HttpContext.RequestAborted);
        if (device is null || !device.IsTrusted)
        {
            context.RejectPrincipal();
            return;
        }
        var http = context.HttpContext;
        http.Features.Set(device); // Reuse only within this request; revocation is checked on every new request.
        var now = DateTimeOffset.UtcNow;
        var properties = context.Properties;
        if (properties.IssuedUtc is null || properties.IssuedUtc < now.AddDays(-1)
            || properties.ExpiresUtc < now.Add(CovenPadAuth.DeviceSessionLifetime).AddDays(-1)
            || (http.Request.IsHttps && !http.Request.Cookies.ContainsKey(HttpsSessionCookieManager.HttpsName)))
        {
            properties.IssuedUtc = now;
            properties.ExpiresUtc = now.Add(CovenPadAuth.DeviceSessionLifetime);
            properties.IsPersistent = true;
            context.ShouldRenew = true;
        }
        if (device.LastSeenAt is null || device.LastSeenAt < now.AddMinutes(-5))
            await devices.TouchAsync(deviceId, http.RequestAborted);
    }
}

/// <summary>Routes ASP.NET Core logs into the application's ILoggerFactory (file logger).</summary>
internal sealed class ForwardingLoggerProvider : ILoggerProvider
{
    private readonly ILoggerFactory _inner;
    public ForwardingLoggerProvider(ILoggerFactory inner) => _inner = inner;
    public ILogger CreateLogger(string categoryName) => _inner.CreateLogger(categoryName);
    public void Dispose() { }
}
