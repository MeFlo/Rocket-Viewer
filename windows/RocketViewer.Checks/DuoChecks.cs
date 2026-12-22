using System.Text.Json;
using System.Text.Json.Nodes;
using RocketViewer;

internal static class DuoChecks
{
    internal static void Run()
    {
        var data = JsonNode.Parse("""
            [{"id":"a","done":true,"player":"spieler1","mode":"Team","result":"Sieg","at":"2026-01-01T10:00:00Z",
              "finalScore":[2,1],"stats":{"TeamNum":0,"Goals":2,"Shots":4,"Loadout":["body_octane"]},
              "replay":{"Replay":{"goals":[{"second":2,"team":1},{"second":3,"team":0},{"second":4,"team":0}]}}},
             {"id":"a","done":true,"player":"spieler2","mode":"Team","result":"Sieg","at":"2026-01-01T10:00:00Z",
              "finalScore":[2,1],"stats":{"TeamNum":0,"Goals":0,"Shots":1}},
             {"id":"b","done":true,"player":"spieler1","mode":"Einzel","category":"training","at":"2026-01-02T10:00:00Z"}]
            """)!.AsArray();
        var games = DuoGame.Read(data);
        var pairs = DuoPair.Find(games);
        if (games.Length != 2 || games[0].Deficit != 1 || games[1].Deficit != null ||
            games[0].Car != "octane" || pairs.Length != 1 || DuoPair.Split(pairs,"Shots").Share != .8 ||
            DuoPair.Split(pairs,"Touches").Count != 0 || pairs[0].Combined("Goals") != 2)
            throw new Exception("Duo-Statistik oder Comeback-Erkennung fehlerhaft.");
        var first = data[0]!.AsObject();
        var second = data[1]!.AsObject();
        first["origin"]="live";
        second["origin"]="live";
        var events = new JsonArray();
        first["events"] = events;
        JsonNode Hit(int second, string? slot, int y) => JsonSerializer.SerializeToNode(new {
            at=$"2026-01-01T10:00:{second:00}Z", @event="BallHit",
            data=new { Ball=new {Location=new { X=200,Y=y }},Players=new[]{new { TeamNum=slot==null?1:0, PlayerSlot=slot }} }
        })!;
        events.Add(Hit(1,"spieler1",-1500));
        events.Add(Hit(2,"spieler2",1500));
        events.Add(Hit(3,null,1000));
        events.Add(Hit(4,"spieler1",-1000));
        events.Add(Hit(9,"spieler2",2000));
        events.Add(Hit(10,"spieler1",2500));
        var recordedReplay = Hit(11,"spieler2",1500);
        recordedReplay["replay"] = true;
        events.Add(recordedReplay);
        second["events"]=events.DeepClone();
        DuoTrace Trace() => DuoTrace.Best(DuoPair.Find(DuoGame.Read(data)).Single());
        var trace=Trace();
        if (!trace.Complete || trace.Touches.Count!=5 || trace.Lanes.Count!=2 || !trace.BothDirections ||
            !trace.Forward || trace.Counters!=1 || trace.PartnerReturns!=1)
            throw new Exception("Live-Kontakte, Rückwechsel oder Quellenwahl fehlerhaft.");
        second["events"]=new JsonArray();
        first["gaps"]=1;
        if (Trace().Lanes.Count!=0) throw new Exception("Lückenhafte Aufnahme ergab Passwege.");
        first["gaps"]=0;
        first["origin"]="replay";
        if (Trace().Touches.Count!=0) throw new Exception("Replay wurde als Live-Aufnahme gewertet.");
        first["origin"]="live+replay";
        if (Trace().Touches.Count!=0) throw new Exception("Replay-Spielerwerte für Kontaktanalyse benutzt.");
        first["liveStats"]=first["stats"]!.DeepClone();
        if (!Trace().Complete) throw new Exception("Live-Werte aus gemischter Quelle fehlen.");
    }
}
