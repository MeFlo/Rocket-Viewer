using System.Text.Json;
using RocketViewer;

internal static class SettingsChecks
{
    internal static void Run()
    {
        string path = Path.GetTempFileName();
        try
        {
            foreach (var invalid in new[]
            {
                "null", """{"verifiedPlaylists":null}""", """{"accounts":null}""",
                """{"accounts":{"spieler1":null}}""", """{"playerNames":null}""",
                """{"token":null}""", """{"gamePort":65536}"""
            })
            {
                File.WriteAllText(path, invalid);
                try { Settings.Read(path); }
                catch (JsonException) { continue; }
                throw new Exception($"Ungültige Einstellungen akzeptiert: {invalid}");
            }

            File.WriteAllText(path, """{"gamePort":49125,"verifiedPlaylists":{}}""");
            var draft = Settings.Read(path);
            if (draft.GamePort != 49125 || draft.GameEndpoint != new Uri("ws://127.0.0.1:49125"))
                throw new Exception("Die Kontosuche muss den importierten Stats-API-Port nutzen.");
            if (draft.VerifiedPlaylists.GetValueOrDefault(34) != "turnier")
                throw new Exception("Die Migration älterer Einstellungen fehlt.");
        }
        finally { File.Delete(path); }
    }
}
