using System.Text.Json.Nodes;
using RocketViewer;

internal static class CoachingChecks
{
    internal static void Run()
    {
        var history=JsonNode.Parse("""
          [
            {"id":"a","done":true,"at":"2026-03-01T10:00:00Z","player":"spieler1","stats":{"TeamNum":0,"Goals":1,"Shots":2},"result":"Sieg","finalScore":[3,1]},
            {"id":"a","done":true,"at":"2026-03-01T10:00:00Z","player":"spieler1"},
            {"id":"a","done":true,"at":"2026-03-01T10:00:00Z","player":"spieler2"},
            {"id":"b","done":true,"at":"2026-03-02T10:00:00Z","player":"spieler1","stats":{"TeamNum":1,"Goals":0,"Shots":4},"result":"Niederlage","finalScore":[4,0]},
            {"id":"c","done":true,"at":"2026-03-03T10:00:00Z","player":"spieler1","aborted":true},
            {"id":"d","done":true,"at":"2026-03-04T10:00:00Z","player":"spieler1","category":"training"}
          ]
          """)!.AsArray();
        var games=CoachingMatch.Read(history);
        if(games.Length!=3 || games[0].Against!=4 || games[0].TeamGoals!=0)
            throw new Exception("Coaching ordnet Abschlüsse, Spieler oder Tore falsch zu.");
        var report=new Coaching(games.Where(g=>g.Slot=="spieler1"),1);
        if(report.Metrics[1].Current!=0 || report.Metrics[1].Previous!=50 ||
            report.Focus.First().Example?.Id!="b" || report.Metrics[7].Current!=null)
            throw new Exception("Fehler beim Coaching-Vergleich.");
        var full=new Coaching(games.Where(g=>g.Slot=="spieler1"),10);
        if(Math.Abs(full.Metrics[1].Current!.Value-100d/6)>0.001 || new Coaching([],5).Focus.Count!=0)
            throw new Exception("Trefferquote oder leere Stichprobe fehlerhaft.");
        var day=DateTime.Today;
        var sample=Enumerable.Range(0,20).Select(i=>games[0] with { LiveOnly=true,Id=i.ToString(),
            At=new DateTimeOffset(day.AddMinutes(i*6)),Result=i<13?"Sieg":"Niederlage" }).ToArray();
        var live=new LiveCoaching(sample.Append(games[0]),5,day);
        if(live.AfterLosses.Length!=5 || !live.Decline || live.Today.Length!=20 || live.Reviews.Count!=5)
            throw new Exception("Live-Tagesform, Serien oder Fehlerhinweise fehlerhaft.");
        var mixed=CoachingMatch.Read(JsonNode.Parse("""
          [{"id":"m","origin":"live+replay","done":true,"at":"2026-03-01T10:00:00Z","player":"spieler1",
            "stats":{"Goals":2},"liveDone":true,"liveResult":"Sieg","liveStats":{"Goals":0,"Shots":3}}]
          """)!.AsArray());
        if(mixed.Single().Goals!=2 || new LiveCoaching(mixed,5,day).Reviews.Single().Game.Goals!=0)
            throw new Exception("Vermischte Replay- und Live-Daten.");
    }
}
