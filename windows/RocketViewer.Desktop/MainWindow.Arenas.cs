using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

namespace RocketViewer;

public partial class MainWindow
{
    private CoachingMatch[] _arenaGames = [];
    private BreakAdvisor _breakAdvisor = new();
    private string? _breakMatch;

    private void UpdateArenas(Settings settings, CoachingMatch[] games, bool resetPlayer = false)
    {
        _arenaGames = games;
        int index = resetPlayer || ArenaPlayer.SelectedIndex < 0
            ? Array.IndexOf(Settings.Slots, settings.Player) : ArenaPlayer.SelectedIndex;
        ArenaPlayer.SelectionChanged -= ArenaPlayerChanged;
        ArenaPlayer.ItemsSource = Settings.Slots.Select(settings.NameFor).ToArray();
        ArenaPlayer.SelectedIndex = index;
        ArenaPlayer.SelectionChanged += ArenaPlayerChanged;
        DrawArenas();
    }

    private void ArenaPlayerChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ArenaPlayer?.SelectedIndex >= 0) DrawArenas();
    }

    private void DrawArenas()
    {
        if (ArenaPlayer.SelectedIndex < 0) return;
        var stats = new ArenaInsights(_arenaGames, Settings.Slots[ArenaPlayer.SelectedIndex]);
        ArenaRows.ItemsSource = stats.Rows;
        ArenaSummary.Text = stats.Games == 0 ? "Noch keine entschiedenen Matches mit bekannter Arena"
            : $"{stats.Games} Spiele · {stats.Rows.Length} Arenen · {100d * stats.Wins / stats.Games:0.#} % Siege";
        ArenaHint.Text = $"Gesamte Historie · Rangfolge nach Siegquote. Für den Vergleich oben zählen mindestens zwei Arenen mit je {ArenaInsights.Minimum} Spielen. Varianten werden getrennt gewertet.";
        string fallback = stats.Rows.Count(a => a.Games >= ArenaInsights.Minimum) >= 2
            ? "Alle gewerteten Arenen haben dieselbe Siegquote." : "Noch zu wenige Vergleichsspiele.";
        static string Names(ArenaRow[] rows) => rows.Length == 0 ? "–" : string.Join(" · ", rows.Select(a => a.Name));
        string Summary(ArenaRow[] rows) => rows.Length == 0 ? fallback :
            $"{rows[0].Rate} Siege · {rows.Sum(a => a.Wins)} von {rows.Sum(a => a.Games)} Spielen";
        ArenaBest.Text = Names(stats.Best);
        ArenaWorst.Text = Names(stats.Worst);
        ArenaBestStats.Text = Summary(stats.Best);
        ArenaWorstStats.Text = Summary(stats.Worst);
    }

    private void ObserveBreak(CaptureRecord record)
    {
        if (_simulation || _shutdown) return;
        if (record.Event is "SessionEnded" or "SessionStarted")
        {
            HideBreak();
            return;
        }
        if (record.MatchGuid is not string match || record.MatchType is "training" or "freeplay") return;
        if (_breakMatch != null && _breakMatch != match && record.Event == "UpdateState") HideBreak();
        int? winner;
        if (record.Event == "UpdateState")
        {
            var game = record.Data["Game"] as JsonObject;
            if (!GameCapture.Flag(game, "bHasWinner")) return;
            winner = GameCapture.Str(game, "Winner") switch { "Blue" => 0, "Orange" => 1, _ => null };
            if (winner == null) return;
        }
        else if (record.Event is "MatchEnded" or "MatchDestroyed")
            winner = GameCapture.Integer(record.Data, "WinnerTeamNum");
        else return;

        JsonObject? state = record.Event == "UpdateState" ? record.Data : null;
        var player = FindPlayer(state, _settings.Player);
        if (player == null && _own?.MatchGuid == match) player = FindPlayer(_own.Data, _settings.Player);
        if (_breakAdvisor.Finish(record.SessionId, match, DateTimeOffset.UtcNow, GameCapture.Integer(player,"TeamNum"), winner))
            ShowBreak(match);
    }

    private void DismissBreak(object sender, RoutedEventArgs args) => HideBreak();
    private void HideBreak()
    {
        _breakMatch = null;
        BreakBanner.Visibility = Visibility.Collapsed;
    }

    private async void ShowBreak(string match)
    {
        _breakMatch = match;
        BreakText.Text = $"{BreakAdvisor.Threshold} Niederlagen in Folge. Wie wäre es mit fünf Minuten Pause vor dem nächsten Match?";
        BreakBanner.Visibility = Visibility.Visible;
        if (!IsVisible || WindowState == WindowState.Minimized)
            _tray.ShowBalloonTip(5000, "Rocket Viewer", BreakText.Text, System.Windows.Forms.ToolTipIcon.Info);
        await Task.Delay(TimeSpan.FromMinutes(5));
        if (!_shutdown && _breakMatch == match) HideBreak();
    }
}
