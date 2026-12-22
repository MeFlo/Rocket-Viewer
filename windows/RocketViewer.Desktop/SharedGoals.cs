using System.Text.Json.Nodes;

namespace RocketViewer;

internal static class SharedGoals
{
    internal static bool Same(CaptureRecord? first, CaptureRecord next)
    {
        if (first == null || !LiveMatchState.SameMatch(first.MatchGuid,next.MatchGuid) ||
            !DateTimeOffset.TryParse(first.At,out var a) || !DateTimeOffset.TryParse(next.At,out var b) ||
            Math.Abs((a-b).TotalSeconds)>4) return false;
        int? left=GameCapture.Integer(first.Data["Scorer"] as JsonObject,"TeamNum");
        int? right=GameCapture.Integer(next.Data["Scorer"] as JsonObject,"TeamNum");
        return left==null || right==null || left==right;
    }

    // Participant numbers belong to a single recorder. Resolve touches before using the other view.
    internal static IEnumerable<(CaptureRecord Goal,JsonObject? Contact)> Read(
        JsonObject? peer, CaptureRecord? local, string? active, DateTimeOffset now)
    {
        if (local==null || !LiveMatchState.SameMatch(active,local.MatchGuid) ||
            !LiveMatchState.SameMatch(active,GameCapture.Str(peer,"matchGuid")) ||
            peer?["events"] is not JsonArray events) yield break;
        CaptureRecord? hit=null;
        foreach (var row in events.OfType<JsonObject>().Reverse())
        {
            if (!LiveMatchState.SameMatch(active,GameCapture.Str(row,"matchGuid")) ||
                !DateTimeOffset.TryParse(GameCapture.Str(row,"at"),out var at) ||
                row["data"] is not JsonObject data) continue;
            var kind=GameCapture.Str(row,"event");
            if (kind=="BallHit") {hit=new(at.ToString("O"),local.SessionId,kind,data,active); continue;}
            if (kind=="RoundStarted") {hit=null;continue;}
            if (kind!="GoalScored" || Math.Abs((now-at).TotalSeconds)>6) continue;
            var goal=new CaptureRecord(at.ToString("O"),local.SessionId,kind,data,active,local.MatchType);
            var contact=GoalHeatmapData.ShotContact(goal,hit);
            if (data["Scorer"] is JsonObject scorer && scorer["PlayerSlot"]==null &&
                GameCapture.Integer(scorer,"Shortcut") is >0 and int shortcut &&
                GameCapture.Integer(scorer,"TeamNum") is int team &&
                local.Data["Players"] is JsonArray players)
            {
                var candidates=players.OfType<JsonObject>().Where(p=>GameCapture.Integer(p,"TeamNum")==team &&
                    GameCapture.Integer(p,"Shortcut")==shortcut).ToArray();
                if (candidates.Length==1 && GameCapture.Str(candidates[0],"PlayerSlot") is string slot)
                {
                    goal=goal with {Data=(JsonObject)data.DeepClone()};
                    goal.Data["Scorer"]!["PlayerSlot"]=slot;
                }
            }
            yield return (goal,contact);
        }
    }

    // Never mix participant IDs or mutate the source packets.
    internal static JsonObject? Supplement(JsonObject? primary, JsonObject? peer, string slot)
    {
        if (primary==null || peer==null) return primary;
        var copy=(JsonObject)primary.DeepClone();
        var game=copy["Game"] as JsonObject;
        var otherGame=peer["Game"] as JsonObject;
        if(game==null)copy["Game"]=game=new JsonObject();
        foreach(string key in new[]{"TimeSeconds","bOvertime","Ball","Arena","PlaylistId"})
            if(game[key]==null && otherGame?[key]!=null)game[key]=otherGame[key]!.DeepClone();
        int? a=LiveMatchState.TeamScore(primary,0),b=LiveMatchState.TeamScore(primary,1);
        int? x=LiveMatchState.TeamScore(peer,0),y=LiveMatchState.TeamScore(peer,1);
        if(x!=null && y!=null && (a==null || x>=a) && (b==null || y>=b) && (a!=x || b!=y))
            game["Teams"]=otherGame!["Teams"]!.DeepClone();
        var mine=(copy["Players"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(p=>GameCapture.Str(p,"PlayerSlot")==slot);
        var theirs=(peer["Players"] as JsonArray)?.OfType<JsonObject>().ToArray()??[];
        var other=theirs.FirstOrDefault(p=>GameCapture.Str(p,"PlayerSlot")==slot);
        if(other==null && GameCapture.Integer(mine,"Shortcut") is >0 and int id && GameCapture.Integer(mine,"TeamNum") is int team){
            var matching=theirs.Where(p=>p["PlayerSlot"]==null && GameCapture.Integer(p,"TeamNum")==team &&
                GameCapture.Integer(p,"Shortcut")==id).ToArray();
            if(matching.Length==1)other=matching[0];
        }
        if(other==null)return copy;
        if(mine==null){
            mine=new JsonObject{["PlayerSlot"]=slot};
            if(copy["Players"]==null)copy["Players"]=new JsonArray();
            copy["Players"]!.AsArray().Add(mine);
        }
        if(mine["TeamNum"]!=null && other["TeamNum"]!=null &&
            GameCapture.Integer(mine,"TeamNum")!=GameCapture.Integer(other,"TeamNum"))return copy;
        foreach(string key in new[]{"TeamNum","Score","Shots","Goals","Saves","Assists","Demos","Touches"})
            if(GameCapture.Integer(other,key) is int value &&
                (mine[key]==null || (key!="TeamNum" && value>GameCapture.Integer(mine,key))))mine[key]=value;
        return copy;
    }

    internal static CaptureRecord? Counter(CaptureRecord state,JsonObject? previous,JsonObject? current,string slot)
    {
        if (GameCapture.Integer(previous,"Goals") is not int before ||
            GameCapture.Integer(current,"Goals") != before+1 ||
            GameCapture.Integer(current,"TeamNum") is not int team || team is not (0 or 1) ||
            GameCapture.Integer(previous,"TeamNum")!=team) return null;
        return new(state.At,state.SessionId,"GoalScored",new JsonObject {
            ["Scorer"]=new JsonObject {["PlayerSlot"]=slot,["TeamNum"]=team}
        },state.MatchGuid,state.MatchType);
    }
}
