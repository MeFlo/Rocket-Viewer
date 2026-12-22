using System.Text.Json.Nodes;

namespace RocketViewer;

internal sealed class DuoGame
{
    internal string Id { get; }
    internal DateTime Date { get; }
    internal string Player { get; }
    internal string Mode { get; }
    internal string Outcome { get; }
    internal bool Won => Outcome == "Sieg";
    internal bool Decided => Outcome is "Sieg" or "Niederlage";
    internal string? Car { get; }
    internal int? Deficit { get; }
    internal double? Longest { get; }
    internal JsonObject[] Goals { get; }
    internal CaptureRecord[] LiveEvents { get; } = [];
    internal bool Partial { get; }
    readonly JsonObject? stats;
    readonly JsonObject? liveStats;
    internal int? Stat(string field) => GameCapture.Integer(stats, field);
    internal int? LiveStat(string field) => GameCapture.Integer(liveStats, field);

    DuoGame(JsonObject row, DateTime date)
    {
        Id = row["id"]!.ToString();
        Date = date;
        Player = row["player"]!.ToString();
        Mode = row["mode"]?.ToString() ?? "";
        Outcome = row["result"]?.ToString() ?? "";
        stats = row["stats"] as JsonObject;
        if (row["origin"]?.ToString() != "replay" && row["category"]?.ToString() != "replay" &&
            row["liveDone"]?.GetValue<bool>() != false && row["liveConflict"]?.GetValue<bool>() != true)
            liveStats = row["liveStats"] as JsonObject ?? (row["origin"]?.ToString() == "live+replay" ? null : stats);
        Car = (stats?["Loadout"] as JsonArray)?.Select(x => x?.ToString()?.ToLowerInvariant())
            .FirstOrDefault(x => x?.StartsWith("body_") == true)?[5..];
        var actions = (row["events"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(e => e["data"] is JsonObject && e["event"]?.ToString() is "BallHit" or "GoalScored" or "RoundStarted" or "GoalReplayStart" or "MatchDestroyed" or "CountdownBegin")
            .OrderBy(e => e["at"]?.ToString()).Select(e => new CaptureRecord(e["at"]?.ToString() ?? "", "",
                e["replay"]?.GetValue<bool>() == true && e["event"]?.ToString() == "BallHit" ? "GoalReplayStart" :
                    e["event"]!.ToString(), (JsonObject)e["data"]!, Id)).ToArray();
        Goals = actions.Where(e => e.Event == "GoalScored" && LiveEventFeed.IsGoal(e.Data)).Select(e => e.Data).ToArray();
        if (Mode == "Team" && row["origin"]?.ToString() != "replay" && row["category"]?.ToString() != "replay")
            LiveEvents = actions;
        Partial = GameCapture.Integer(row,"gaps") > 0 || row["late"]?.GetValue<bool>() == true ||
            row["rejoined"]?.GetValue<bool>() == true;
        Longest = ShotOrigin.Extract(actions).Where(p => p.Slot == Player).Max(p => (double?)p.DistanceMetres);
        if (!Decided || Stat("TeamNum") is not (0 or 1) || row["conflict"]?.GetValue<bool>() == true) return;
        int? Score(int side) => row["finalScore"] is JsonArray { Count: 2 } score
            ? score[side]?.GetValue<int>() : LiveMatchState.TeamScore(row["replay"] as JsonObject, side);
        if (Score(0) is not int first || Score(1) is not int second) return;
        int team = Stat("TeamNum")!.Value;
        if (first == second || Won != (team == 0 ? first > second : second > first)) return;
        var order = Goals.Select(g => GameCapture.Integer(g["Scorer"] as JsonObject, "TeamNum")).ToArray();
        if (row["replay"]?["Replay"]?["goals"] is JsonArray timeline && timeline.Count == first + second)
            order = timeline.OfType<JsonObject>().OrderBy(g => GameCapture.Integer(g,"second")).Select(g => GameCapture.Integer(g,"team")).ToArray();
        if (order.Length != first + second || order.Count(s => s == 0) != first || order.Count(s => s == 1) != second) return;
        int diff = 0, behind = 0;
        foreach (var side in order)
        {
            diff += side == team ? -1 : 1;
            behind = Math.Max(behind, diff);
        }
        Deficit = behind;
    }

    internal static DuoGame[] Read(JsonArray matches)
    {
        return matches.OfType<JsonObject>()
            .Where(m => m["done"]?.GetValue<bool>() == true && m["aborted"]?.GetValue<bool>() != true &&
                m["conflict"]?.GetValue<bool>() != true && m["category"]?.ToString() is not ("training" or "freeplay") &&
                m["id"] != null && m["player"]?.ToString() is "spieler1" or "spieler2")
            .Select(m => DateTimeOffset.TryParse(m["at"]?.ToString(), out var at) ? new DuoGame(m, at.LocalDateTime) : null)
            .OfType<DuoGame>().DistinctBy(g => (g.Id,g.Player)).OrderBy(g => g.Date).ToArray();
    }

    internal static int Streak(IEnumerable<DuoGame> rows)
    {
        int current = 0, best = 0;
        foreach (var g in rows)
        {
            current = g.Won ? current + 1 : 0;
            best = Math.Max(best, current);
        }
        return best;
    }

    internal static string Rate(IEnumerable<DuoGame> matches)
    {
        var rows = matches.Where(g => g.Decided).ToArray();
        int wins = rows.Count(g => g.Won);
        return rows.Length == 0 ? "–" : $"{100d * wins / rows.Length:0.#} % ({wins}/{rows.Length})";
    }

    internal static string Comebacks(DuoGame[] games)
    {
        var behind = games.Where(g => g.Deficit > 0).ToArray();
        var largest = behind.Where(g => g.Won).Max(g => g.Deficit);
        return $"Siege nach Rückstand   {Rate(behind)}\nAb zwei Toren Rückstand   {Rate(behind.Where(g => g.Deficit >= 2))}\nGrößter aufgeholter Rückstand mit Sieg   {largest?.ToString() ?? "–"}\n{games.Count(g => g.Deficit != null)} von {games.Length} Spielen mit vollständiger Torfolge und eindeutigem Ergebnis";
    }
}

internal record DuoPair(DuoGame First, DuoGame Second)
{
    internal static DuoPair[] Find(DuoGame[] rows)
    {
        var partners = rows.Where(g => g.Player == "spieler2" && g.Mode == "Team").ToDictionary(g => g.Id);
        return rows.Where(g => g.Player == "spieler1" && g.Mode == "Team" && partners.ContainsKey(g.Id))
            .Select(g => new DuoPair(g,partners[g.Id])).ToArray();
    }

    internal int? Combined(string key) => First.Stat(key) + Second.Stat(key);

    internal static (double? Share, long First, long Second, int Count) Split(DuoPair[] games, string key)
    {
        var complete = games.Where(g => g.Combined(key) != null).ToArray();
        long first = complete.Sum(g => (long)g.First.Stat(key)!.Value);
        long second = complete.Sum(g => (long)g.Second.Stat(key)!.Value);
        return (first + second == 0 ? null : (double)first / (first + second), first, second, complete.Length);
    }
}

// X runs from our goal (0) to theirs (1). Player 0 is an opponent.
internal record DuoTouch(int Player, double X, double Y, DateTimeOffset At);
internal record DuoLane(DuoTouch From, DuoTouch To)
{
    internal double Length => Math.Sqrt(Math.Pow((To.X-From.X)*102.4,2) + Math.Pow((To.Y-From.Y)*81.92,2));
}

internal sealed class DuoTrace
{
    internal List<DuoTouch> Touches { get; } = [];
    internal List<DuoLane> Lanes { get; } = [];
    internal int Counters { get; private set; }
    internal int PartnerReturns { get; private set; }
    internal bool Complete { get; private set; }
    internal bool BothDirections => Lanes.Any(p=>p.From.Player==1) && Lanes.Any(p=>p.From.Player==2);
    internal bool Forward => Lanes.Any(p=>p.From.X < .5 && p.To.X >= .5);

    internal static DuoTrace Best(DuoPair pair)
    {
        // Keep one coherent event stream. Combining both recordings creates artificial passes.
        return new[] { pair.First, pair.Second }.Select(source => Build(pair,source))
            .OrderByDescending(t => t.Complete)
            .ThenByDescending(t => t.Touches.Select(p => p.Player).Distinct().Count())
            .ThenByDescending(t => t.Touches.Count).First();
    }

    private static DuoTrace Build(DuoPair pair, DuoGame game)
    {
        var result = new DuoTrace();
        if (game.LiveStat("TeamNum") is not int team || team is not (0 or 1) ||
            pair.First.LiveStat("TeamNum") != pair.Second.LiveStat("TeamNum")) return result;
        DuoTouch? previous = null, before = null;
        bool replay = false;
        foreach (var e in game.LiveEvents)
        {
            if (e.Event != "BallHit")
            {
                replay = e.Event is "GoalScored" or "GoalReplayStart" or "MatchDestroyed";
                previous = before = null;
                continue;
            }
            if (replay) continue;
            var touch = ReadTouch(e,team,pair);
            if (touch == null) { previous = before = null; continue; }
            if (touch.Player != 0) result.Touches.Add(touch);
            if (previous != null && touch.At <= previous.At) { previous = before = null; continue; }
            if (previous is { Player: not 0 } && touch.Player != 0 && previous.Player != touch.Player &&
                (touch.At-previous.At).TotalSeconds <= 3)
                result.Lanes.Add(new DuoLane(previous,touch));
            if (before is { Player: not 0, X: >= .5 } && previous is { Player: 0 } &&
                (touch.At-before.At).TotalSeconds <= 5 && touch.X < .5)
            {
                result.Counters++;
                if (touch.Player != 0 && touch.Player != before.Player) result.PartnerReturns++;
            }
            before = previous;
            previous = touch;
        }
        result.Complete = !game.Partial && result.Touches.Select(p => p.Player).Distinct().Count() == 2;
        // Do not infer direct contact sequences across reported recording gaps.
        if (game.Partial) { result.Lanes.Clear(); result.Counters = result.PartnerReturns = 0; }
        return result;
    }

    static DuoTouch? ReadTouch(CaptureRecord e, int team, DuoPair pair)
    {
        var player = e.Data["Players"] is JsonArray players
            ? players.Count == 1 ? players[0] as JsonObject : null : e.Data["Player"] as JsonObject;
        if (player == null || !DateTimeOffset.TryParse(e.At,out var at) ||
            e.Data["Ball"]?["Location"] is not JsonObject point ||
            point["X"] is not JsonValue px || !px.TryGetValue<double>(out var x) ||
            point["Y"] is not JsonValue py || !py.TryGetValue<double>(out var y) ||
            !double.IsFinite(x) || !double.IsFinite(y) || Math.Abs(x)>4096 || Math.Abs(y)>5120) return null;
        int? side = GameCapture.Integer(player,"TeamNum");
        int actor = GameCapture.Str(player,"PlayerSlot") switch { "spieler1"=>1,"spieler2"=>2,_=>0 };
        if (side == 1-team)
        {
            if (actor!=0) return null;
        }
        else if (actor == 0)
        {
            if (side != team || GameCapture.Integer(player,"Shortcut") is not int number || number <= 0) return null;
            bool a = pair.First.LiveStat("Shortcut")==number, b = pair.Second.LiveStat("Shortcut")==number;
            if (a == b) return null;
            actor = a ? 1 : 2;
        }
        double direction = team == 0 ? 1 : -1;
        return new(actor,.5+direction*y/10240,.5-direction*x/8192,at);
    }
}
