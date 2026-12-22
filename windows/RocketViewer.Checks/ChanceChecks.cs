using System.Text.Json;
using System.Text.Json.Nodes;
using RocketViewer;

internal static class ChanceChecks
{
    internal static void Run()
    {
        JsonObject Match(int id,bool goal,string slot="spieler1")
        {
            var shooter=new {TeamNum=0,Participant=1,PlayerSlot="spieler1"};
            var keeper=new {TeamNum=1,Participant=2,PlayerSlot="spieler2"};
            var time=DateTimeOffset.UnixEpoch.AddDays(id);
            object Event(int dt,string kind,object data)=>new { at=time.AddSeconds(dt).ToString("O"), data, @event=kind };
            var events=new[]{
                Event(0,"BallHit",new {Players=new[]{shooter}, Ball=new {Location=new { X=200,Y=4300 }}}),
                Event(1,"StatfeedEvent",new {EventName="Shot", MainTarget=shooter}),
                Event(2,"StatfeedEvent",new {EventName=goal?"Goal":"EpicSave",MainTarget=goal?shooter:keeper})};
            return JsonNode.Parse(JsonSerializer.Serialize(new {id=id.ToString(), category="ranked",origin="live",done=true,
                player=slot, stats=new {TeamNum=slot=="spieler1"?0:1}, events}))!.AsObject();
        }
        var rows=Enumerable.Range(0,21).SelectMany(i=>new[]{Match(i,i<7),Match(i,i<7,"spieler2")}).ToArray();
        var model=new ChanceModel(rows);
        var expected=model.For("spieler1",false);
        var saves=model.For("spieler2",true);
        if(model.Count!=21 || expected.Rated!=21 || expected.Actual!=7 || Math.Abs(expected.Expected-7)>1e-6 ||
           saves.Actual!=14 || Math.Abs(saves.Expected-14)>1e-6 || new ChanceModel(rows.Take(40)).For("spieler1",false).Rated!=0)
            throw new Exception("Abschlussmodell zählt doppelt, lernt aus demselben Spiel oder bewertet zu kleine Gruppen.");
        var noLive=Match(23,true);
        noLive["origin"]="replay";
        var mixed=Match(24,true);
        mixed["origin"]="live+replay";
        var replay=Match(25,true);
        replay["events"]![0]!["replay"]=true;
        var mismatch=Match(26,true);
        mismatch["events"]![0]!["data"]!["Players"]![0]!["Participant"]=99;
        mismatch["events"]![0]!["data"]!["Players"]![0]!["PlayerSlot"]="spieler2";
        if(new ChanceModel([noLive,mixed,replay,mismatch]).Count!=0)
            throw new Exception("Unbestätigte Schüsse wurden berücksichtigt.");
        mixed["liveDone"]=true;
        mixed["liveStats"]=new JsonObject{["TeamNum"]=0};
        if(new ChanceModel([mixed]).Count!=1)throw new Exception("Live-Anteil einer kombinierten Aufnahme fehlt.");
    }
}
