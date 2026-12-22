using System.Text.Json.Nodes;

namespace RocketViewer;

public partial class AnalysisPanel
{
    private sealed record Performance(string Spieler, int Spiele, int? Tore, int? Schüsse,
        string Trefferquote, int? Vorlagen, int? Paraden, int? Punkte);

    private void ShowPerformance()
    {
        if (PerformanceRows == null || Table == null) return;
        var selected = Table.SelectedItems.OfType<Row>().Where(byRow.ContainsKey).Select(r => byRow[r]).ToArray();
        var rows = (selected.Length > 0 ? selected : visible).Where(m => m.done && (m.stats != null || m.replay != null)).ToArray();
        var withReplay = rows.Where(m => m.replay != null).ToArray();
        var games = withReplay.DistinctBy(m=>m.id).ToArray();
        var output = new List<Performance>();
        var details = new List<string>();
        Performance Summary(string name, JsonObject[] players)
        {
            int? Total(string key) => players.All(p => GameCapture.Integer(p,key) != null)
                ? players.Sum(p => GameCapture.Integer(p,key)) : null;
            var goals = Total("Goals");
            var shots = Total("Shots");
            return new(name, players.Length, goals, shots,
                goals.HasValue && shots.HasValue ? Rate(goals.Value, shots.Value) : "–",
                Total("Assists"), Total("Saves"), Total("Score"));
        }
        PerformanceScope.Text = (selected.Length > 0 ? "Auswahl" : "Gefilterte Spiele") +
            $" · {rows.DistinctBy(m=>m.id).Count()} abgeschlossene Matches mit Spielerdaten · {withReplay.DistinctBy(m=>m.id).Count()} mit Replay. Trefferquote = Tore / Schüsse. Fehlende Werte erscheinen als –.";
        foreach (var group in rows.Where(m=>m.stats != null).GroupBy(m=>m.player))
            output.Add(Summary(settings.NameFor(group.Key), group.Select(m=>m.stats!).ToArray()));

        if (games.Length > 0)
        {
            foreach (int side in new[] { 0, 1 })
            {
                var teamRows = games.SelectMany(m=>m.replay!["Players"]!.AsArray().OfType<JsonObject>())
                    .Where(p=>GameCapture.Integer(p,"TeamNum")==side).ToArray();
                int goals = games.Sum(m=>LiveMatchState.TeamScore(m.replay,side) ?? 0);
                int conceded = games.Sum(m=>LiveMatchState.TeamScore(m.replay,1-side) ?? 0);
                int shots = teamRows.Sum(p=>GameCapture.Integer(p,"Shots") ?? 0);
                int saves = teamRows.Sum(p=>GameCapture.Integer(p,"Saves") ?? 0);
                details.Add($"{LiveMatchState.TeamLabel(side)} · {goals}:{conceded} Tore · {shots} Schüsse · {Rate(goals,shots)} Trefferquote · {saves} Paraden");
            }
        }
        foreach (var group in withReplay.Where(m=>m.Stat("TeamNum") is 0 or 1).GroupBy(m=>m.player))
        {
            int goals = 0, conceded = 0, shots = 0, against = 0, saves = 0, assists = 0, clean = 0;
            int involved = 0, personalSaves = 0;
            foreach (var match in group)
            {
                var state = match.replay!;
                int team = match.Stat("TeamNum")!.Value;
                goals += LiveMatchState.TeamScore(state,team) ?? 0;
                int opponent = LiveMatchState.TeamScore(state,1-team) ?? 0;
                conceded += opponent;
                if (opponent == 0) clean++;
                involved += (match.Stat("Goals") ?? 0) + (match.Stat("Assists") ?? 0);
                personalSaves += match.Stat("Saves") ?? 0;
                foreach (var p in state["Players"]!.AsArray().OfType<JsonObject>())
                {
                    if (GameCapture.Integer(p,"TeamNum") == team)
                    {
                        shots += GameCapture.Integer(p,"Shots") ?? 0;
                        saves += GameCapture.Integer(p,"Saves") ?? 0;
                        assists += GameCapture.Integer(p,"Assists") ?? 0;
                    }
                    else against += GameCapture.Integer(p,"Shots") ?? 0;
                }
            }
            details.Add($"Team von {settings.NameFor(group.Key)} · {group.Count()} Replays\n" +
                $"Offensive   {goals} Tore aus {shots} Schüssen ({Rate(goals,shots)}) · {assists} Vorlagen · {Rate(involved,goals)} persönliche Torbeteiligung\n" +
                $"Defensive   {conceded} Gegentore · {against} gegnerische Schüsse · {saves} Paraden ({Rate(personalSaves,saves)} persönlich) · {clean} Spiele ohne Gegentor");
        }
        if (games.Length == 1 && rows.DistinctBy(m=>m.id).Count() == 1)
        {
            var state = withReplay[0].replay!;
            var players = state["Players"]!.AsArray().OfType<JsonObject>().ToArray();
            string Label(int i) => GameCapture.Str(players[i],"PlayerSlot") is string slot ? settings.NameFor(slot) : $"Nr. {i+1}";
            output.Clear();
            foreach (var i in Enumerable.Range(0,players.Length).OrderBy(i=>GameCapture.Integer(players[i],"TeamNum")))
                output.Add(Summary($"{LiveMatchState.TeamLabel(GameCapture.Integer(players[i],"TeamNum"))} · {Label(i)}", [players[i]]));
            var events = state["Replay"]!["goals"]!.AsArray().OfType<JsonObject>().OrderBy(g=>GameCapture.Integer(g,"second")).ToArray();
            int margin = 0, lastLeader = 0, changes = 0, ties = 0;
            foreach (var goal in events)
            {
                margin += GameCapture.Integer(goal,"team") == 0 ? 1 : -1;
                if (margin == 0) { ties++; continue; }
                if (lastLeader != 0 && Math.Sign(margin) != lastLeader) changes++;
                lastLeader = Math.Sign(margin);
            }
            var timeline = events
                .Select(g => $"{TimeSpan.FromSeconds(GameCapture.Integer(g,"second") ?? 0):mm\\:ss} {LiveMatchState.TeamLabel(GameCapture.Integer(g,"team"))}" +
                    (GameCapture.Integer(g,"scorer") is int index && index >= 0 && index < players.Length ? $" · {Label(index)}" : ""));
            details.Add($"Torfolge im Replay · {ties} Ausgleichstore · {changes} Führungswechsel\n" + string.Join("   /   ", timeline));
        }
        if (withReplay.Length == 0) details.Add("Für den Teamvergleich ein Spiel mit Replay auswählen oder die Historie mit dem Filter „Mit Replay“ laden.");
        TeamBreakdown.Text = string.Join("\n\n",details);
        PerformanceRows.ItemsSource = output;
    }
}
