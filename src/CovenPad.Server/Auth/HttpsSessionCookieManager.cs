using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;

namespace CovenPad.Server.Auth;

/// <summary>Upgrade an existing LAN session once. HTTP must never replace a Secure cookie.</summary>
internal sealed class HttpsSessionCookieManager : ICookieManager
{
    public const string HttpName = "covenpad_session";
    public const string HttpsName = "__Host-covenpad_session";
    private readonly ChunkingCookieManager _cookies = new();

    public string? GetRequestCookie(HttpContext context, string key) =>
        _cookies.GetRequestCookie(context, key) ?? _cookies.GetRequestCookie(context, HttpName);

    public void AppendResponseCookie(HttpContext context, string key, string? value, CookieOptions options)
    {
        _cookies.AppendResponseCookie(context, key, value, options);
        DeleteOldCookie(context, options);
    }

    public void DeleteCookie(HttpContext context, string key, CookieOptions options)
    {
        _cookies.DeleteCookie(context, key, options);
        DeleteOldCookie(context, options);
    }

    private void DeleteOldCookie(HttpContext context, CookieOptions options)
    {
        if (context.Request.Cookies.ContainsKey(HttpName))
            _cookies.DeleteCookie(context, HttpName, options);
    }
}
