using System.Net.Http;

namespace RocketViewer;

public partial class MainWindow
{
    private async Task MonitorTournaments()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 1_000_000 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("RocketViewer/1.0");
        Tournament[] schedule = [];
        var refresh = DateTimeOffset.MinValue;
        bool stale = false;
        while (!_shutdown)
        {
            if (DateTimeOffset.UtcNow >= refresh)
            {
                try
                {
                    var html = await http.GetStringAsync("https://rocket-league.com/tournaments");
                    var entries = Tournament.Parse(html);
                    stale = entries.Length == 0;
                    if (!stale) schedule = entries;
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
                {
                    stale = true;
                }
                refresh = DateTimeOffset.UtcNow.AddMinutes(30);
            }

            var now = DateTimeOffset.Now;
            if (Tournament.Next(schedule, now) is { } next)
            {
                var local = next.Start.LocalDateTime;
                var day = local.Date == now.Date ? "heute" :
                    local.Date == now.Date.AddDays(1) ? "morgen" : local.ToString("dd.MM.");
                TournamentInfo.Text = $"Nächstes EU-Turnier · {day} um {local:HH:mm} Uhr · {next.Mode}"
                    + (stale ? " · letzter bekannter Stand" : "");
            }
            else TournamentInfo.Text = "EU-Turniere · kein aktueller Termin verfügbar";
            await Task.Delay(TimeSpan.FromSeconds(10));
        }
    }
}
