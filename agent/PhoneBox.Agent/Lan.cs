using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace PhoneBox.Agent;

/// <summary>TLS identity and the list of LAN addresses shown in a pairing QR. Nothing here contacts another host.</summary>
public static class Lan
{
    public static X509Certificate2 Certificate(string configDir)
    {
        var certPath = Path.Combine(configDir, "lan-cert.pfx");
        if (File.Exists(certPath))
        {
            try
            {
                return X509CertificateLoader.LoadPkcs12FromFile(certPath, null, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
            }
            catch (CryptographicException) { /* a corrupt old certificate is replaced below */ }
        }
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest($"CN=PhoneBox agent ({Environment.MachineName})", key, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, false));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(20));
        Directory.CreateDirectory(configDir);
        File.WriteAllBytes(certPath, cert.Export(X509ContentType.Pfx));
        return X509CertificateLoader.LoadPkcs12FromFile(certPath, null, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
    }

    public static string Fingerprint(X509Certificate2 cert) => Convert.ToHexString(SHA256.HashData(cert.RawData)).ToLowerInvariant();

    public static bool Matches(string? header, string token)
    {
        if (string.IsNullOrEmpty(header) || string.IsNullOrEmpty(token) || !header.StartsWith("Bearer ", StringComparison.Ordinal)) return false;
        return CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(header[7..]), System.Text.Encoding.UTF8.GetBytes(token));
    }

    /// <summary>Only RFC 1918 addresses are offered: the product has no public-network or overlay-network mode.</summary>
    public static bool IsPrivateLanV4(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = address.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168);
    }

    public static List<string> NormalizeExtraHosts(IEnumerable<string>? hosts)
    {
        var result = new List<string>();
        foreach (var raw in hosts ?? [])
        {
            if (raw is null) continue;
            var text = raw.Trim();
            if (!IPAddress.TryParse(text, out var address) || address.ToString() != text || !IsPrivateLanV4(address)) continue;
            if (!result.Contains(text)) result.Add(text);
            if (result.Count == 6) break;
        }
        return result;
    }

    internal static bool ShouldSkipAdapter(string desc, bool hasIpv4Gateway) =>
        !hasIpv4Gateway && (desc.Contains("Virtual", StringComparison.OrdinalIgnoreCase) || desc.Contains("vEthernet", StringComparison.OrdinalIgnoreCase)
            || desc.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) || desc.Contains("WSL", StringComparison.OrdinalIgnoreCase)
            || desc.Contains("VMware", StringComparison.OrdinalIgnoreCase) || desc.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase));

    /// <summary>The configured extras first, then detected private IPv4 LAN addresses, at most eight in all.</summary>
    public static IReadOnlyList<string> Addresses(IEnumerable<string>? extraHosts = null)
    {
        var extras = NormalizeExtraHosts(extraHosts);
        var detected = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var props = ni.GetIPProperties();
                var hasGateway = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork);
                if (ShouldSkipAdapter(ni.Description + " " + ni.Name, hasGateway)) continue;
                foreach (var ua in props.UnicastAddresses)
                {
                    if (!IsPrivateLanV4(ua.Address)) continue;
                    var text = ua.Address.ToString();
                    if (!extras.Contains(text) && !detected.Contains(text)) detected.Add(text);
                }
            }
        }
        catch (NetworkInformationException) { }
        return extras.Concat(detected).Take(8).ToList();
    }

    public static bool IsPhonePath(string method, PathString path)
    {
        if (HttpMethods.IsGet(method)) return path == "/api/state" || path == "/api/stream";
        return HttpMethods.IsPost(method) && path.StartsWithSegments("/api/run", out var rest)
            && rest.Value is { Length: > 1 } id && id[1..].All(char.IsAsciiDigit);
    }

    public static bool IsPairingClaim(string method, PathString path) =>
        HttpMethods.IsPost(method) && path == "/api/pair/claim";
}
