using System.Net;

namespace PhoneBox.Agent;

/// <summary>
/// Local settings requests are accepted only on loopback with a local Host and no foreign Origin.
/// LAN requests must be HTTPS on the LAN listener, carry the paired token and use one of three phone paths.
/// The unauthenticated pairing claim is the only exception and is checked by its handler.
/// </summary>
public sealed class RequestGate
{
    private readonly int _localPort;
    private readonly int _lanPort;
    private readonly ConfigStore _config;
    private readonly string[] _sameOrigins;
    private readonly bool _lanActive;

    public RequestGate(int localPort, int? lanPort, ConfigStore config)
    {
        _localPort = localPort;
        _lanPort = lanPort ?? -1;
        _lanActive = lanPort is not null;
        _config = config;
        _sameOrigins = [$"http://127.0.0.1:{localPort}", $"http://localhost:{localPort}"];
    }

    public async Task InvokeAsync(HttpContext ctx, Func<Task> next)
    {
        ctx.Response.Headers.CacheControl = "no-store";
        ctx.Response.Headers.XContentTypeOptions = "nosniff";
        ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
        var path = ctx.Request.Path;
        var method = ctx.Request.Method;
        var origin = ctx.Request.Headers.Origin.ToString();
        var localPort = ctx.Connection.LocalPort;
        if (localPort == _localPort)
        {
            var remote = ctx.Connection.RemoteIpAddress;
            if (remote is null || !IPAddress.IsLoopback(remote) || !LocalHost(ctx.Request.Host))
            {
                await Deny(ctx, StatusCodes.Status403Forbidden);
                return;
            }
            if (origin != "" && !_sameOrigins.Contains(origin, StringComparer.Ordinal))
            {
                await Deny(ctx, StatusCodes.Status403Forbidden);
                return;
            }
            await next();
            return;
        }
        if (_lanActive && localPort == _lanPort && ctx.Request.IsHttps)
        {
            // A phone native client sends no browser Origin. A web page with its own scripts is never a controller.
            if (origin != "") { await Deny(ctx, StatusCodes.Status403Forbidden); return; }
            if (Lan.IsPairingClaim(method, path))
            {
                await next();
                return;
            }
            var token = _config.Get().Lan.Token;
            var lan = _config.Get().Lan;
            if (!lan.Enabled || !Lan.Matches(ctx.Request.Headers.Authorization.ToString(), token)
                || !Lan.IsPhonePath(method, path))
            {
                await Deny(ctx, StatusCodes.Status403Forbidden);
                return;
            }
            await next();
            return;
        }
        await Deny(ctx, StatusCodes.Status403Forbidden);
    }

    private bool LocalHost(HostString host)
    {
        if (!host.Port.HasValue || host.Port.Value != _localPort) return false;
        var value = host.Host.Trim('[', ']');
        return value.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) || value.Equals("localhost", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task Deny(HttpContext ctx, int status)
    {
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        await ctx.Response.WriteAsync(status == 401 ? "{\"error\":\"unauthorized\"}" : "{\"error\":\"forbidden\"}");
    }
}
