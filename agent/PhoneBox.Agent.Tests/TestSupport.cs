using System.Text.Json;

namespace PhoneBox.Agent.Tests;

internal static class Repo
{
    public static string Root { get; } = Find();

    private static string Find()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "contracts", "phonebox-control.v1.json"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("repository root (contracts/phonebox-control.v1.json) was not found");
    }

    public static string PathOf(params string[] parts) => Path.Combine([Root, .. parts]);
}

internal static class Sample
{
    public const string RealShape = """
    {
      "now":"2026-12-27T22:40:05+08:00","sampledAt":"2026-12-27T22:40:01+08:00",
      "cpu":{"name":"CPU A","usagePercent":4.5,"packageWatts":36.5,"packageCelsius":43.9},
      "memory":{"usedPercent":46.7},
      "gpus":[
        {"name":"Discrete GPU","usagePercent":30.0,"watts":27.9,"celsius":41.1,"dedicatedUsedMiB":1796.2},
        {"name":"Integrated GPU","usagePercent":0.0,"watts":3.8,"celsius":36.0,"dedicatedUsedMiB":0.5}
      ],
      "networkAdapters":[{"name":"WLAN","kind":"wifi","sendKiBps":2.2,"receiveKiBps":12.0}],
      "disks":[{"index":0},{"index":1}]
    }
    """;

    public static string With(string? from, string to, string source = RealShape) => source.Replace(from ?? "", to);
}
