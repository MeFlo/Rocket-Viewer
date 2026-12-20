using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace RocketViewer;

internal static class GameSetup
{
    private const string Section = "[TAGame.MatchStatsExporter_TA]";
    internal static string Configure(string installation, int port)
    {
        if (GameCapture.ProcessStarted() is not null)
            throw new InvalidOperationException("Rocket League schließen und die Einrichtung erneut starten.");

        IEnumerable<string> roots = installation.Length == 0 ? FindInstallations() : [installation];
        var files = roots.Distinct(StringComparer.OrdinalIgnoreCase).Select(path =>
        {
            string directory = Path.Combine(path, "TAGame", "Config");
            string primary = Path.Combine(directory, "TAStatsAPI.ini");
            return File.Exists(primary) ? primary : Path.Combine(directory, "DefaultStatsAPI.ini");
        }).Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (files.Length != 1)
            throw new InvalidOperationException("Installation nicht eindeutig gefunden. Den Ordner mit TAGame auswählen.");

        string file = files[0];
        string previous = File.ReadAllText(file);
        string updated = Ini(previous, port);
        if (previous != updated)
        {
            File.Copy(file, $"{file}.rocket-viewer-{DateTime.UtcNow.Ticks}.bak");
            string temporary = file + ".rocket-viewer.tmp";
            File.WriteAllText(temporary, updated, new UTF8Encoding(false));
            File.Move(temporary, file, overwrite: true);
        }
        return file;
    }

    internal static string Ini(string original, int port)
    {
        string separator = original.Contains("\r\n") ? "\r\n" : "\n";
        var lines = Regex.Split(original, "\r?\n").ToList();
        int first = lines.FindIndex(line => line.Trim().Equals(Section, StringComparison.OrdinalIgnoreCase));
        string[] fields = ["PacketSendRate=120", "Port=0", $"WebPort={port}"];
        if (first < 0)
            return string.Join(separator, new[] { original.TrimEnd(), "", Section }.Concat(fields).Append("")).TrimStart();
        int last = lines.FindIndex(first + 1, line => line.TrimStart().StartsWith('['));
        if (last < 0) last = lines.Count;
        var keys = new HashSet<string>(["PacketSendRate", "Port", "WebPort"], StringComparer.OrdinalIgnoreCase);
        return string.Join(separator, lines.Take(first + 1).Concat(fields)
            .Concat(lines.Skip(first + 1).Take(last - first - 1).Where(line => !keys.Contains(line.Split('=')[0].Trim())))
            .Concat(lines.Skip(last)));
    }

    private static IEnumerable<string> FindInstallations()
    {
        string steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
        yield return Path.Combine(steam, "steamapps", "common", "rocketleague");
        string libraries = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(libraries))
            foreach (Match match in Regex.Matches(File.ReadAllText(libraries), "\"path\"\\s+\"([^\"]+)\""))
                yield return Path.Combine(match.Groups[1].Value.Replace(@"\\", @"\"), "steamapps", "common", "rocketleague");

        string manifests = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "EpicGamesLauncher", "Data", "Manifests");
        if (!Directory.Exists(manifests)) yield break;
        foreach (string file in Directory.EnumerateFiles(manifests, "*.item"))
        {
            string? path = ReadEpicManifest(file);
            if (path is not null) yield return path;
        }
    }

    private static string? ReadEpicManifest(string file)
    {
        try
        {
            using var manifest = JsonDocument.Parse(File.ReadAllText(file));
            return manifest.RootElement.TryGetProperty("DisplayName", out var name) &&
                string.Equals(name.GetString(), "Rocket League", StringComparison.OrdinalIgnoreCase) &&
                manifest.RootElement.TryGetProperty("InstallLocation", out var path) ? path.GetString() : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
