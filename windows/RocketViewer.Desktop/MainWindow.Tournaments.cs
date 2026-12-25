using System.Text.Json;

namespace RocketViewer;

public partial class MainWindow
{
    private async Task MonitorTournaments()
    {
        var cache = Path.Combine(Settings.Root,"eu-tournaments.json");
        Tournament[] schedule = [];
        try {
            if (File.Exists(cache))
                schedule = JsonSerializer.Deserialize<Tournament[]>(await File.ReadAllTextAsync(cache))?
                    .Where(t => t != null && !string.IsNullOrWhiteSpace(t.Mode)).OrderBy(t => t.Start).ToArray() ?? [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        var refresh = DateTimeOffset.MinValue;
        bool stale = true;
        while (!_shutdown)
        {
            if (DateTimeOffset.UtcNow >= refresh)
            {
                try
                {
                    var entries = await Tournament.Download();
                    stale = Tournament.Next(entries, DateTimeOffset.UtcNow) == null;
                    if (!stale) {
                        schedule = entries;
                        Directory.CreateDirectory(Settings.Root);
                        await File.WriteAllTextAsync(cache,JsonSerializer.Serialize(entries));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                {
                    stale = true;
                }
                refresh = DateTimeOffset.UtcNow.AddMinutes(stale ? 5 : 30);
                if (!stale && schedule.Last().Start < refresh) refresh = schedule.Last().Start;
            }

            var now = DateTimeOffset.Now;
            var listed = Tournament.Next(schedule, now);
            var next = listed ?? Tournament.WeeklyEstimate(now);
            var local = next.Start.LocalDateTime;
            var day = local.Date == now.Date ? "heute" :
                local.Date == now.Date.AddDays(1) ? "morgen" : local.ToString("dd.MM.");
            var label = listed == null ? "EU-Turnier (geschätzt)" : stale ? "EU-Turnier (gespeichert)" : "Nächstes EU-Turnier";
            TournamentInfo.Text = $"{label} · {day} um {local:HH:mm} Uhr · {next.Mode}";
            TournamentInfo.ToolTip = listed == null
                ? "Epic-Wochenplan · Aktuelle Termine nicht abrufbar. Sondertermine können abweichen."
                : "Rocket League Garage · Startzeit in deiner Zeitzone";
            await Task.Delay(TimeSpan.FromSeconds(10));
        }
    }
}
