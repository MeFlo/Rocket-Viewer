using System.Windows.Media;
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
        Task<Tournament[]>? download = null;
        while (!_shutdown)
        {
            if (download == null && DateTimeOffset.UtcNow >= refresh)
                download = Tournament.Download();
            if (download is { IsCompleted: true })
            {
                try
                {
                    var entries = await download;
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
                download = null;
                refresh = DateTimeOffset.UtcNow.AddMinutes(stale ? 5 : 15);
                if (!stale && schedule.Last().Start < refresh) refresh = schedule.Last().Start;
            }

            var now = DateTimeOffset.Now;
            if (Tournament.Next(schedule, now) is { } next)
            {
                var local = next.Start.LocalDateTime;
                var day = local.Date == now.Date ? "heute" :
                    local.Date == now.Date.AddDays(1) ? "morgen" : local.ToString("dd.MM.");
                var label = stale ? "EU-Turnier (gespeichert)" : "Nächstes EU-Turnier";
                TournamentInfo.Text = $"{label} · {day} um {local:HH:mm} Uhr · {next.Mode}";
                var countdown = next.Countdown(now);
                TournamentClock.Text = $"  ·  noch {countdown.Text}";
                TournamentClock.Foreground = countdown.MinutesThreshold switch
                {
                    5 => _settings.LightTheme ? Brushes.Firebrick : Brushes.Salmon,
                    15 => _settings.LightTheme ? Brushes.SaddleBrown : Brushes.Orange,
                    _ => (Brush)FindResource("Accent")
                };
            }
            else
            {
                TournamentInfo.Text = download != null ? "EU-Turniere werden geladen …" :
                    "EU-Turniere · kein bestätigter Termin verfügbar";
                TournamentClock.Text = "";
            }
            await Task.Delay(1000);
        }
    }
}
