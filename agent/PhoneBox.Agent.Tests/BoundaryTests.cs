using Xunit;

namespace PhoneBox.Agent.Tests;

/// <summary>Negative boundary checks: the product runtime has no public distribution/update/data-source origins.</summary>
public class BoundaryTests
{
    private static IEnumerable<string> RuntimeFiles()
    {
        var roots = new[]
        {
            Repo.PathOf("agent", "PhoneBox.Agent"),
            Repo.PathOf("android", "app", "src", "main", "assets", "www"),
        };
        foreach (var root in roots)
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.StartsWith("bin/", StringComparison.OrdinalIgnoreCase) || relative.StartsWith("obj/", StringComparison.OrdinalIgnoreCase)) continue;
            if (file.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)
                || file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                || file.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)) continue;
            yield return file;
        }
    }

    [Fact]
    public void Runtime_ContainsNoPublicHostOrExternalDataSource()
    {
        string[] needles =
        [
            "github.com", "api.github.com", "raw.githubusercontent.com", "ersinkoc.github.io", "open-meteo.com", "coinGecko".ToLowerInvariant(),
            "api.spotify.com", "discord.com/api", "slack.com/api", "tencent", "guba.eastmoney", "radio-browser", "lrclib.net", "api.telegram.org",
        ];
        foreach (var file in RuntimeFiles())
        {
            var text = File.ReadAllText(file);
            foreach (var needle in needles)
                Assert.False(text.Contains(needle, StringComparison.OrdinalIgnoreCase), $"{needle} found in {Path.GetFileName(file)}");
        }
    }

    [Fact]
    public void Runtime_HasNoOutboundHttpClientOrUpdateEndpoint()
    {
        var source = RuntimeFiles().Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
            || f.EndsWith(".js", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".html", StringComparison.OrdinalIgnoreCase));
        foreach (var file in source)
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("new HttpClient", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("/api/update", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("appQr", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Runtime_UsesRelativeApiOnly_InPhoneAssets()
    {
        var www = Repo.PathOf("android", "app", "src", "main", "assets", "www");
        foreach (var file in Directory.EnumerateFiles(www, "*.*", SearchOption.TopDirectoryOnly).Where(f => f.EndsWith(".js") || f.EndsWith(".html") || f.EndsWith(".css")))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotMatch(new System.Text.RegularExpressions.Regex(@"(?:src|href)\s*=\s*[""']https?://", System.Text.RegularExpressions.RegexOptions.IgnoreCase), text);
            Assert.DoesNotContain("fetch('http", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("new EventSource('http", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void PublicCompatibilityShapes_AreStillPresent()
    {
        Assert.Contains("phonebox://pair?v=1", File.ReadAllText(Repo.PathOf("agent", "PhoneBox.Agent", "Pairing.cs")));
        Assert.Contains("StateSignal.Poke()", File.ReadAllText(Repo.PathOf("agent", "PhoneBox.Agent", "Control.cs")));
        Assert.Contains("StateFrameCache", File.ReadAllText(Repo.PathOf("agent", "PhoneBox.Agent", "Program.cs")));
        Assert.Contains("StateParts.Read", File.ReadAllText(Repo.PathOf("agent", "PhoneBox.Agent", "StateService.cs")));
        Assert.Contains(".pair-qrs", File.ReadAllText(Repo.PathOf("agent", "PhoneBox.Agent", "settings.css")));
    }
}
