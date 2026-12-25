using System.Text.Json.Nodes;

namespace RocketViewer;

internal sealed record FormCell(string Code, string Description, bool Latest, int? Goals=null, string FinalScore="");

internal static class RecentForm
{
    // Chronological order, with missing matches padded on the left by For().
    internal static (int Wins, int Losses, string Rate, int Run, int? Delta) Summary(FormCell[] cells)
    {
        var current = cells.TakeLast(10).ToArray();
        int wins = current.Count(c => c.Code == "S"), losses = current.Count(c => c.Code == "N");
        int known = wins + losses;
        int? delta = cells.Length == 20 && cells.All(c => c.Code is "S" or "N")
            ? 10 * (wins - cells.Take(10).Count(c => c.Code == "S")) : null;
        return (wins, losses, known == 0 ? "–" : $"{100d * wins / known:0.#} %",
            current.Reverse().TakeWhile(c => c.Code == "S").Count(), delta);
    }

    internal static int Capacity(double width) => Math.Clamp((int)((width-345)/38), 5, 30);

    internal static object Row(JsonArray history,string slot,string name,int count)
    {
        var all=For(history,slot,30);
        var cells=all.TakeLast(count).ToArray();
        var known=cells.Where(c=>c.Code is "S" or "N").ToArray();
        var rate=known.Length==0?"–":(100d*known.Count(c=>c.Code=="S")/known.Length).ToString("0.#")+" %";
        var goals=cells.Average(c=>c.Goals)?.ToString("0.00")??"–";
        var code=all[^1].Code;
        int run=all.Reverse().TakeWhile(c=>c.Code==code).Count();
        string streak=code is "S" or "N" ? $"{run}{(run==all.Count(c=>c.Code!="–")?"+":"")} {code}" : "–";
        return new { Name=name, Cells=cells, Rate=rate, Goals=goals, Streak=streak, Code=code };
    }

    internal static FormCell[] For(JsonArray history, string slot,int count=5)
    {
        var cells = new List<FormCell>();
        foreach (var match in history.OfType<JsonObject>())
        {
            if (match["recordings"] is not JsonArray sources) continue;
            var rows = sources.OfType<JsonObject>().ToArray();
            var own = rows.FirstOrDefault(r => GameCapture.Str(r,"player") == slot);
            if (own is null || GameCapture.Str(own,"type") is not ("ranked" or "casual" or "turnier")) continue;
            var winners = rows.SelectMany(r =>
            {
                var game = r["state"]?["Game"] as JsonObject;
                int? confirmed = GameCapture.Flag(game, "bHasWinner")
                    ? GameCapture.Str(game, "Winner") switch { "Blue" => 0, "Orange" => 1, _ => (int?)null }
                    : null;
                return new[] { GameCapture.Integer(r,"winner"), confirmed };
            }).Where(n => n is 0 or 1).Distinct().ToArray();
            if (winners.Length == 0 && !rows.Any(r => r["ended"] != null) && own["left"] == null) continue;
            var players = own["state"]?["Players"] as JsonArray;
            var player = players?.OfType<JsonObject>().FirstOrDefault(p => GameCapture.Str(p,"PlayerSlot") == slot);
            var team = GameCapture.Integer(player,"TeamNum");
            if (team is not (0 or 1))
            {
                var teams = rows.SelectMany(r => (r["state"]?["Players"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
                    .Where(p => GameCapture.Str(p,"PlayerSlot") == slot)
                    .Select(p => GameCapture.Integer(p,"TeamNum")).Where(t => t is 0 or 1).Distinct().ToArray();
                if (teams.Length == 1) team = teams[0];
            }
            var code = winners.Length != 1 || team is not (0 or 1) ? "?" : winners[0] == team ? "S" : "N";
            string result = code switch
            {
                "S" => "Sieg",
                "N" => "Niederlage",
                _ when winners.Length > 1 => "Widersprüchliche Ergebnisse",
                _ when winners.Length == 1 => "Teamzuordnung fehlt",
                _ when own["left"] != null && own["ended"] == null => "Match verlassen · kein bestätigtes Ergebnis",
                _ => "Ergebnis unbekannt"
            };
            if (DateTimeOffset.TryParse(GameCapture.Str(match,"latest_at"),out var time))
                result += $" · {time.LocalDateTime:g}";
            int? goals = GameCapture.Integer(player,"Goals");
            string category = GameCapture.Str(own, "type") switch { "ranked" => "Ranked", "turnier" => "Turnier", "replay" => "Replay", _ => "Casual" };
            string mode = GameCapture.Integer(own["state"]?["Game"] as JsonObject, "PlaylistId") switch
            {
                1 or 10 => "1v1", 2 or 11 => "2v2", 3 or 13 => "3v3", 4 => "4v4", 34 => "Cup", _ => ""
            };
            var final = LiveMatchState.FinalRecording(sources)?["state"] as JsonObject;
            var confirmed = rows.Select(r => r["state"] as JsonObject).FirstOrDefault(s =>
                GameCapture.Flag(s?["Game"] as JsonObject,"bHasWinner") &&
                LiveMatchState.TeamScore(s,0) != null && LiveMatchState.TeamScore(s,1) != null);
            var score = LiveMatchState.PreferCompleteScore(final,confirmed);
            string finalScore = "–";
            if (code != "?" && LiveMatchState.TeamScore(score,0) is int b && LiveMatchState.TeamScore(score,1) is int o)
                finalScore = team == 0 ? $"{b}:{o}" : $"{o}:{b}";
            score ??= own["state"] as JsonObject;
            int? blue = LiveMatchState.TeamScore(score, 0);
            int? orange = LiveMatchState.TeamScore(score, 1);
            result += $"\n{category} {mode}".TrimEnd();
            if (blue.HasValue && orange.HasValue)
                result += (finalScore == "–" ? "\nLetzter Stand · " : "\n") + $"Blau {blue} : {orange} Orange";
            if (goals.HasValue) result += $"\nEigene Tore: {goals}";
            cells.Add(new(code,result,cells.Count == 0,goals,finalScore));
            if (cells.Count == count) break;
        }
        while (cells.Count < count) cells.Add(new("–","Kein weiteres Match geladen",false));
        cells.Reverse();
        return cells.ToArray();
    }
}
