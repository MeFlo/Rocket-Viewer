using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using RocketViewer;

RegressionChecks.Run();
SettingsChecks.Run();
{
    Require(!JsonSerializer.Deserialize<Settings>("{}", Settings.Json)!.PixooEnabled, "Pixoo bleibt bei alten Einstellungen aus");
    Require(new Settings { PixooEnabled = true, PixooBrightness = 101 }.Validate(false)!.Contains("Pixoo"), "Pixoo-Helligkeit begrenzen");
    Require(PixooScore.Brightness(50).SequenceEqual(new byte[] {1,4,0,116,50,170,0,2}), "Pixoo-Helligkeitspaket");
    byte[] frame = new PixooScore(3, 2, false).Frame();
    Require(frame.Length == 94 && frame[1] == 90 && frame[3] == 0x44 && frame[9] == 83 &&
        frame[93] == 2 && BitConverter.ToUInt16(frame,91) == frame.Skip(1).Take(90).Sum(x => (int)x), "Pixoo-Paket und Prüfsumme");
    Require(frame[32] == 0x50 && frame[68] == 0xa0 && frame[56] == 255, "Pixoo Blau oben, Orange unten, weiße Trennlinie");
    Require(new PixooScore(10, 2, true).Frame()[56] == 85 && new PixooScore(0, 12, true).Frame()[56] == 170,
        "Pixoo markiert die Siegerfarbe auch bei zweistelligen Ergebnissen");
    var before = new PixooScore(2, 2, false);
    var pixooGoal = new PixooScore(3, 2, false);
    var finish = pixooGoal with { Final = true };
    Require(!pixooGoal.AnimationFrom(null).Any() && !pixooGoal.AnimationFrom(pixooGoal).Any() &&
        !before.AnimationFrom(pixooGoal).Any() && !finish.AnimationFrom(finish).Any() &&
        !(before with { Final = true }).AnimationFrom(before).Any(), "Pixoo ohne Fehlanimation bei Start, Korrektur, Wiederholung oder Remis");
    var sparks = pixooGoal.AnimationFrom(before).ToArray();
    var orange = new PixooScore(2, 3, false).AnimationFrom(before).ToArray();
    var cup = finish.AnimationFrom(pixooGoal).ToArray();
    Require(sparks.Length == 10 && orange.Length == 10 && cup.Length == 10 &&
        sparks[0][87] == 0x43 && orange[0][87] == 0x83 && cup[5][36] == 0x55,
        "Pixoo-Torfunken und Pokal in Teamfarbe");
    Require(sparks.Concat(orange).Concat(cup).All(p => p.Length == 94 && p[93] == 2 &&
        BitConverter.ToUInt16(p, 91) == p.Skip(1).Take(90).Sum(b => (int)b)) &&
        !sparks.First().SequenceEqual(sparks.Last()) && pixooGoal.Frame().SequenceEqual(frame),
        "Pixoo-Animation bewegt sich mit gültigen Paketen und lässt den Spielstand unverändert");
}
TabLayoutChecks.Run();
{
    var overviewSeries = Enumerable.Range(0, 20).Select(i => new FormCell(i < 12 ? "N" : "S", "", false)).ToArray();
    Require(RecentForm.Summary(overviewSeries) == (8, 2, "80 %", 8, (int?)80), "Vergleich der letzten zehn Spiele");
    overviewSeries[^1] = new FormCell("?", "", false);
    var incomplete = RecentForm.Summary(overviewSeries);
    Require(incomplete.Delta == null && incomplete.Run == 0 && incomplete.Losses == 2, "Unbekanntes Ergebnis");
    Require(RecentForm.Summary([]).Rate == "–", "Leere Historie");
}
LivePredictionChecks.Run();
ArenaChecks.Run();
{
    string Item(string region, int hour) =>
        $"<li class=\"rlg-tournament__item\"><h2>2v2</h2><span data-time=\"2026-07-01 {hour}:00:00\"></span><a data-region=\"{region}\"></a></li>";
    var events = Tournament.Parse(Item("EU", 15) + Item("US", 13) + Item("EU", 12));
    var noon = new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);
    Require(Tournament.Next(events, noon.AddMinutes(-1))?.Start == noon, "Turnierzeiten in UTC sortieren");
    Require(Tournament.Next(events, noon)?.Start == noon.AddHours(3), "Nur zukünftige EU-Turniere");
    Require(Tournament.Next(events, noon.AddHours(3)) == null, "Kein abgelaufenes Turnier anzeigen");
    Require(Tournament.WeeklyEstimate(noon.AddHours(1)).Start == noon.AddHours(3), "Werktag ohne 14-Uhr-Termin");
    Require(Tournament.WeeklyEstimate(noon.AddHours(5)).Start == noon.AddHours(6), "Werktag mit 18-Uhr-Termin");
    var saturday = noon.AddDays(3);
    Require(Tournament.WeeklyEstimate(saturday.AddHours(1)).Start == saturday.AddHours(2), "Wochenendtermin um 14 UTC");
    Require(Tournament.WeeklyEstimate(saturday.AddHours(5)).Start == saturday.AddHours(7), "Wochenende ohne 18-Uhr-Termin");
    Require(Tournament.WeeklyEstimate(noon.AddHours(9).ToOffset(TimeSpan.FromHours(5))).Start == noon.AddDays(1).AddHours(1),
        "Nächster Turniertag trotz lokalem Datumswechsel");
    var tournament = events.First();
    Require(tournament.Countdown(noon.AddSeconds(-901)) == ("00:15:01", 0), "Normaler Countdown");
    Require(tournament.Countdown(noon.AddMinutes(-15)) == ("00:15:00", 15), "15-Minuten-Warnung");
    Require(tournament.Countdown(noon.AddMinutes(-5)) == ("00:05:00", 5), "5-Minuten-Warnung");
    Require(tournament.Countdown(noon.AddMilliseconds(-1)).Text == "00:00:01", "Nicht zu früh auf null");
    Require(tournament.Countdown(noon).Text == "" && Tournament.Next([], noon) == null, "Kein Ersatztermin");
    Require(tournament.Countdown(noon.AddMinutes(-5).ToOffset(TimeSpan.FromHours(2))).Text == "00:05:00",
        "Lokale Zeitverschiebung darf Countdown nicht verändern");

}

static void Require(bool expected, string message)
{
    if (!expected) throw new Exception(message);
}

{
    var kickoff = new KickoffCountdown();
    var startSignal = new CaptureRecord("", "s", "CountdownBegin", new JsonObject(), "a", "casual");
    kickoff.Observe(startSignal, 0);
    kickoff.Observe(startSignal, 500);
    Require(new long[] {0, 1000, 2000, 3000, 3800}.Select(kickoff.Step)
        .SequenceEqual(new int?[] {3, 2, 1, 0, null}), "Anstoß-Timing");
    kickoff.Observe(startSignal, 6000);
    Require(kickoff.Step(6000) == null, "Doppelter Countdown");
    kickoff.Observe(startSignal with {MatchGuid="b"}, 7000);
    kickoff.Observe(startSignal with {MatchGuid="b",Event="RoundStarted"}, 9800);
    Require(kickoff.Step(9800)==0 && kickoff.Step(10600)==null,"Früher Anstoß");
    kickoff.Observe(startSignal with {MatchGuid="c",Event="UpdateState",
        Data=JsonNode.Parse("""{"Game":{"Teams":[{"TeamNum":0,"Score":1}]}}""")!.AsObject()}, 11000);
    kickoff.Observe(startSignal with {MatchGuid="c"}, 11100);
    Require(kickoff.Step(11100)==null,"Countdown nach Tor");
    kickoff.Observe(startSignal with {MatchGuid="d",MatchType="freeplay"},12000);
    Require(kickoff.Step(12000)==null,"Countdown im freien Spiel");
    kickoff.Observe(startSignal with {MatchGuid="e"},13000);
    kickoff.Observe(startSignal with {MatchGuid="e",Event="MatchDestroyed"},13100);
    Require(kickoff.Step(13100)==null,"Countdown nach Abbruch");
}

{
    var config = new Settings { PlayerNames = new() { ["spieler1"] = "One" } };
    var replay = new Replay("demo", 1, 1, "id", "guid", "", "2020-04-04 14-43-39", "map", "Online",
        3, 1, 100, 30, [new("One", 0, 500, 3, 0, 1, 4), new("Old", 1, 200, 1, 0, 0, 2)], []);
    var totals = JsonNode.Parse("""[{"player":"spieler1","matches":1,"goals":1,"goals_samples":1,"samples":[{"guid":"other","goals":1}]}]""")!.AsArray();
    var days = new JsonArray();
    Require(ReplayStatistics.Merge([replay, replay], config, new("", "Old"), [], totals, days, "all") == 2,
        "Replay-Zuordnung oder Duplikatfilter");
    Require(days.Count == 2 && totals[0]!["matches"]!.GetValue<int>() == 2 &&
        totals[0]!["goals_median"]!.GetValue<double>() == 2 && totals[1]!["losses"]!.GetValue<int>() == 1,
        "Replay-Aggregate");
    Require(ReplayStatistics.Merge([replay with { MatchGuid = "other" }], config, new(), [], totals, [], "all") == 0 &&
        ReplayStatistics.Merge([replay], config, new(), [], [], [], "7") == 0, "Serverabgleich oder Zeitraum");
    var earlier=Enumerable.Range(1,3).Select(i=>replay with {
        Date=$"2020-04-0{i} 14-43-39", MatchGuid=$"prior{i}",
        Players=[replay.Players[0] with { Name="Alias" },replay.Players[1]]
    }).ToArray();
    var current=replay with { Blue=3,Orange=1,
        Players=[replay.Players[0] with {Team=1, Goals=0},replay.Players[1] with { Team=0 }],
        Goals=[new("One",1,100),new("Old",0,200),new("Old",0,300),new("Old",0,400)] };
    var review=ReplayReview.Create(current,"One",[current,..earlier,earlier[1],
        replay with {Date="2020-04-07 14-43-39",MatchGuid="future"}],config,new("Alias"))!;
    var usual=new ReplayMotion(10,2,20,60);
    var text=review.Describe(new ReplayMotion(35,2,50,53),[usual,usual,usual]);
    Require(review.Previous.Length==3 && text.Frame==200 && text.Player.Contains("35 %") &&
        text.Team.Contains("50 %") && text.Team.Contains("Führung"),"Rückblick für frühere Namen oder Teamwechsel falsch");
    var solo=ReplayReview.Create(current,"One",[current,earlier[0]],config,new("Alias"))!;
    Require(!solo.Describe(usual,[]).Player.Contains("sonst"),"Vergleich ohne ausreichende Stichprobe");
}

if (args is ["--frames", var frameDirectory])
{
    int total=0, shots=0, commits=0;
    foreach(var file in Directory.EnumerateFiles(frameDirectory, "*.replay"))
    {
        var frames=ReplayFrames.Read(Replay.Read(file),default);
        var stats=new PitchAnalysis(frames,frames.First(f=>f.Cars.Length>0).Cars[0].Name);
        Require(stats.Seconds>0 && stats.Heat.Count>0 && stats.FuelTime>0, "Fehlende Replay-Daten");
        Require(stats.Last<=stats.Supported && stats.UncoveredThreat<=stats.Threat &&
            stats.AerialContacts<=stats.Aerials && stats.Control<=stats.TouchTime, "Ungültige Replay-Zähler");
        total++;
        shots+=stats.Shots.Count;
        commits+=stats.DoubleCommits.Count;
    }
    Require(total>0,"Keine Replay-Dateien");
    Console.WriteLine($"{total} Replays mit Bewegungsdaten · erster Spieler je Replay · {shots} Schüsse · {commits} mögliche Doppelcommits");
    return;
}

if (args is ["--replays", var replayDirectory, ..])
{
    var library = new List<Replay>();
    int total = 0, errors = 0;
    foreach (var path in Directory.EnumerateFiles(replayDirectory, "*.replay"))
    {
        total++;
        try
        {
            var replay = Replay.Read(path);
            if (replay.Players.Length > 0)
                Require(ReplayStatistics.Merge([replay], new Settings(), new(replay.Players[0].Name), [], [], [], "all") == 1,
                    "Replay konnte keinem Statistiktag zugeordnet werden");
            Require(replay.Frames > 0 && replay.Map.Length > 0, "Fehlende Replay-Daten");
            Require(replay.Goals.Length == replay.Blue + replay.Orange, "Toranzahl");
            library.Add(replay);
        }
        catch (Exception ex) { errors++; Console.WriteLine($"{total}: {ex.Message}"); }
    }
    Console.WriteLine($"{total - errors}/{total} Replays gelesen");
    Require(total > 0 && errors == 0, "Replay-Test fehlgeschlagen");
    if (args.Length == 3 && int.TryParse(args[2], out var localPort))
    {
        var local = new Settings { Server = $"http://127.0.0.1:{localPort}", Token = new string('a',48) };
        var result = await ReplaySync.Run(library.ToArray(), local, new());
        Console.WriteLine(result.Status);
        Require(!(await ReplaySync.Run(library.ToArray(), local, new())).Changed, "Unveränderte Replays erneut übertragen");
        var oldCopy=library[0] with { Modified=0, Map="OldMap_P", Path="copy.replay" };
        Require(!(await ReplaySync.Run([oldCopy,..library],local,new())).Changed,"Ältere Kopie ersetzte die aktuelle Replay-Version.");
    }
    return;
}

CoachingChecks.Run();
ApiStatsChecks.Run();
ChanceChecks.Run();
if (args is ["--api-fixture"])
{
    var rows=JsonNode.Parse(Console.In.ReadToEnd())!["matches"]!.AsArray();
    var live=rows.OfType<JsonObject>().Where(LiveHistory.Eligible).ToArray();
    var model=new ChanceModel(live);
    Console.WriteLine($"{live.Length} Aufnahmen, {model.Count} Schüsse");
    foreach(var slot in Settings.Slots)
    {
        var stats=ApiStatistics.Read(live,slot);
        Console.WriteLine($"{slot}: {stats.Matches} Spiele, {stats.HitEvents} Kontakte, {model.For(slot,false).Rated} xG, {model.For(slot,true).Rated} Paraden bewertet");
    }
    return;
}
DuoChecks.Run();
var seekReceived = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
var builder = WebApplication.CreateBuilder();
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
await using var server = builder.Build();
server.UseWebSockets();
server.MapGet("/", async (HttpContext http) =>
{
    using var ws = await http.WebSockets.AcceptWebSocketAsync();
    var bytes = new byte[4096];
    var message = await ws.ReceiveAsync(bytes.AsMemory(), http.RequestAborted);
    var command = JsonNode.Parse(bytes.AsSpan(0, message.Count))!;
    Require(command["Command"]!.ToString() == "LoadReplay", "Falscher Replay-Befehl");
    var file = command["Data"]!["FileName"]?.ToString() ?? command["Data"]!["Path"]!.ToString();
    await Task.Delay(100);
    var reply = JsonSerializer.SerializeToUtf8Bytes(new { Event = "ReplayCreated", Data = new { FileName = file } });
    await ws.SendAsync(reply.AsMemory(), WebSocketMessageType.Text, true, http.RequestAborted);
    if (file == "Match 42")
    {
        var seekMessage = await ws.ReceiveAsync(bytes.AsMemory(), http.RequestAborted);
        var seek = JsonNode.Parse(bytes.AsSpan(0, seekMessage.Count))!;
        Require(seek["Command"]!.ToString() == "SeekReplay", "Falscher Sprungbefehl");
        seekReceived.SetResult(seek["Data"]!["Frame"]!.GetValue<int>());
    }
    await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, http.RequestAborted);
});
var data = new ConcurrentDictionary<string, JsonNode>();
server.MapGet("/api/version", () => new { version = 1 });
server.MapGet("/api/live", () => new { players = System.Array.Empty<object>() });
server.MapGet("/api/matches", () => new { matches = System.Array.Empty<object>() });
string rejectedId = Guid.NewGuid().ToString();
string retryId = Guid.NewGuid().ToString();
int retryAttempts = 0;
server.MapPost("/api/batches", async (HttpContext http) =>
{
    Require(http.Request.Headers.Authorization == "Bearer " + new string('a', 48), "Token fehlt.");
    using var gzip = new GZipStream(http.Request.Body, CompressionMode.Decompress);
    var batch = (await JsonNode.ParseAsync(gzip))!;
    Require(batch["source"]?.GetValue<string>() == "simulation", "Die Quelle wurde vermischt.");
    Require(batch["version"]?.GetValue<int>() == 1, "Protokollversion stimmt nicht.");
    var records = batch["records"]!.AsArray();
    Require(records.Count is > 0 and <= 128, "Paketgrenze stimmt nicht.");
    foreach (var record in records)
    {
        string captureTime = record!["at"]!.GetValue<string>();
        Require(captureTime.EndsWith('Z') && captureTime.Length == 24, "Zeitstempel ist nicht UTC mit Millisekunden.");
        Require(Guid.TryParse(record["sessionId"]!.GetValue<string>(), out _), "Die Session-ID fehlt.");
    }
    string id = batch["id"]!.GetValue<string>();
    if (id == rejectedId)
        http.Response.StatusCode = 422;
    else if (id == retryId && Interlocked.Increment(ref retryAttempts) == 1)
        http.Response.StatusCode = 503;
    else
        data.TryAdd(id, batch);
    return new { id, committed = true };
});

var settings = new Settings
{
    Player = "spieler1", Token = new string('a', 48),
    Accounts = new() { ["spieler1"] = "Steam|9876|0" }
};
var names = new Settings { PlayerNames=new(){["spieler1"]="Flo",["spieler2"]="Alex"} };
Require(names.WidgetLabel("1 · Tore Ø")=="Flo · Tore Ø" && names.WidgetLabel("2 · Punkte")=="Alex · Punkte","Widgetnamen fehlen.");
var namedGoal=LiveEventFeed.From("g",GameCapture.Now(),"GoalScored",new JsonObject{["Scorer"]=new JsonObject{["PlayerSlot"]="spieler2"}},"spieler1","Live",settings:names);
Require(namedGoal?.Text=="Alex erzielt ein Tor.","Anzeigename im Ereignis fehlt.");
var capture = new GameCapture(settings);
string match = Guid.NewGuid().ToString();
string session = Guid.NewGuid().ToString();
JsonObject Packet(string kind, int playlist = 2, int target = 1) => new()
{
    ["Event"] = kind,
    ["Data"] = new JsonObject
    {
        ["MatchGuid"] = match,
        ["Players"] = new JsonArray(
            new JsonObject { ["PrimaryId"] = "Steam|9876|0", ["Name"] = "Eigen", ["TeamNum"] = 0, ["Shortcut"] = 1, ["Boost"] = 78 },
            new JsonObject { ["PrimaryId"] = "Epic|xyz|0", ["Name"] = "Fremd", ["TeamNum"] = 1, ["Shortcut"] = 2 }),
        ["Game"] = new JsonObject
        {
            ["PlaylistId"] = playlist, ["bHasTarget"] = true,
            ["Target"] = new JsonObject { ["Shortcut"] = target, ["TeamNum"] = 0 }
        }
    }
};

var earlyCapture = new GameCapture(settings);
Require(earlyCapture.Parse(Packet("CountdownBegin"),session)==null,"Unbestätigtes Spiel gespeichert");
Require(earlyCapture.Parse(Packet("UpdateState"),session)?.KickoffAt != null,"Früher Countdown fehlt");
Require(earlyCapture.Parse(Packet("UpdateState"),session)?.KickoffAt == null,"Früher Countdown wiederholt");
var practice = Packet("UpdateState",991);
practice["Data"]!.AsObject().Remove("MatchGuid");
Require(capture.Parse(practice,session)==null,"Unbekannte Aktivität ohne GUID erfasst.");
settings.VerifiedPlaylists[991]="training";
var firstPractice=capture.Parse(practice,session);
Require(firstPractice?.MatchType=="training" && Guid.TryParse(firstPractice.MatchGuid,out _),"Trainings-ID fehlt.");
Require(capture.Parse(practice,session)?.MatchGuid==firstPractice!.MatchGuid,"Training wurde zerteilt.");
Require(capture.Parse(practice,Guid.NewGuid().ToString())?.MatchGuid!=firstPractice.MatchGuid,"Training über Sessiongrenze vermischt.");
var bots=Packet("UpdateState");
bots["Data"]!["Players"]![1]!["bBot"]=true;
Require(capture.Parse(bots,session)==null,"Nur Bots erkannt.");
Require(capture.Parse(Packet("UpdateState", 6), session) is null, "Privates Match wurde erfasst.");
Require(capture.Parse(Packet("UpdateState", 34), session)?.MatchType == "turnier", "Offizielle Turnier-Playlist fehlt.");
Require(capture.Parse(Packet("UpdateState", 22), session) is null, "Ungeprüftes benutzerdefiniertes Turnier wurde erfasst.");
Require(capture.Parse(Packet("UpdateState", target: 2), session) is null, "Fremdes Kameraziel wurde erfasst.");
var tick = capture.Parse(Packet("UpdateState"), session);
Require(tick is not null, "Eigenes Kameraziel führte zur Ablehnung.");
Require(GameCapture.Integer(tick!.Data["Game"] as JsonObject, "PlaylistId") == 2, "Bereinigte numerische Live-Felder müssen lesbar bleiben.");
var goal = Packet("GoalScored");
goal["Data"]!["Scorer"] = new JsonObject { ["Name"] = "Eigen", ["Shortcut"] = 1, ["TeamNum"] = 0 };
Require(capture.Parse(goal, session)?.Data["Scorer"]?["PlayerSlot"]?.GetValue<string>() == "spieler1", "Torschütze mit Match-Kürzel wurde nicht dem eigenen Spielerslot zugeordnet.");
var demoPacket = Packet("StatfeedEvent");
demoPacket["Data"]!["EventName"] = "Demolish";
demoPacket["Data"]!["MainTarget"] = new JsonObject { ["Name"] = "BallBump42", ["Shortcut"] = 2, ["TeamNum"] = 1 };
demoPacket["Data"]!["SecondaryTarget"] = new JsonObject { ["Name"] = "Eigen", ["Shortcut"] = 1, ["TeamNum"] = 0 };
var incomingDemo = capture.Parse(demoPacket, session)!;
Require(capture.Parse(Packet("UpdateState",target:2),session)==null,"Fremdkamera nach Demo übernommen.");
Require(capture.Parse(goal,session)?.Event=="GoalScored","Tor nach Demolierung verloren.");
var sharedTime=DateTimeOffset.UtcNow;
var eventData=new JsonObject{
    ["GoalSpeed"]=100d,["GoalTime"]=32,["Scorer"]=new JsonObject{["TeamNum"]=0,["Shortcut"]=1,["Participant"]=9},
    ["BallLastTouch"]=new JsonObject{["Player"]=new JsonObject{["Participant"]=9},["Speed"]=88d}};
var peerData=new JsonObject{["matchGuid"]=match,["events"]=new JsonArray(
    new JsonObject{["event"]="GoalScored",["at"]=sharedTime.ToString("O"),["matchGuid"]=match,["data"]=eventData},
    new JsonObject{["event"]="BallHit",["at"]=sharedTime.AddSeconds(-1).ToString("O"),["matchGuid"]=match,["data"]=new JsonObject{
        ["Players"]=new JsonArray(new JsonObject{["Participant"]=9}),["Ball"]=new JsonObject{["PostHitSpeed"]=88d,["Location"]=new JsonObject{["X"]=55d}}}})};
var recovered=SharedGoals.Read(peerData,tick,match,sharedTime).Single();
Require(recovered.Contact?["X"]?.GetValue<double>()==55 && recovered.Goal.Data["Scorer"]?["PlayerSlot"]?.ToString()=="spieler1","Partnerkontakt oder eigenes Tor fehlt.");
Require(!SharedGoals.Read(peerData,tick,Guid.NewGuid().ToString(),sharedTime).Any() &&
    !SharedGoals.Read(peerData,tick,match,sharedTime.AddSeconds(12)).Any(),"Fremdes oder altes Tor übernommen.");
var partialState=new JsonObject{["Players"]=new JsonArray(new JsonObject{["PlayerSlot"]="spieler1",["TeamNum"]=0,["Goals"]=1})};
var fullState=new JsonObject{["Players"]=new JsonArray(new JsonObject{["PlayerSlot"]="spieler1",["TeamNum"]=0,["Goals"]=2,["Shots"]=4,["Participant"]=9})};
var mergedState=SharedGoals.Supplement(partialState,fullState,"spieler1")!;
Require(mergedState["Players"]![0]!["Goals"]!.GetValue<int>()==2 && mergedState["Players"]![0]!["Shots"]!.GetValue<int>()==4 &&
    mergedState["Players"]![0]!["Participant"]==null && partialState["Players"]![0]!["Goals"]!.GetValue<int>()==1,"Live-Ergänzung verändert Rohdaten oder verwechselt Teilnehmer.");
var shotHit=JsonNode.Parse("""{"Players":[{"Participant":9}],"Ball":{"PostHitSpeed":88,"Location":{"X":2048,"Y":2560}}}""")!.AsObject();
var hitRecord=new CaptureRecord(sharedTime.AddSeconds(-1).ToString("O"),session,"BallHit",shotHit,match);
var shotPoints=ShotOrigin.Extract([hitRecord,recovered.Goal]).ToArray();
Require(shotPoints.Length==1 && shotPoints[0].X==.75 && shotPoints[0].Y==.25 && shotPoints[0].Slot=="spieler1","Falscher Schussort.");
Require(ShotOrigin.Unique(shotPoints.Concat(shotPoints)).Length==1,"Tor aus zwei Quellen doppelt gezählt.");
Require(!ShotOrigin.Extract([hitRecord with {MatchGuid="anderes"},recovered.Goal]).Any() &&
    !ShotOrigin.Extract([hitRecord,hitRecord with {Event="RoundStarted"},recovered.Goal]).Any(),"Unzulässiger Kontakt zugeordnet.");
var oldStats=new JsonObject{["Goals"]=1,["TeamNum"]=0};
var newStats=new JsonObject{["Goals"]=2,["TeamNum"]=0};
var fallback=SharedGoals.Counter(tick,oldStats,newStats,"spieler1");
Require(fallback!=null && SharedGoals.Same(fallback,recovered.Goal) && SharedGoals.Counter(tick,null,newStats,"spieler1")==null,"Tor-Fallback fehlerhaft.");
var localDemo = LiveEventFeed.From("local", incomingDemo.At, incomingDemo.Event, incomingDemo.Data, "spieler1", "Mein Match",
    incomingDemo.LocalDemolisherName);
Require(localDemo?.Text == "Du wurdest von BallBump42 zerstört.", "Name des Gegners fehlt in der lokalen Demolierungsanzeige.");
string storedDemo = JsonSerializer.Serialize(incomingDemo, Settings.Json);
Require(storedDemo.Contains("BallBump42") && !storedDemo.Contains("PrimaryId"), "Der Upload muss den Anzeigenamen ohne Konto-ID enthalten.");
var remoteDemo = LiveEventFeed.From("remote", incomingDemo.At, incomingDemo.Event, incomingDemo.Data, "spieler1", "Anderes Match");
Require(remoteDemo?.Text.Contains("BallBump42") == true, "Der Anzeigename fehlt in der Serveransicht.");
var json = JsonSerializer.Serialize(tick, Settings.Json);
Require(!json.Contains("PrimaryId") && json.Contains("Fremd") && !json.Contains("Boost"), "Fremd- oder Zuschauerfelder blieben erhalten.");
Require(capture.Parse(Packet("MatchEnded"), session) is { Data.Count: 0 }, "Leerer Abschluss darf keinen Sieger eintragen.");
capture.Parse(Packet("ReplayCreated"), session);
Require(capture.Parse(Packet("UpdateState"), session) is null, "Geladenes Replay wurde erfasst.");
var series = new OpponentSeries();
static JsonArray Opponents(params string[] ids) => new(ids.Select(id =>
    new JsonObject { ["PrimaryId"] = id, ["TeamNum"] = 1 }).ToArray());
var team = Opponents("Steam|111|0", "Epic|222|0");
Require(series.Observe("a", 2, 0, team) == 1, "Erstes Spiel falsch gezählt.");
series.Complete("a");
series.Interrupt("a");
Require(series.Observe("b", 2, 0, Opponents("Epic|222|0", "Steam|111|0")) == 2, "Gleiche Gegner wurden nicht erkannt.");
series.Complete("b");
Require(series.Observe("c", 2, 0, Opponents("Steam|333|0", "Epic|222|0")) == 1, "Neuer Gegner hat die Serie nicht zurückgesetzt.");
Require(series.Current.Any(x=>x.Run==3 && x.Total==3),"Einzelner Gegner ging bei Teamwechsel verloren.");
series.Interrupt("c");
Require(series.Observe("d", 2, 0, team) == 1, "Abgebrochenes Spiel wurde überbrückt.");
Require(series.Current[0].Total==3 && series.Current.Any(x=>x.Total==4 && x.Run==4),"Session-Summen falsch.");
series.Observe("d",2,0,team);
Require(series.Current[0].Total==3,"Doppeltes Paket als neue Begegnung gezählt.");
series.Interrupt("d");
series.Observe("d",2,0,team);
Require(series.Current[0].Total==3,"Wiedereintritt doppelt gezählt.");
Require(!JsonSerializer.Serialize(tick! with {Encounters=series.Current}, Settings.Json).Contains("encounters"),"Gegnerhistorie hochgeladen.");
Require(series.Observe("d", 2, 0, Opponents("Steam|111|0")) is null, "Unvollständige Gegnerliste wurde als sicher gezählt.");
series.Reset();
Require(series.Observe("e",2,0,team)==1 && series.Current.All(x=>x.Total==1),"Neue Session enthält alte Gegner.");
Require(!JsonSerializer.Serialize(tick! with { OpponentRun = 8 }, Settings.Json).Contains("opponentRun"), "Lokaler Serienstand wurde serialisiert.");
var demolition = LiveEventFeed.From("a", GameCapture.Now(), "StatfeedEvent", new JsonObject
{
    ["EventName"] = "Demolish", ["MainTarget"] = new JsonObject { ["Participant"] = 3 },
    ["SecondaryTarget"] = new JsonObject { ["PlayerSlot"] = "spieler1" }
}, "spieler1", "Mein Match");
Require(demolition is { Kind: "demo", Personal: true } && demolition.Text.StartsWith("Du wurdest"),
    "Eigene Demolierung wurde nicht als Zerstörung angezeigt.");
var shot = LiveEventFeed.From("b", GameCapture.Now(), "StatfeedEvent", new JsonObject
{
    ["EventName"] = "ShotOnGoal", ["MainTarget"] = new JsonObject { ["PlayerSlot"] = "spieler1" }
}, "spieler1", "Mein Match");
Require(shot is { Kind: "shot", Personal: true }, "Schuss wurde nicht als Live-Ereignis erkannt.");
var viewport = new LiveMatchState();
var withScore = new CaptureRecord(GameCapture.Now(), session, "UpdateState", new JsonObject
{
    ["Game"] = new JsonObject { ["Teams"] = new JsonArray(new JsonObject { ["TeamNum"] = 0, ["Score"] = 4 },
        new JsonObject { ["TeamNum"] = 1, ["Score"] = 2 }) }
}, match, "casual");
Require(LiveMatchState.SameMatch(match, match.ToUpperInvariant()) &&
    !LiveMatchState.SameMatch(match, Guid.NewGuid().ToString()) && !LiveMatchState.SameMatch(null, null),
    "Gemeinsamer Spielstand wurde anhand der Match-ID nicht zuverlässig erkannt.");
Require(ReferenceEquals(LiveMatchState.PreferCompleteScore(new JsonObject(), withScore.Data), withScore.Data),
    "Vollständiger geteilter Spielstand wurde nicht bevorzugt.");
viewport.Update(withScore);
viewport.Update(withScore with { Data = new JsonObject { ["Game"] = new JsonObject { ["TimeSeconds"] = 92 } } });
Require(LiveMatchState.TeamScore(viewport.Snapshot!.Data, 0) == 4 && LiveMatchState.TeamScore(viewport.Snapshot.Data, 1) == 2,
    "Ein Zwischenpaket ohne Teams löschte den Spielstand.");
viewport.End(match, true);
Require(!viewport.Active && viewport.Completed && LiveMatchState.TeamScore(viewport.Snapshot.Data, 0) == 4,
    "Matchende löschte den Spielstand.");
viewport.Update(withScore with { MatchGuid = Guid.NewGuid().ToString(), Data = new JsonObject() });
Require(LiveMatchState.TeamScore(viewport.Snapshot!.Data, 0) is null, "Der Spielstand wurde ins nächste Match übernommen.");
Require(!JsonSerializer.Serialize(withScore with { OwnDisplayName = "privater Anzeigename" }, Settings.Json).Contains("privater Anzeigename"),
    "Der lokale Anzeigename wurde für den Upload serialisiert.");
var closedMatch = JsonNode.Parse("""
[{"recordings":[
 {"player":"spieler1","type":"ranked","state":{"Game":{"bHasWinner":true,"Winner":"Orange"},"Players":[{"PlayerSlot":"spieler1","TeamNum":0},{"PlayerSlot":"spieler2","TeamNum":0}]}},
 {"player":"spieler2","type":"ranked","left":"exit","state":{"Players":[]}}
]}]
""")!.AsArray();
Require(RecentForm.For(closedMatch,"spieler2").Last().Code=="N","Partnerdaten nach Schließen verloren.");
closedMatch[0]!["recordings"]![0]!["state"]!["Game"]!["Teams"]=JsonNode.Parse("""[{"TeamNum":1,"Score":4},{"TeamNum":0,"Score":2}]""");
Require(RecentForm.For(closedMatch,"spieler2").Last().FinalScore=="2:4","Endstand des Partners fehlt.");
closedMatch[0]!["recordings"]![0]!["state"]!["Players"]![1]!["TeamNum"]=1;
Require(RecentForm.For(closedMatch,"spieler2").Last().Code=="S","Gegner dem eigenen Team zugeordnet.");
Require(RecentForm.For(closedMatch,"spieler2").Last().FinalScore=="4:2","Endstand aus falscher Teamsicht.");
closedMatch[0]!["recordings"]![0]!["state"]!["Game"]!["bHasWinner"]=false;
Require(RecentForm.For(closedMatch,"spieler2").Last().Code=="?","Abbruch als Ergebnis gewertet.");
Require(RecentForm.For(closedMatch,"spieler2").Last().FinalScore=="–","Zwischenstand als Endstand gewertet.");
Require(RecentForm.For(closedMatch,"spieler2").Last().Description.Contains("kein bestätigtes Ergebnis"),"Abbruch nicht erklärt.");
var history=new JsonArray();
foreach(int winner in new[]{0,1,-1,0,0,1}){
    var sources=new JsonArray();
    for(int i=0;i<2;i++){
        string slot="spieler"+(i+1);
        sources.Add(new JsonObject{["player"]=slot,["type"]="ranked",["ended"]="end",["winner"]=winner,
            ["state"]=new JsonObject{["Players"]=new JsonArray(new JsonObject{["PlayerSlot"]=slot,["TeamNum"]=i})}});
    }
    history.Add(new JsonObject{["recordings"]=sources});
}
Require(RecentForm.Capacity(630)>5 && RecentForm.Capacity(1800)==30,"Formbreite falsch.");
var summary=JsonSerializer.SerializeToNode(RecentForm.Row(history,"spieler1","Test",12))!;
Require(summary["Cells"]!.AsArray().Count==12 && summary["Rate"]!.ToString()=="60 %" && summary["Streak"]!.ToString()=="1 S" && summary["Goals"]!.ToString()=="–","Formstatistik falsch.");
var form=RecentForm.For(history,"spieler1");
Require(string.Concat(form.Select(c=>c.Code))=="SS?NS" && form.Last().Latest,"Form ist falsch sortiert.");
Require(string.Concat(RecentForm.For(history,"spieler2").Select(c=>c.Code))=="NN?SN","Duell falsch gewertet.");
history[0]!["recordings"]![1]!["winner"]=1;
Require(RecentForm.For(history,"spieler1").Last().Code=="?","Widersprüchliches Ergebnis gewertet.");
Require(RecentForm.For(new JsonArray(),"spieler1").All(c=>c.Code=="–"&&!c.Latest),"Leere Form falsch.");
Require(LiveEventFeed.GoalSpeedKmh(new JsonObject { ["GoalSpeed"] = 116.855 }) == 116.855,
    "Die gemeldete Tor-Ballgeschwindigkeit wurde erneut umgerechnet.");
Require(!LiveEventFeed.IsGoal(new JsonObject { ["GoalSpeed"] = 0d, ["GoalTime"] = 0 }),
    "Das leere Wiederholungspaket wurde als Tor dargestellt.");
Require(!JsonSerializer.Serialize(withScore with { LocalActorName = "PrivaterGegnername" }, Settings.Json).Contains("PrivaterGegnername"),
    "Lokaler Gegnername wurde serialisiert.");
Require(GoalFrontProjection.Position(0, 5120, 0) == (130d, 110d), "Bodenmitte der Torfront ist falsch.");
Require(GoalFrontProjection.Position(450, 5120, 420) is { X: < 130, Y: < 110 } &&
    GoalFrontProjection.Position(450, -5120, 420) is { X: > 130, Y: < 110 },
    "Torfront wurde für eine Spielseite nicht gespiegelt.");
Require(GoalFrontProjection.Position(0, 0, 0) is null, "Punkt von der Feldmitte wurde als Torposition angezeigt.");
var goalTime = DateTimeOffset.UtcNow;
var originalGoal = new JsonObject { ["GoalSpeed"] = 110d, ["GoalTime"] = 28, ["BallLastTouch"] = new JsonObject { ["Speed"] = 88d } };
var replayGoal = new JsonObject
{
    ["GoalSpeed"] = 0d, ["GoalTime"] = 0, ["BallLastTouch"] = new JsonObject { ["Speed"] = 88d },
    ["ImpactLocation"] = new JsonObject { ["X"] = 650d, ["Y"] = 5310d, ["Z"] = 540d }
};
var mapped = GoalHeatmapData.Project([new(goalTime, originalGoal), new(goalTime.AddSeconds(1), originalGoal),
    new(goalTime.AddSeconds(9), replayGoal)]);
Require(mapped.Count == 1 && mapped[0] == (0, 0, false), "Tor-Heatmap hat Ersatzposition, Spiegelung oder Duplikat falsch verarbeitet.");
var timer = new GoalNoticeTiming();
timer.Start(match, goalTime, 68, false);
Require(!timer.ShouldHide(match, "ClockUpdatedSeconds", goalTime.AddMilliseconds(200), null, 67), "Frühes Torpaket blendete Hinweis aus.");
Require(!timer.ShouldHide(match, "GoalReplayStart", goalTime.AddSeconds(1), true, 68), "Hinweis endete beim Replay-Start.");
Require(!timer.ShouldHide(match, "UpdateState", goalTime.AddSeconds(6), true, 68), "Hinweis endete während des Replays.");
Require(!timer.ShouldHide(match, "ClockUpdatedSeconds", goalTime.AddSeconds(6.1), null, 67), "Uhr beendete laufendes Replay.");
Require(!timer.ShouldHide(match, "UpdateState", goalTime.AddSeconds(7), false, 67), "Status beendete laufendes Replay.");
Require(!timer.ShouldHide(match, "GoalReplayWillEnd", goalTime.AddSeconds(8), false, 67), "Replay-Vorwarnung beendete Anzeige.");
Require(timer.ShouldHide(match, "GoalReplayEnd", goalTime.AddSeconds(9), null, null), "Replay-Ende blendete Hinweis nicht aus.");
timer.Start(match, goalTime, 68, false);
Require(timer.ShouldHide(match, "ClockUpdatedSeconds", goalTime.AddSeconds(3), null, 67), "Spieluhr hat den Hinweis nicht ausgeblendet.");
timer.Start(match, goalTime, 68, true);
Require(!timer.ShouldHide(match, "UpdateState", goalTime.AddSeconds(1), false, 67), "Einzelnes Statuspaket beendete Replay.");
Require(!timer.ShouldHide(match, "UpdateState", goalTime.AddSeconds(2), true, 68), "Partner-Replay ausgeblendet.");
Require(!timer.ShouldHide(match, "UpdateState", goalTime.AddSeconds(7), false, 68), "Entprellung nicht zurückgesetzt.");
Require(timer.ShouldHide(match, "UpdateState", goalTime.AddSeconds(8), false, 68), "Partner-Replay blieb sichtbar.");
timer.Start(match, goalTime, 68, false);
Require(!timer.ShouldHide(match, "UpdateState", goalTime.AddSeconds(.2), false, 67) &&
        !timer.ShouldHide(match, "UpdateState", goalTime.AddSeconds(2), false, 67), "Nachlaufende Uhr beendete Anzeige vor Replay.");
Require(timer.ShouldHide(match, "CountdownBegin", goalTime.AddSeconds(3), null, null), "Anzeige blieb beim Anstoß sichtbar.");
originalGoal["Scorer"] = new JsonObject { ["TeamNum"] = 0, ["PlayerSlot"] = "spieler1" };
var blueShot = new ShotOrigin(match, goalTime, .75, .25, 0, "spieler1");
var orangeShot = blueShot with { X = .25, Y = .75, Team = 1 };
var straight = blueShot with { X = .5, Y = .5 };
Require(straight.DistanceMetres == 51.2 && straight.AngleDegrees == 0 &&
        Math.Abs(blueShot.DistanceMetres-orangeShot.DistanceMetres)<.001 &&
        Math.Abs(blueShot.AngleDegrees-38.66)<.01, "Schussdistanz oder Schusswinkel falsch");
Require(blueShot.TowardsRight == (.75, .25) && orangeShot.TowardsRight == blueShot.TowardsRight,
    "Gleichartige Angriffe beider Teams müssen auf demselben Punkt liegen.");
Require(GoalHeatmapData.ConfirmedGoals([new(goalTime, originalGoal), new(goalTime.AddSeconds(9), replayGoal)])
    .Single() is { Slot: "spieler1", BlueGoal: false }, "Torfront verlor den Schützen oder die Torseite.");
originalGoal["ImpactLocation"] = new JsonObject { ["X"] = -160d, ["Y"] = -5289d, ["Z"] = 179d };
Require(GoalHeatmapData.Project([new(goalTime, originalGoal)]).Count == 0,
    "Alte Position aus dem ersten Torpaket wurde verwendet.");
Require(GoalHeatmapData.ConfirmedImpact(originalGoal, replayGoal, TimeSpan.FromSeconds(9))?["Y"]?.GetValue<double>() == 5310d,
    "Bestätigte Position wurde nicht anstelle der alten Torposition verwendet.");
Require(GoalHeatmapData.ConfirmedImpact(originalGoal, replayGoal, TimeSpan.FromSeconds(21)) is null,
    "Zu spätes Folgepaket wurde einem Tor zugeordnet.");
Require(LiveMatchState.TeamLabel(0) == "Team Blau" && LiveMatchState.TeamLabel(1) == "Team Orange" &&
    LiveMatchState.TeamLabel(255) is null && LiveMatchState.TeamLabel(null) is null, "Teamfarben wurden falsch zugeordnet.");
Require(GoalHeatmapData.ProvisionalImpact(originalGoal, null, null) is null, "Falsche Torseite wurde vorläufig eingezeichnet.");
var candidate = GoalHeatmapData.ConfirmedImpact(originalGoal, replayGoal, TimeSpan.FromSeconds(9))!;
originalGoal["ImpactLocation"] = candidate.DeepClone();
Require(GoalHeatmapData.ProvisionalImpact(originalGoal, null, null) is not null &&
    GoalHeatmapData.ProvisionalImpact(originalGoal, candidate, null) is null, "Erster Punkt oder Schutz vor alter Doppelposition fehlt.");
Require(GoalHeatmapData.Points([new(goalTime, originalGoal), new(goalTime.AddSeconds(9), replayGoal)]).Single().X is > 0 and < 1,
    "Der Heatmap-Punkt wurde nicht kontinuierlich projiziert.");
Require(LiveMatchState.IsTeamGoal(0, false) == true && LiveMatchState.IsTeamGoal(0, true) == false &&
    LiveMatchState.IsTeamGoal(1, true) == true && LiveMatchState.IsTeamGoal(1, false) == false &&
    LiveMatchState.IsTeamGoal(null, true) is null, "Tore und Gegentore wurden nicht teambezogen behandelt.");
var partial = new JsonObject { ["player"] = "spieler1", ["state"] = new JsonObject() };
var complete = new JsonObject { ["player"] = "spieler2", ["ended"] = GameCapture.Now(),
    ["state"] = new JsonObject { ["Game"] = new JsonObject { ["Teams"] = new JsonArray(
        new JsonObject { ["TeamNum"] = 0, ["Score"] = 4 }, new JsonObject { ["TeamNum"] = 1, ["Score"] = 2 }) } } };
Require(LiveMatchState.TeamScore(LiveMatchState.FinalRecording(new JsonArray(partial, complete))?["state"] as JsonObject, 0) == 4,
    "Der Endstand der zweiten Aufnahme wurde nicht für das gemeinsame Match übernommen.");
await server.StartAsync();
settings.Server = server.Urls.Single();
using (var playbackTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
{
    var port = new Uri(settings.Server).Port;
    var native = Path.Combine(ReplayPlayback.Demos, "Match 42.replay");
    Require(await ReplayPlayback.ConnectAndLoad(port, native, playbackTimeout.Token, 150) == "Match 42", "Replay-Dateiname");
    Require(await seekReceived.Task.WaitAsync(playbackTimeout.Token) == 150, "Replay-Sprung");
    var imported = Path.GetFullPath("Test ä.replay");
    Require(await ReplayPlayback.ConnectAndLoad(port, imported, playbackTimeout.Token) == imported.Replace('\\','/'), "Replay-Pfad");
}
string directory = Path.Combine(Path.GetTempPath(), "RocketViewer-native-check-" + Guid.NewGuid().ToString("N"));
var client = new ViewerClient(settings, true, directory);
var otherServer = new Settings { Server = "https://other.example", Accounts = settings.Accounts, Token = settings.Token };
var otherAccount = new Settings { Server = settings.Server, Token = settings.Token,
    Accounts = new() { ["spieler1"] = "Steam|9877|0" } };
Require(client.StorageDirectory != new ViewerClient(otherServer, true, directory).StorageDirectory &&
        client.StorageDirectory != new ViewerClient(otherAccount, true, directory).StorageDirectory &&
        client.StorageDirectory == new ViewerClient(settings, true, directory).StorageDirectory,
        "Der Offline-Puffer muss stabil und nach Server und Konto getrennt sein.");
client.ToggleOffline();
using var cancel = new CancellationTokenSource();
var running = client.Run(cancel.Token);
await Task.Delay(1700);
Require(data.IsEmpty, "Simulierter Offline-Modus hat Daten übertragen.");
var files = Directory.EnumerateFiles(directory, "*.batch", SearchOption.AllDirectories).ToArray();
Require(files.Length > 0, "Offline-Puffer wurde nicht dauerhaft geschrieben.");
string storedBatch = JsonNode.Parse(File.ReadAllText(files[0]))!["id"]!.GetValue<string>();
var sampleBatch = JsonNode.Parse(File.ReadAllText(files[0]))!;
sampleBatch["id"] = rejectedId;
string rejectedJson = sampleBatch.ToJsonString();
File.WriteAllText(Path.Combine(client.StorageDirectory, "000-reject.batch"), rejectedJson);
sampleBatch["id"] = retryId;
File.WriteAllText(Path.Combine(client.StorageDirectory, "001-retry.batch"), sampleBatch.ToJsonString());
client.ToggleOffline();
for (int i = 0; i < 30 && !data.ContainsKey(storedBatch); i++) await Task.Delay(150);
Require(data.ContainsKey(storedBatch), "Offline-Paket wurde nicht bestätigt.");
Require(data.ContainsKey(retryId) && retryAttempts >= 2, "Temporärer Fehler wurde nicht erneut versucht.");
Require(!data.ContainsKey(rejectedId) &&
        File.ReadAllText(Directory.GetFiles(client.StorageDirectory, "*.rejected").Single()) == rejectedJson,
        "Dauerhaft abgelehntes Paket muss unverändert erhalten bleiben.");
cancel.Cancel();
await running;
Console.WriteLine("C#-Erfassung, Datenschutz, Zuschauerfilter, Replay-Sperre, Ereigniszuordnung und Offline-Wiederholung geprüft.");
