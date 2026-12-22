using System.Globalization;
using System.Text.Json.Nodes;

namespace RocketViewer;

internal static class LiveHistory
{
    internal static bool Eligible(JsonObject row) =>
        GameCapture.Str(row,"origin") is "live" or "live+replay" &&
        GameCapture.Str(row,"category") is "ranked" or "casual" or "turnier" &&
        GameCapture.Flag(row,"done") && !GameCapture.Flag(row,"aborted") &&
        !GameCapture.Flag(row,"conflict") && !GameCapture.Flag(row,"liveConflict") &&
        (GameCapture.Str(row,"origin")=="live" || GameCapture.Flag(row,"liveDone")) &&
        row["events"] is JsonArray {Count:>0} && GameCapture.Str(row,"id")!=null &&
        GameCapture.Integer(Personal(row),"TeamNum") is 0 or 1;

    internal static JsonObject? Personal(JsonObject row) =>
        row[GameCapture.Str(row,"origin")=="live+replay" ? "liveStats" : "stats"] as JsonObject;
}

internal record Chance(string Match,string? Slot,int Team,int DistanceBand,bool Wide,bool Goal,bool Saved);
internal record Estimate(int Eligible,int Rated,int Actual,double Expected);

// Empirical shot quality, learned only from other matches in the selection.
internal sealed class ChanceModel
{
    private readonly Dictionary<(int Distance, bool Wide), (int Total,int Goals,int Saved)> bins=new();
    private readonly Dictionary<(string Match,int Distance,bool Wide), (int Total,int Goals,int Saved)> byMatch=new();
    private readonly List<Chance> examples=[];
    private readonly Dictionary<string,Dictionary<string,int>> sides=new();
    internal int Count => examples.Count;
    internal string ZoneRates(string slot)
    {
        var own=examples.Where(c=>c.Slot==slot && sides[c.Match].GetValueOrDefault(slot,-1)==c.Team).ToArray();
        return string.Join("   ·   ",Enumerable.Range(0,3).Select(i=>{
            var group=own.Where(c=>c.DistanceBand==i).ToArray();
            int goals=group.Count(c=>c.Goal);
            return group.Length==0?"–":$"{100d*goals/group.Length:0.#} % ({goals}/{group.Length})";
        }));
    }
    internal ChanceModel(IEnumerable<JsonObject> rows)
    {
        foreach(var match in rows.Where(LiveHistory.Eligible).GroupBy(m=>GameCapture.Str(m,"id")!))
        {
            var slots = new Dictionary<string,int>();
            foreach(var m in match)
                if(GameCapture.Str(m,"player") is string player &&
                    GameCapture.Integer(LiveHistory.Personal(m),"TeamNum") is int team) slots[player]=team;
            sides[match.Key]=slots;
            // Each observer emits events for both teams. Never train twice on one match.
            var source=match.Where(m=>GameCapture.Integer(m,"gaps") is null or 0)
                .OrderByDescending(m=>m["events"]!.AsArray().Count).FirstOrDefault();
            if(source==null) continue;
            examples.AddRange(Extract(match.Key,source["events"]!.AsArray(),match));
        }
        foreach(var group in examples.GroupBy(c=>(c.DistanceBand,c.Wide))) bins[group.Key]=Counts(group);
        foreach(var group in examples.GroupBy(c=>(c.Match,c.DistanceBand,c.Wide))) byMatch[group.Key]=Counts(group);
    }

    private static (int,int,int) Counts(IEnumerable<Chance> shots) =>
        (shots.Count(),shots.Count(s=>s.Goal),shots.Count(s=>s.Saved));

    internal Estimate For(string slot,bool saves)
    {
        int eligible=0,rated=0,actual=0;
        double expected=0;
        foreach(var c in examples)
        {
            if(!sides[c.Match].TryGetValue(slot,out int side)) continue;
            if(saves ? c.Team==side || !(c.Saved || c.Goal) : c.Slot!=slot || c.Team!=side)continue;
            eligible++;
            var all=bins[(c.DistanceBand,c.Wide)];
            var own=byMatch[(c.Match,c.DistanceBand,c.Wide)];
            int goals=all.Goals-own.Goals;
            int blocked=all.Saved-own.Saved;
            int n=saves?blocked+goals:all.Total-own.Total;
            if(n<20)continue;
            expected+=(double)(saves?blocked:goals)/n;
            rated++;
            if(saves?c.Saved:c.Goal)actual++;
        }
        return new(eligible,rated,actual,expected);
    }

    private static bool Same(JsonObject? a,JsonObject? b) =>
        GameCapture.Integer(a,"Participant") is int participant && participant==GameCapture.Integer(b,"Participant") ||
        GameCapture.Str(a,"PlayerSlot") is string slot && slot==GameCapture.Str(b,"PlayerSlot");

    private static IEnumerable<Chance> Extract(string id, JsonArray events, IEnumerable<JsonObject> observers)
    {
        var rows=events.OfType<JsonObject>().OrderBy(e=>GameCapture.Str(e,"at"),StringComparer.Ordinal);
        JsonObject? hit=null;
        DateTimeOffset lastTouch=default, shotAt=default;
        Chance? attempt=null;
        JsonObject? shooter=null;
        bool replay=false;
        foreach(var e in rows)
        {
            string? type=GameCapture.Str(e,"event");
            if(type is "GoalReplayStart" or "GoalReplayEnd" or "RoundStarted" or "CountdownBegin" or "MatchPaused")
            {
                hit=null;
                attempt=null;
                replay=type=="GoalReplayStart";
                continue;
            }
            if(replay || GameCapture.Flag(e,"replay") || e["data"] is not JsonObject data ||
                !DateTimeOffset.TryParse(GameCapture.Str(e,"at"),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var at))continue;
            if(attempt!=null && (at-shotAt).TotalSeconds>6)
            {
                yield return attempt;
                attempt=null;
            }
            if(type=="BallHit")
            {
                hit=data;
                lastTouch=at;
                continue;
            }
            if(type!="StatfeedEvent")continue;
            string? stat=GameCapture.Str(data,"EventName");
            var target=data["MainTarget"] as JsonObject;
            if(stat=="Shot")
            {
                if(attempt!=null)yield return attempt;
                attempt=null;
                if(hit?["Players"] is not JsonArray {Count:1} players ||
                   !Same(players[0] as JsonObject,target) || (at-lastTouch).TotalSeconds>3 ||
                   GameCapture.Integer(target,"TeamNum") is not (0 or 1) ||
                   hit["Ball"]?["Location"] is not JsonObject pos ||
                   GameCapture.Number(pos,"X") is not double x || GameCapture.Number(pos,"Y") is not double y ||
                   Math.Abs(x)>4100 || Math.Abs(y)>5200)continue;
                int team=GameCapture.Integer(target,"TeamNum")!.Value;
                string? slot=GameCapture.Str(target,"PlayerSlot") ?? GameCapture.Str(players[0] as JsonObject,"PlayerSlot");
                if(slot==null && GameCapture.Integer(target,"Shortcut") is int shortcut && shortcut>0)
                {
                    var mapped=observers.Where(m=>GameCapture.Integer(LiveHistory.Personal(m),"Shortcut")==shortcut &&
                        GameCapture.Integer(LiveHistory.Personal(m),"TeamNum")==team).Select(m=>GameCapture.Str(m,"player")).Distinct().ToArray();
                    if(mapped.Length==1)slot=mapped[0];
                }
                double forward=Math.Abs((team==0?5120:-5120)-y);
                double distance=Math.Sqrt(x*x+forward*forward)/100;
                attempt=new(id,slot,team,distance<20?0:distance<40?1:2,Math.Abs(x)>forward*Math.Tan(Math.PI/6),false,false);
                shooter=target;
                shotAt=at;
                hit=null;
            }
            else if(attempt!=null && stat is "Save" or "EpicSave" or "Goal")
            {
                if(stat=="Goal" && Same(shooter,target))yield return attempt with {Goal=true};
                else if(stat!="Goal" && GameCapture.Integer(target,"TeamNum")==1-attempt.Team)
                    yield return attempt with {Saved=true};
                attempt=null;
            }
        }
        // Unresolved attempts at a truncated end have no observed outcome.
    }
}
