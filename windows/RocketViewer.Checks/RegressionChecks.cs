using System.Text.Json.Nodes;
using RocketViewer;

internal static class RegressionChecks
{
    internal static void Run()
    {
        int count = 0;
        void Expect<T>(string scenario, T expected, T actual)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new Exception($"{scenario} · erwartet {expected}, erhalten {actual}");
            count++;
        }

        // Feste Referenzwerte unabhängig von der Berechnung in LiveEstimate.
        (int time, int[] chances)[] reference = [
            (300, [21,34,50,66,79]), (150, [14,29,50,71,86]),
            (60, [6,20,50,80,94]), (10, [1,5,50,95,99]), (0, [1,1,50,99,99])
        ];
        foreach (var (time, chances) in reference)
            for (int lead = -2; lead <= 2; lead++)
                Expect<int?>($"Prognose bei {time}s und Differenz {lead}", chances[lead+2],
                    LiveEstimate.Chance(lead,time,false,0,0));
        Expect<int?>("Verlängerung mit vier Siegen aus sechs Duellen",56,LiveEstimate.Chance(0,0,true,4,6));
        Expect<int?>("Unbekannter Spielstand",null,LiveEstimate.Chance(null,100,false,3,5));

        static CaptureRecord Event(string kind, string match = "A", string mode = "ranked", string json = "{}") =>
            new("2024-01-01T10:00:00.000Z","session",kind,JsonNode.Parse(json)!.AsObject(),match,mode);
        foreach (string kind in new[]{"SessionEnded","CaptureGapStarted","GoalScored","MatchEnded",
            "MatchDestroyed","MatchPaused","GoalReplayStart"})
        {
            var countdown = new KickoffCountdown();
            countdown.Observe(Event("CountdownBegin"), 100);
            countdown.Observe(Event(kind), 200);
            Expect<int?>("Countdown endet bei " + kind,null,countdown.Step(201));
        }
        foreach (string mode in new[]{"training","freeplay","casual","ranked","turnier"})
        {
            var countdown = new KickoffCountdown();
            countdown.Observe(Event("CountdownBegin","A",mode),0);
            Expect<int?>("Anstoß in "+mode,mode is "training" or "freeplay" ? null : 3,countdown.Step(999));
        }
        var timer = new KickoffCountdown();
        timer.Observe(Event("CountdownBegin"),0);
        timer.Observe(Event("BallHit"),500);
        Expect<int?>("Früher Ballkontakt",0,timer.Step(500));
        Expect<int?>("Ende des Startsignals",null,timer.Step(1300));
        timer.Observe(Event("CountdownBegin","B"),1400);
        Expect<int?>("Neue Lobby startet Countdown erneut",3,timer.Step(1400));

        var live = new LiveMatchState();
        live.Update(Event("UpdateState",json:"""{"Game":{"Teams":[{"TeamNum":1,"Score":3},{"TeamNum":0,"Score":2}]}}"""));
        live.Update(Event("UpdateState",json:"""{"Game":{"Teams":[{"TeamNum":0,"Score":4}]}}"""));
        Expect<int?>("Teilupdate übernimmt neue Tore",4,LiveMatchState.TeamScore(live.Snapshot!.Data,0));
        Expect<int?>("Teilupdate behält Gegentore",3,LiveMatchState.TeamScore(live.Snapshot.Data,1));
        live.End("B",true);
        Expect("Fremdes Spielende ignorieren",true,live.Active);
        live.Update(Event("UpdateState",json:"""{"Game":{"bHasWinner":true}}"""));
        live.Update(Event("UpdateState"));
        Expect("Verspätetes Paket öffnet abgeschlossenes Match nicht",false,live.Active);
        live.Update(Event("UpdateState","B"));
        Expect("Neue Lobby ist aktiv",true,live.Active);
        Expect<int?>("Keine Tore aus alter Lobby",null,LiveMatchState.TeamScore(live.Snapshot!.Data,0));
        live.Reset();
        Expect("Reset löscht Matchstatus",true,live.Snapshot == null && !live.Active && !live.Completed);

        var at = DateTimeOffset.UnixEpoch;
        var notice = new GoalNoticeTiming();
        notice.Start("A",at,70,true);
        Expect("Kurze Unterbrechung der Wiederholung",false,notice.ShouldHide("A","UpdateState",at,false,70));
        Expect("Tor bleibt 999 ms sichtbar",false,notice.ShouldHide("A","UpdateState",at.AddMilliseconds(999),false,70));
        Expect("Tor verschwindet nach einer Sekunde",true,notice.ShouldHide("A","UpdateState",at.AddSeconds(1),false,70));
        notice.Start("B",at,50,false);
        notice.ShouldHide("B","GoalReplayStart",at,true,50);
        Expect("Explizites Replay ignoriert Uhr",false,notice.ShouldHide("B","UpdateState",at.AddSeconds(5),false,49));
        Expect("Altes Replay-Ende ignorieren",false,notice.ShouldHide("A","GoalReplayEnd",at,false,49));
        Expect("Zugehöriges Replay-Ende",true,notice.ShouldHide("B","GoalReplayEnd",at,false,49));

        var shot = new ShotOrigin("A",at,.5,.5,0,null);
        Expect("Mittellinie in Metern",51.2,shot.DistanceMetres);
        Expect("Frontaler Schuss",0d,shot.AngleDegrees);
        var diagonal = shot with { X=.8, Y=.75 };
        Expect("Schusswinkel in Grad",45d,Math.Round(diagonal.AngleDegrees,6));
        Expect("Schussentfernung in Metern",28.963094,Math.Round(diagonal.DistanceMetres,6));
        var rotated = diagonal with { Team=1,X=.2,Y=.25 };
        Expect("Beide Spielrichtungen vereinheitlicht",diagonal.TowardsRight,rotated.TowardsRight);
        var duplicate = shot with { At=at.AddMilliseconds(3999), Slot="spieler1" };
        Expect("Doppelter Schuss übernimmt Spieler","spieler1",ShotOrigin.Unique([shot,duplicate]).Single().Slot);
        Expect("Neuer Treffer nach vier Sekunden",2,ShotOrigin.Unique([shot,shot with { At=at.AddSeconds(4) }]).Length);
        Expect("Zeitgleiche Treffer verschiedener Matches",2,ShotOrigin.Unique([shot,shot with { Match="B" }]).Length);
        Expect("Torfront Mitte",(130d,110d),GoalFrontProjection.Position(0,5120,0)!.Value);
        Expect("Torfront links",(30d,38d),GoalFrontProjection.Position(892.755,5120,642.775)!.Value);
        Expect("Gegentor gespiegelt",(230d,38d),GoalFrontProjection.Position(892.755,-5120,642.775)!.Value);
        foreach (var (x,y,z) in new[]{(0d,4799d,0d),(1021,5120,0),(0,5120,-1),(0,5120,761),(double.NaN,5120,0)})
            Expect($"Ungültiger Treffer {x}/{y}/{z}",true,GoalFrontProjection.Position(x,y,z)==null);

        var settings = new Settings {Token=new string('a',32)};
        foreach (string url in new[]{"http://example.org","https://example.org/api","https://example.org/?query",
            "https://example.org/#test","https://test@example.org"})
        {
            settings.Server=url;
            Expect("Serveradresse ablehnen "+url,true,settings.Validate(false)!=null);
        }
        settings.Server="https://example.org:8443";
        foreach (int length in new[]{31,32,128,129})
        {
            settings.Token=new string('a',length);
            Expect("Tokenlänge "+length,length is 32 or 128,settings.Validate(false)==null);
        }
        Expect("Anzeigenamen bereinigen","Test",Settings.DisplayName(" Te\u200Bst\n "));
        Expect("Getrennte Standardnamen","Spieler 2",settings.NameFor("spieler2"));
        Console.WriteLine($"{count} zusätzliche Windows-Regressionstests bestanden.");
    }
}
