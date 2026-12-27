using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PhoneBox.Agent;

public sealed class AgentConfig
{
    public LanConfig Lan { get; set; } = new();
    public ArgusConfig Argus { get; set; } = new();
}

public sealed class LanConfig
{
    public bool Enabled { get; set; } = true;
    public int Port { get; set; } = 8766;
    public string Token { get; set; } = "";
    public List<string> ExtraHosts { get; set; } = [];
}

public sealed class ArgusConfig
{
    /// <summary>Empty means the standard install location, then argus.exe on PATH.</summary>
    public string Executable { get; set; } = "";
    public int PollMs { get; set; } = 1000;
}

public sealed class AgentRuntimeOptions
{
    public string ConfigPath { get; init; } = "";
    public int LocalPort { get; init; } = 8765;
    public int? LanPortOverride { get; init; }
    public bool ForceNoLan { get; init; }
    public bool NoArgus { get; init; }
    public bool NoWireless { get; init; }
    public bool PrintConfig { get; init; }

    public static AgentRuntimeOptions Parse(string[] args)
    {
        var configPath = DefaultConfigPath();
        var localPort = 8765;
        int? lanPort = null;
        var noLan = false;
        var noArgus = false;
        var noWireless = false;
        var print = false;
        for (var i = 0; i < args.Length; i++)
        {
            string Next()
            {
                if (++i >= args.Length) throw new ArgumentException("missing value after the previous option");
                return args[i];
            }
            switch (args[i])
            {
                case "--config": configPath = Path.GetFullPath(Next()); break;
                case "--port": localPort = ParsePort(Next(), "port", allowZero: false); break;
                case "--lan-port": lanPort = ParsePort(Next(), "lan-port", allowZero: false); break;
                case "--no-lan": noLan = true; break;
                case "--no-argus": noArgus = true; break;
                case "--no-wireless": noWireless = true; break;
                case "--print-config": print = true; break;
                default: throw new ArgumentException($"unknown option: {args[i]}");
            }
        }
        return new AgentRuntimeOptions
        {
            ConfigPath = configPath, LocalPort = localPort, LanPortOverride = lanPort, ForceNoLan = noLan, NoArgus = noArgus,
            NoWireless = noWireless, PrintConfig = print,
        };
    }

    private static int ParsePort(string text, string name, bool allowZero) =>
        int.TryParse(text, out var port) && port is >= 0 and <= 65535 && (allowZero || port > 0)
            ? port : throw new ArgumentException($"{name} must be between 1 and 65535");

    public static string DefaultConfigPath()
    {
        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(baseDir)) baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return Path.Combine(baseDir, "PhoneBox", "config.json");
    }
}

/// <summary>The small local settings store: only transport settings and the pairing token. No UI layout is distributed at runtime.</summary>
public sealed class ConfigStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    private readonly Lock _gate = new();
    private readonly string _path;
    private AgentConfig _value;

    public string Path => _path;
    public event Action? Changed;

    public ConfigStore(string path)
    {
        _path = System.IO.Path.GetFullPath(path);
        _value = Load(_path);
        var changed = false;
        if (string.IsNullOrEmpty(_value.Lan.Token))
        {
            _value.Lan.Token = NewToken();
            changed = true;
        }
        if (_value.Lan.Port is < 1 or > 65535) { _value.Lan.Port = 8766; changed = true; }
        if (_value.Argus.PollMs is < 1000 or > 2000) { _value.Argus.PollMs = 1000; changed = true; }
        NormalizeHosts(_value.Lan);
        if (changed || !File.Exists(_path)) Persist();
    }

    public AgentConfig Get()
    {
        lock (_gate) return Clone(_value);
    }

    public void RotateToken()
    {
        lock (_gate)
        {
            _value.Lan.Token = NewToken();
            Persist();
        }
        Changed?.Invoke();
    }

    private static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static AgentConfig Load(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<AgentConfig>(File.ReadAllText(path), Json) ?? new AgentConfig();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new AgentConfig();
    }

    private static AgentConfig Clone(AgentConfig source) => new()
    {
        Lan = new LanConfig
        {
            Enabled = source.Lan.Enabled, Port = source.Lan.Port, Token = source.Lan.Token,
            ExtraHosts = [.. source.Lan.ExtraHosts],
        },
        Argus = new ArgusConfig { Executable = source.Argus.Executable, PollMs = source.Argus.PollMs },
    };

    private static void NormalizeHosts(LanConfig lan) =>
        lan.ExtraHosts = Lan.NormalizeExtraHosts(lan.ExtraHosts).ToList();

    private void Persist()
    {
        var dir = System.IO.Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(dir);
        var tmp = _path + ".tmp-" + Environment.ProcessId;
        File.WriteAllText(tmp, JsonSerializer.Serialize(_value, Json) + Environment.NewLine);
        File.Move(tmp, _path, true);
        if (!OperatingSystem.IsWindows())
        {
            try { File.SetUnixFileMode(_path, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
        }
    }
}
