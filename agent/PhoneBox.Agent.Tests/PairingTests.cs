using System.Text;
using System.Web;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace PhoneBox.Agent.Tests;

public class PairingTests
{
    private const string Fingerprint = "ab12cd34" + "ef00000000000000000000000000000000000000000000000000000000000000";

    [Fact]
    public void Link_IsThePhoneBoxSchemeWithQueryOnly()
    {
        var link = PairingCodes.Link("Desk PC 中文", Fingerprint, 8766, ["192.168.1.8", "10.0.0.9"], "one_time_code_123456");
        Assert.StartsWith("phonebox://pair?v=1&", link);
        Assert.DoesNotContain('#', link);
        Assert.DoesNotContain("https://", link, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("github", link, StringComparison.OrdinalIgnoreCase);
        var uri = new Uri(link);
        Assert.Equal("phonebox", uri.Scheme);
        Assert.Equal("pair", uri.Host);
        Assert.Equal("", uri.Fragment);
        var query = HttpUtility.ParseQueryString(uri.Query);
        Assert.Equal("1", query["v"]);
        Assert.Equal("Desk PC 中文", query["pc"]);
        Assert.Equal(Fingerprint, query["fp"]);
        Assert.Equal("8766", query["port"]);
        Assert.Equal("192.168.1.8,10.0.0.9", query["h"]);
        Assert.Equal("one_time_code_123456", query["c"]);
        Assert.Equal("AB12 CD34", PairingCodes.Check(Fingerprint));
    }

    [Fact]
    public void Code_IsSingleUse_ForExactlyFiveMinutes()
    {
        var codes = new PairingCodes();
        const long t = 1_000_000;
        var (code, expires, attempt) = codes.Start(t);
        Assert.Equal(PairingCodes.LifetimeMs, PairingCodes.LifetimeMs);
        Assert.Equal(5 * 60_000, expires - t);
        Assert.Equal(1, attempt);
        Assert.Equal(22, code.Length);
        Assert.False(codes.Claim("wrong", t));
        Assert.True(codes.Claim(code, t + 5 * 60_000));
        Assert.False(codes.Claim(code, t + 5 * 60_000));
        Assert.Equal(1, codes.Claims);
    }

    [Fact]
    public void Expired_Cancelled_AndTenWrongCodes_AreRejected()
    {
        var codes = new PairingCodes();
        var (expired, _, _) = codes.Start(100);
        Assert.False(codes.Claim(expired, 100 + 5 * 60_000 + 1));
        Assert.False(codes.Claim(expired, 100 + 5 * 60_000 + 2));

        var (cancelled, _, attempt) = codes.Start(200);
        codes.Cancel(attempt);
        Assert.False(codes.Claim(cancelled, 201));

        var (bruteforced, _, newerAttempt) = codes.Start(300);
        codes.Cancel(attempt); // a late cancel cannot end a newer attempt
        for (var i = 0; i < PairingCodes.MaxFailures; i++) Assert.False(codes.Claim("not-the-code", 301));
        Assert.False(codes.Claim(bruteforced, 302));
        Assert.Equal(3, newerAttempt);
    }

    [Fact]
    public void NewStart_ReplacesTheOldCode()
    {
        var codes = new PairingCodes();
        var (oldCode, _, _) = codes.Start(1);
        var (newCode, _, _) = codes.Start(2);
        Assert.False(codes.Claim(oldCode, 3));
        Assert.True(codes.Claim(newCode, 3));
    }

    [Fact]
    public async Task ClaimReader_AcceptsOnlyABoundedJsonCode()
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Method = "POST";
        ctx.Request.ContentType = "application/json";
        ctx.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("{\"code\":\"abc\"}"));
        Assert.Equal("abc", await PairingCodes.ReadClaimCodeAsync(ctx.Request));

        ctx.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("not json"));
        Assert.Null(await PairingCodes.ReadClaimCodeAsync(ctx.Request));
        ctx.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("{\"code\":\"" + new string('x', 65) + "\"}"));
        Assert.Null(await PairingCodes.ReadClaimCodeAsync(ctx.Request));
    }

    [Fact]
    public void Qr_IsLocalSvgForTheSameCustomScheme()
    {
        var link = PairingCodes.Link("PC", Fingerprint, 8766, ["192.168.1.8"], "abcdefghijklmnopqrstuv");
        var svg = PairingCodes.Svg(link);
        Assert.StartsWith("<svg", svg);
        Assert.Contains("<path", svg);
        Assert.DoesNotContain("<script", svg, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("href=\"http", svg, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("github", svg, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ersinkoc", svg, StringComparison.OrdinalIgnoreCase);
    }
}
