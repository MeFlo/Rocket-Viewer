using System.Globalization;
using System.Text.Json.Nodes;

namespace RocketViewer;

internal sealed class ApiStatistics
{
    internal int Matches, HitEvents, ZoneEvents, TeamFirst, OpponentFirst, SharedFirst, PersonalFirst;
    internal int Contested, PersonalContested, Attack, Middle, Defence, MissingLocation;
    internal int PressureFor, PressureAgainst, EarlyFor, EarlyAgainst, LateFor, LateAgainst;
    internal int EarlyTouches, LateTouches, TimedHits, TimedGoals, UnknownTime;
    internal int KickFollow, KickOwn, DuelFollow, DuelOwn;
    private sealed record Contact(DateTimeOffset At, double X, double Y, double Z, int Team, bool Personal);

    internal static ApiStatistics Read(IEnumerable<JsonNode?> matches, string slot)
    {
        var summary = new ApiStatistics();
        foreach (var m in matches.OfType<JsonObject>()
            .Where(m => GameCapture.Str(m,"player")==slot && GameCapture.Flag(m,"done")
                && !GameCapture.Flag(m,"conflict") && GameCapture.Str(m,"category") is not ("training" or "freeplay")
                && GameCapture.Str(m,"id") is not null && m["events"] is JsonArray {Count: >0})
            .DistinctBy(m => GameCapture.Str(m,"id")))
        {
            if (GameCapture.Integer(LiveHistory.Personal(m),"TeamNum") is int team && team is 0 or 1)
                summary.Add(m["events"]!.AsArray(), slot, team);
        }
        return summary;
    }

    private static double? Value(JsonObject? o,string key)
    {
        if(o?[key] is not JsonValue v)return null;
        if(v.TryGetValue<double>(out var n) && double.IsFinite(n))return n;
        return v.TryGetValue<int>(out var i) ? i : null;
    }

    private void Add(JsonArray events, string slot, int team)
    {
        DateTimeOffset? kickoff=null, afterKick=null, afterDuel=null;
        Contact? previous=null;
        var zoneHits = new Queue<DateTimeOffset>();
        int lastZone=0;
        bool counted=false, active=false, replay=false;
        void Reset()
        {
            previous=null;
            kickoff=null;
            afterKick=afterDuel=null;
            zoneHits.Clear();
            counted=false;
        }
        foreach(var e in events.OfType<JsonObject>().OrderBy(e=>GameCapture.Str(e,"at"),StringComparer.Ordinal))
        {
            string? kind=GameCapture.Str(e,"event");
            if(kind is not ("BallHit" or "GoalScored" or "RoundStarted" or "CountdownBegin" or "GoalReplayStart" or "GoalReplayEnd" or "MatchPaused" or "MatchDestroyed")) continue;
            if(e["at"] is not JsonValue timestamp || !timestamp.TryGetValue<DateTimeOffset>(out var at) &&
                !DateTimeOffset.TryParse(GameCapture.Str(e,"at"),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out at)) continue;
            if(kind is "RoundStarted" or "CountdownBegin" or "GoalReplayStart" or "GoalReplayEnd" or "MatchPaused" or "MatchDestroyed")
            {
                Reset();
                replay=kind=="GoalReplayStart";
                if(kind=="RoundStarted") kickoff=at;
                continue;
            }
            if(replay || GameCapture.Flag(e,"replay") || kind is not ("BallHit" or "GoalScored") || e["data"] is not JsonObject data)continue;
            double? clock=Value(e,"clock");
            bool overtime=GameCapture.Flag(e,"overtime");
            bool timed=!overtime && clock is >=0 and <=300;
            bool early=timed && clock>240;
            bool late=timed && clock<=60;
            if(kind=="GoalScored")
            {
                if(!LiveEventFeed.IsGoal(data))continue;
                Reset();
                int? scorer=GameCapture.Integer(data["Scorer"] as JsonObject,"TeamNum");
                if(scorer is not (0 or 1))continue;
                active=true;
                if(!timed){if(!overtime)UnknownTime++;continue;}
                TimedGoals++;
                if(early){if(scorer==team)EarlyFor++;else EarlyAgainst++;}
                if(late){if(scorer==team)LateFor++;else LateAgainst++;}
                continue;
            }
            var start=kickoff;
            kickoff=null;
            if(data["Players"] is not JsonArray players){Reset();continue;}
            bool own=false,other=false,personal=false;
            foreach(var p in players.OfType<JsonObject>())
            {
                var playerTeam=GameCapture.Integer(p,"TeamNum");
                if(playerTeam==1-team)other=true;
                if(playerTeam!=team)continue;
                own=true;
                personal |= GameCapture.Str(p,"PlayerSlot")==slot;
            }
            if(!own && !other){Reset();continue;}
            active=true;
            HitEvents++;
            if(personal && timed)
            {
                TimedHits++;
                if(early) EarlyTouches++;
                if(late) LateTouches++;
            }
            if(personal && !timed && !overtime)UnknownTime++;
            var location=(data["Ball"] as JsonObject)?["Location"] as JsonObject;
            var x=Value(location,"X");
            var y=Value(location,"Y");
            var z=Value(location,"Z");
            if(start.HasValue && (at-start.Value).TotalSeconds is >=0 and <=8 &&
                x is >=-300 and <=300 && y is >=-300 and <=300 && x*x+y*y<=90000)
            {
                if(own && other) SharedFirst++;
                else if(own) TeamFirst++;
                else OpponentFirst++;
                if(personal)PersonalFirst++;
                afterKick=at;
            }

            // One packet with both teams, or two nearby touches that belong to opposite teams.
            var current= x.HasValue && y.HasValue && z.HasValue
                ? new Contact(at,x.Value,y.Value,z.Value,own?team:1-team,personal) : null;
            bool pair=previous!=null && current!=null && current.Team!=previous.Team &&
                (at-previous.At).TotalMilliseconds is >=0 and <=200 &&
                Math.Pow(previous.X-current.X,2)+Math.Pow(previous.Y-current.Y,2)+Math.Pow(previous.Z-current.Z,2)<=90000;
            if(own && other || pair)
            {
                Contested++;
                if(personal || (pair && previous!.Personal))
                {
                    PersonalContested++;
                    afterDuel=at;
                }
                else afterDuel=null;
                previous=null;
            }
            else
            {
                previous=current;
                // A near-simultaneous touch may still be part of the challenge itself.
                if(afterKick!=null && (at-afterKick.Value).TotalSeconds is >.2 and <=3)
                {
                    KickFollow++;
                    if(own) KickOwn++;
                    afterKick=null;
                }
                if(afterDuel!=null && (at-afterDuel.Value).TotalSeconds is >.2 and <=3)
                {
                    DuelFollow++;
                    if(own) DuelOwn++;
                    afterDuel=null;
                }
            }

            if(y is not double longitudinal || Math.Abs(longitudinal)>6000)
            {
                if(personal)MissingLocation++;
                Reset();
                continue;
            }
            ZoneEvents++;
            var relative=team==0?longitudinal:-longitudinal;
            int zone=Math.Abs(relative)<=5120d/3 ? 0 : Math.Sign(relative);
            if(personal)
            {
                if(zone==1)Attack++;
                else if(zone==-1)Defence++;
                else Middle++;
            }

            // A pressure phase requires three attacking contacts in eight seconds.
            if(zone!=lastZone || zone==0)
            {
                zoneHits.Clear();
                counted=false;
                lastZone=zone;
            }
            if(zone==0 || (zone==1?!own:!other) || (own && other))continue;
            while(zoneHits.Count>0 && (at-zoneHits.Peek()).TotalSeconds>8)zoneHits.Dequeue();
            if(zoneHits.Count==0)counted=false;
            zoneHits.Enqueue(at);
            if(!counted && zoneHits.Count>=3)
            {
                if(zone==1)PressureFor++;
                else PressureAgainst++;
                counted=true;
            }
        }
        if(active)Matches++;
    }
}
