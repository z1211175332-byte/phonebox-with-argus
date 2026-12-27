using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace PhoneBox.Agent.Tests;

public class ContractTests
{
    private sealed record Entry(int Id, string Key, string Kind, string Label, string Icon, string? Unit = null);
    private sealed record Document(string Name, int Version, string CfgVersion, Entry[] Entries);

    [Fact]
    public void Json_CSharp_AndJavaScript_AreOneCompileTimeTable()
    {
        var doc = JsonSerializer.Deserialize<Document>(File.ReadAllText(Repo.PathOf("contracts", "phonebox-control.v1.json")),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal(1, doc.Version);
        Assert.Equal(ControlContract.Version, doc.Version);
        Assert.Equal(ControlContract.CfgVersion, doc.CfgVersion);
        Assert.Equal("1", doc.CfgVersion);
        Assert.Equal(doc.Entries.Length, doc.Entries.Select(e => e.Id).Distinct().Count());
        Assert.Equal(doc.Entries.Length, doc.Entries.Select(e => e.Key).Distinct().Count());
        Assert.Equal(doc.Entries.Length, doc.Entries.Select(e => e.Label).Distinct().Count());
        Assert.All(doc.Entries, e => Assert.Contains(e.Kind, new[] { "ACTION", "VALUE", "LIST", "STATE" }));
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 },
            doc.Entries.Where(e => e.Key.StartsWith("reading.", StringComparison.Ordinal)).Select(e => e.Id).ToArray());
        Assert.Equal(2, doc.Entries.Count(e => e.Kind == "VALUE"));
        Assert.Contains(doc.Entries, e => e.Kind == "LIST");
        Assert.Contains(doc.Entries, e => e.Kind == "ACTION");

        var generated = File.ReadAllText(Repo.PathOf("agent", "PhoneBox.Agent", "ControlContract.g.cs"));
        foreach (var entry in doc.Entries)
        {
            var pascal = string.Concat(entry.Key.Split('.').Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
            Assert.Matches(new Regex($@"public const int {Regex.Escape(pascal)} = {entry.Id};"), generated);
        }
        var js = File.ReadAllText(Repo.PathOf("android", "app", "src", "main", "assets", "www", "contract.js"));
        Assert.Contains($"export const TABLE_VERSION = {doc.Version};", js);
        Assert.Contains($"export const CFG_VERSION = \"{doc.CfgVersion}\";", js);
        foreach (var entry in doc.Entries) Assert.Contains($"\"{entry.Key}\"", js);
        Assert.False(string.IsNullOrWhiteSpace(generated));
    }

    [Fact]
    public void Contract_V1_CoversOnlyTheNamedControls()
    {
        var doc = JsonSerializer.Deserialize<Document>(File.ReadAllText(Repo.PathOf("contracts", "phonebox-control.v1.json")),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var keys = doc.Entries.Select(e => e.Key).ToHashSet();
        Assert.Contains("master.volume", keys);
        Assert.Contains("app.volume", keys);
        Assert.Contains("output.select", keys);
        Assert.Contains("wifi.enable", keys);
        Assert.Contains("wifi.disable", keys);
        Assert.Contains("wifi.connect", keys);
        Assert.Contains("wifi.disconnect", keys);
        Assert.Contains("bluetooth.enable", keys);
        Assert.Contains("bluetooth.disable", keys);
        Assert.Contains("bluetooth.connect", keys);
        Assert.Contains("bluetooth.disconnect", keys);
        Assert.Contains("system.shutdown", keys);
        Assert.DoesNotContain(doc.Entries, e => e.Key.Contains("shell", StringComparison.OrdinalIgnoreCase)
            || e.Key.Contains("cmd", StringComparison.OrdinalIgnoreCase) || e.Key.Contains("script", StringComparison.OrdinalIgnoreCase));
        var shutdown = doc.Entries.Single(e => e.Key == "system.shutdown");
        Assert.True(JsonDocument.Parse(File.ReadAllText(Repo.PathOf("contracts", "phonebox-control.v1.json")))
            .RootElement.GetProperty("entries").EnumerateArray().Single(e => e.GetProperty("id").GetInt32() == shutdown.Id).GetProperty("confirm").GetBoolean());
    }
}
