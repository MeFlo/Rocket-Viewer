using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace RocketViewer;

internal sealed class Settings
{
    public string Player { get; set; } = "spieler1";
    public string Token { get; set; } = "";
    public string Server { get; set; } = "http://127.0.0.1:8080";
    public Dictionary<string, string> Accounts { get; set; } = new();
    public Dictionary<string, string> PlayerNames { get; set; } = new();
    public int ConfigurationVersion { get; set; }
    public Dictionary<int, string> VerifiedPlaylists { get; set; } = new()
    {
        [1] = "casual", [2] = "casual", [3] = "casual",
        [10] = "ranked", [11] = "ranked", [13] = "ranked", [34] = "turnier"
    };
    public int GamePort { get; set; } = 49124;
    public bool LightTheme { get; set; }
    public bool PixooEnabled { get; set; }
    public string PixooName { get; set; } = "";
    public int PixooBrightness { get; set; } = 60;
    public bool FullScreen { get; set; }
    public bool AutomaticViews { get; set; } = true;
    public bool ResumeSpotifyAtKickoff { get; set; } = true;
    public bool ShareSpotifyTitle { get; set; }
    public bool OwnGoals {get;set;}=true;
    public bool TeamGoals {get;set;}=true;
    public bool AgainstGoals {get;set;}=true;
    public bool OtherGoals {get;set;}
    public bool StreakNotice {get;set;}
    public bool RecordNotice {get;set;}
    public bool PerformanceNotice {get;set;}
    public bool GoalNotice { get; set; } = true;
    public bool AutoStart { get; set; }
    public string Installation { get; set; } = "";
    public string? OwnAccount => Accounts.GetValueOrDefault(Player);

    internal static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RocketViewer", "Windows");
    internal static readonly string Pathname = Path.Combine(Root, "settings.json");
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    internal static readonly string[] Slots = ["spieler1", "spieler2"];

    internal static Settings Read(string path)
    {
        var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Json)
            ?? throw new JsonException("Leere Konfiguration.");
        // JSON kann trotz nicht-nullbarer C#-Typen explizite null-Werte enthalten.
        if (settings.Player is null || settings.Token is null || settings.Server is null ||
            settings.PixooName is null || settings.Installation is null ||
            settings.Accounts is null || settings.Accounts.Values.Any(value => value is null) ||
            settings.PlayerNames is null || settings.PlayerNames.Values.Any(value => value is null) ||
            settings.VerifiedPlaylists is null || settings.VerifiedPlaylists.Values.Any(value => value is null))
            throw new JsonException("Die Konfiguration enthält ungültige null-Werte.");
        if (settings.GamePort is < 1 or > 65535)
            throw new JsonException("Der lokale Stats-API-Port ist ungültig.");
        if (settings.ConfigurationVersion < 1)
        {
            settings.VerifiedPlaylists.TryAdd(34, "turnier");
            settings.ConfigurationVersion = 1;
        }
        return settings;
    }

    internal bool RequiresRestart(Settings other) =>
        Server.TrimEnd('/') != other.Server.TrimEnd('/') || Token != other.Token ||
        Player != other.Player || GamePort != other.GamePort ||
        !Accounts.OrderBy(x => x.Key).SequenceEqual(other.Accounts.OrderBy(x => x.Key)) ||
        !VerifiedPlaylists.OrderBy(x => x.Key).SequenceEqual(other.VerifiedPlaylists.OrderBy(x => x.Key));

    internal Uri GameEndpoint => new($"ws://127.0.0.1:{GamePort}");

    internal string WidgetLabel(string key) => key switch
    {
        _ when key.StartsWith("1 · ", StringComparison.Ordinal) => NameFor("spieler1") + key[1..],
        _ when key.StartsWith("2 · ", StringComparison.Ordinal) => NameFor("spieler2") + key[1..],
        _ => key
    };

    internal string NameFor(string slot) =>
        slot == "unassigned" ? "Ohne Zuordnung" :
        DisplayName(PlayerNames.GetValueOrDefault(slot)) ?? (slot == "spieler2" ? "Spieler 2" : "Spieler 1");

    internal static string? DisplayName(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string name = new string(text.Trim().Where(character => !char.IsControl(character) && char.GetUnicodeCategory(character) != System.Globalization.UnicodeCategory.Format).Take(48).ToArray()).Trim();
        return name.Length > 0 ? name : null;
    }

    internal string? Validate(bool requireAccount)
    {
        if (PixooEnabled && PixooBrightness is < 1 or > 100)
            return "Die Pixoo-Helligkeit muss zwischen 1 und 100 liegen.";
        if (!Slots.Contains(Player)) return "Wähle Spieler 1 oder Spieler 2.";
        if (!Uri.TryCreate(Server, UriKind.Absolute, out var address) ||
            (address.Scheme != "https" && !(address.IsLoopback && address.Scheme == "http")) ||
            address.AbsolutePath != "/" || address.UserInfo.Length != 0 ||
            address.Query.Length != 0 || address.Fragment.Length != 0)
            return "Trage die HTTPS-Adresse des Servers ohne Pfad ein.";
        if (!Regex.IsMatch(Token, @"^[A-Za-z0-9_-]{32,128}$")) return "Trage deinen Spielertoken ein.";
        if (requireAccount && string.IsNullOrEmpty(OwnAccount)) return "Trage deine PrimaryId ein oder lies sie im Match aus.";
        if (Accounts.Count > 1 && Accounts.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count() != Accounts.Count)
            return "Beide Spieler benötigen unterschiedliche PrimaryIds.";
        if (Accounts.Any(pair => !Slots.Contains(pair.Key) ||
            !Regex.IsMatch(pair.Value, @"^(Steam|Epic)\|[a-zA-Z0-9_-]{1,80}\|\d{1,2}$", RegexOptions.IgnoreCase)))
            return "Die PrimaryId muss das Format Steam|ID|0 oder Epic|ID|0 haben.";
        return GamePort is < 1 or > 65535 ? "Der lokale Stats-API-Port ist ungültig." : null;
    }

    internal void Save()
    {
        Directory.CreateDirectory(Root);
        string temporary = Pathname + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, Json));
        File.Move(temporary, Pathname, overwrite: true);
    }

    internal void ApplyAutoStart()
    {
        using var run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if (AutoStart && Environment.ProcessPath is string exe)
            run.SetValue("RocketViewer", $"\"{exe}\" --background");
        else run.DeleteValue("RocketViewer", throwOnMissingValue: false);
    }
}
