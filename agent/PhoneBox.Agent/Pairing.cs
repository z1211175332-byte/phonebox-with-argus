using System.Security.Cryptography;
using System.Text;
using QRCoder;

namespace PhoneBox.Agent;

/// <summary>One five-minute, single-use pairing code. The TLS key is never in the QR code.</summary>
public sealed class PairingCodes
{
    public const long LifetimeMs = 5 * 60_000;
    public const int MaxFailures = 10;
    private readonly Lock _lock = new();
    private byte[]? _code;
    private long _expiresAt;
    private int _failures;
    private long _claims;
    private long _attempt;

    public long Claims => Interlocked.Read(ref _claims);

    public (string Code, long ExpiresAt, long Attempt) Start(long nowMs)
    {
        var code = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        lock (_lock)
        {
            _code = Encoding.UTF8.GetBytes(code);
            _expiresAt = nowMs + LifetimeMs;
            _failures = 0;
            return (code, _expiresAt, ++_attempt);
        }
    }

    public void Cancel(long attempt) { lock (_lock) if (attempt == _attempt) _code = null; }

    public bool Claim(string? code, long nowMs)
    {
        lock (_lock)
        {
            if (_code is null || string.IsNullOrEmpty(code)) return false;
            if (nowMs > _expiresAt) { _code = null; return false; }
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(code), _code))
            {
                if (++_failures >= MaxFailures) _code = null;
                return false;
            }
            _code = null;
            Interlocked.Increment(ref _claims);
            return true;
        }
    }

    public static async Task<string?> ReadClaimCodeAsync(HttpRequest req)
    {
        string? code = null;
        try { code = (await req.ReadFromJsonAsync<PairClaim>())?.Code; }
        catch (Exception e) when (e is System.Text.Json.JsonException or BadHttpRequestException or IOException or InvalidOperationException) { }
        return code is { Length: > 0 and <= 64 } ? code : null;
    }

    /// <summary>The only pairing link format. v1 fields live in the URI query; no browser landing page is involved.</summary>
    public static string Link(string pc, string fingerprint, int port, IEnumerable<string> hosts, string code) =>
        "phonebox://pair?v=1"
        + "&pc=" + Uri.EscapeDataString(pc)
        + "&fp=" + fingerprint
        + "&port=" + port
        + "&h=" + string.Join(",", hosts.Select(Uri.EscapeDataString))
        + "&c=" + code;

    public static string Check(string fingerprint) =>
        fingerprint.Length < 8 ? fingerprint.ToUpperInvariant() : $"{fingerprint[..4]} {fingerprint[4..8]}".ToUpperInvariant();

    public static string Svg(string text)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        return new SvgQRCode(data).GetGraphic(8, "#000000", "#ffffff", drawQuietZones: true);
    }
}

internal sealed record PairClaim(string? Code);
