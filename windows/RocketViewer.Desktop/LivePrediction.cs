using System.Text.Json.Nodes;

namespace RocketViewer;

internal sealed record LiveEstimate(int Matches, double? Points, double? Shots, double? Saves,
    int Similar, int Wins, int? Percent)
{
    internal const int ModelWeight = 10;

    internal static int? Chance(int? margin, int remaining, bool overtime, int wins, int similar)
    {
        if (margin is not int lead) return null;
        // Heuristic for evenly matched teams. The five-second floor allows
        // for the ball staying in play at 0:00. Overtime is sudden death.
        double seconds = overtime ? 0 : Math.Clamp(remaining, 0, 300);
        double scale = 0.65 * Math.Sqrt(305 / (seconds + 5));
        double baseline = 1 / (1 + Math.Exp(-scale * lead));
        double blended = (ModelWeight * baseline + wins) / (ModelWeight + similar);
        return Math.Clamp((int)Math.Round(100 * blended), 1, 99);
    }
}

internal sealed class LivePrediction
{
    private sealed record Goal(int Remaining, int Change, bool Overtime);
    private sealed record Game(string Id, bool Won, int? Points, int? Shots, int? Saves,
        Goal[]? Timeline, int LastClock, bool Overtime);
    private readonly Dictionary<(string Slot, int Playlist),List<Game>> games = new();

    internal LivePrediction(IEnumerable<JsonObject> history)
    {
        foreach (var row in history.Where(LiveHistory.Eligible)
            .DistinctBy(r => (GameCapture.Str(r,"id"),GameCapture.Str(r,"player"))))
        {
            bool mixed = GameCapture.Str(row,"origin") == "live+replay";
            var result = GameCapture.Str(row, mixed ? "liveResult" : "result");
            if (result is not ("Sieg" or "Niederlage") || GameCapture.Flag(row,"late") ||
                GameCapture.Flag(row,"rejoined") || GameCapture.Integer(row,"gaps") > 0 ||
                GameCapture.Str(row,"player") is not string slot ||
                GameCapture.Integer(row,"playlist") is not int playlist) continue;

            var stats = LiveHistory.Personal(row);
            int team = GameCapture.Integer(stats,"TeamNum")!.Value;
            var events = row["events"]!.AsArray().OfType<JsonObject>().ToArray();
            bool overtime = events.Any(e => GameCapture.Flag(e,"overtime"));
            int lastClock = events.Where(e => !GameCapture.Flag(e,"overtime"))
                .Select(e => GameCapture.Integer(e,"clock")).OfType<int>()
                .Where(s => s is >= 0 and <= 300).DefaultIfEmpty(301).Min();
            // A shortened game does not supply a five-minute performance baseline.
            if (lastClock > 300 && !overtime) continue;
            int? Stat(string field) => GameCapture.Integer(stats,field) is int v && v >= 0 ? v : null;
            var sample = new Game(GameCapture.Str(row,"id")!, result == "Sieg", Stat("Score"), Stat("Shots"),
                Stat("Saves"), ReadGoals(events,team,row[mixed ? "liveScore" : "finalScore"] as JsonArray),
                overtime ? 0 : lastClock, overtime);
            if (!games.TryGetValue((slot,playlist),out var group)) games[(slot,playlist)] = group = [];
            group.Add(sample);
        }
    }

    private static Goal[]? ReadGoals(JsonObject[] events,int team,JsonArray? score)
    {
        if (score is not {Count:2} || !int.TryParse(score[team]?.ToString(),out int own) ||
            !int.TryParse(score[1-team]?.ToString(),out int other)) return null;
        var goals = new List<Goal>();
        foreach (var e in events)
        {
            if (GameCapture.Str(e,"event") != "GoalScored" || GameCapture.Flag(e,"replay") ||
                e["data"] is not JsonObject data || !LiveEventFeed.IsGoal(data)) continue;
            int? side = GameCapture.Integer(data["Scorer"] as JsonObject,"TeamNum");
            int? clock = GameCapture.Integer(e,"clock");
            bool overtime = GameCapture.Flag(e,"overtime");
            if (side is not (0 or 1) || (!overtime && clock is not (>=0 and <=300))) return null;
            goals.Add(new(clock ?? 0,side == team ? 1 : -1,overtime));
        }
        // Never reconstruct a lead from a partial sequence or duplicated replay goals.
        return goals.Count == own+other && goals.Count(g=>g.Change>0)==own ? goals.ToArray() : null;
    }

    internal LiveEstimate Calculate(string slot, int playlist, string? currentId, int remaining,
        int? margin, bool overtime)
    {
        var group = games.GetValueOrDefault((slot,playlist));
        int matches=0, similar=0, wins=0;
        var points = new Average();
        var shots = new Average();
        var saves = new Average();
        foreach (var game in group ?? [])
        {
            if (game.Id == currentId) continue;
            if (!game.Overtime && game.LastClock <= 5 && !overtime)
            {
                matches++;
                points.Add(game.Points);
                shots.Add(game.Shots);
                saves.Add(game.Saves);
            }
            if (game.Timeline == null || margin == null) continue;
            if (overtime)
            {
                if (!game.Overtime || margin != 0) continue;
            }
            else
            {
                if (game.LastClock > remaining) continue;
                int lead = 0;
                foreach (var goal in game.Timeline)
                    if (!goal.Overtime && goal.Remaining >= remaining) lead += goal.Change;
                if (Math.Clamp(lead,-3,3) != Math.Clamp(margin.Value,-3,3)) continue;
            }
            similar++;
            if (game.Won) wins++;
        }
        double progress = Math.Clamp(300-remaining,0,300) / 300d;
        return new(matches,points.At(progress),shots.At(progress),saves.At(progress),similar,wins,
            LiveEstimate.Chance(margin,remaining,overtime,wins,similar));
    }

    private struct Average
    {
        private double sum;
        private int count;
        internal void Add(int? value) { if (value is int n) { sum+=n; count++; } }
        internal double? At(double fraction) => count >= 5 ? fraction * sum / count : null;
    }
}
