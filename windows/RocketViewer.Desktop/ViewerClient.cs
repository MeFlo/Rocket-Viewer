using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RocketViewer;

internal sealed record SpoolBatch(string Id, int Version, string Source, IReadOnlyList<CaptureRecord> Records);
internal sealed record GameSession(string Id, DateTime ProcessStarted, string LastSeen);
internal sealed record ClientStatus(string Local, string Server, int Packets, long Pending,long Bytes,long Sent, string? Error = null, string? CaptureDecision = null);

internal sealed class ViewerClient(Settings settings, bool simulation, string? storageRoot = null)
{
    private readonly object _gate = new();
    private readonly List<CaptureRecord> _pending = new(144);
    private readonly string _scope = Path.Combine(storageRoot ?? Settings.Root, settings.Player,
        simulation ? "simulation" : "real", DestinationKey(settings));
    internal string StorageDirectory => _scope;

    private static string DestinationKey(Settings settings)
    {
        // Keep account IDs out of paths. Renewing a token must not orphan queued uploads.
        var server = new Uri(settings.Server).GetLeftPart(UriPartial.Authority);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{server}\n{settings.OwnAccount}")));
    }

    private readonly string _source = simulation ? "simulation" : "real";
    private readonly GameCapture _capture = new(settings);
    private string _local = "Suche Rocket League …", _server = "Verbinde …";
    private string? _error;
    private long _packets;
    private long _rate,_sent;
    private int _ordinal;
    private long _lastFlush;
    private bool _simulateOffline;
    internal bool Simulation => simulation;
    internal volatile ReplayPlayback? Playback;
    internal bool ToggleOffline() => _simulateOffline = !_simulateOffline;

    internal event Action<CaptureRecord>? Recorded;
    internal event Action<JsonArray>? Performance;
    internal event Action<JsonArray>? Matches;
    internal event Action<JsonArray>? Live;
    internal event Action<ClientStatus>? Status;

    internal async Task Run(CancellationToken token)
    {
        Directory.CreateDirectory(_scope);
        try
        {
            await Task.WhenAll(simulation ? Simulate(token) : Capture(token), Synchronize(token), Measure(token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            try { Flush(force: true); }
            catch (IOException) { }
        }
    }

    private async Task Capture(CancellationToken token)
    {
        var sessionPath = Path.Combine(_scope, "session.json");
        GameSession? session = null;
        if (File.Exists(sessionPath))
        {
            try { session = JsonSerializer.Deserialize<GameSession>(File.ReadAllText(sessionPath), Settings.Json); }
            catch (JsonException) { }
        }
        bool resumed = session is not null;
        while (!token.IsCancellationRequested)
        {
            try
            {
                var process = GameCapture.ProcessStarted();
                if (process != session?.ProcessStarted)
                {
                    _capture.ResetSeries();
                    if (session is not null)
                    {
                        Record(new CaptureRecord(resumed ? session.LastSeen : GameCapture.Now(), session.Id,
                            "SessionEnded", new JsonObject { ["Uncertain"] = resumed }));
                        Flush(force: true);
                        File.Delete(sessionPath);
                    }
                    session = process is { } start ? new GameSession(Guid.NewGuid().ToString(), start, GameCapture.Now()) : null;
                    if (session is not null)
                    {
                        Record(new CaptureRecord(session.ProcessStarted.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
                            session.Id, "SessionStarted", new JsonObject()));
                        Flush(force: true);
                        SaveSession(sessionPath, session);
                    }
                }
                else if (session is not null && resumed)
                {
                    Record(new CaptureRecord(session.LastSeen, session.Id, "CaptureGapStarted", new JsonObject()));
                }
                resumed = false;
                if (session is null)
                {
                    _local = "Rocket League geschlossen";
                    await Task.Delay(1000, token);
                    continue;
                }

                _local = "Suche lokale Stats API …";
                using var socket = new ClientWebSocket();
                using (var handshake = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    handshake.CancelAfter(TimeSpan.FromSeconds(3));
                    await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{settings.GamePort}"), handshake.Token);
                }
                Record(new CaptureRecord(GameCapture.Now(), session.Id, "CaptureGapEnded", new JsonObject()));
                _local = "Stats API verbunden";
                Playback = new ReplayPlayback(socket);
                long lastCheck = Environment.TickCount64;
                using var connection = CancellationTokenSource.CreateLinkedTokenSource(token);
                Task<JsonObject?> incoming = GameCapture.Receive(socket, connection.Token);
                Task processCheck = Task.Delay(1000, connection.Token);
                try
                {
                    while (!token.IsCancellationRequested)
                    {
                        if (await Task.WhenAny(incoming, processCheck) == incoming)
                        {
                            var packet = await incoming;
                            if (packet is null) break;
                            Playback.Observe(packet);
                            Interlocked.Increment(ref _packets);
                            if (_capture.Parse(packet, session.Id) is { } record) Record(record);
                            incoming = GameCapture.Receive(socket, connection.Token);
                        }
                        if (processCheck.IsCompleted) processCheck = Task.Delay(1000, connection.Token);
                        if (Environment.TickCount64 - lastCheck < 1500) continue;
                        if (GameCapture.ProcessStarted() != session.ProcessStarted) break;
                        session = session with { LastSeen = GameCapture.Now() };
                        SaveSession(sessionPath, session);
                        lastCheck = Environment.TickCount64;
                    }
                }
                finally
                {
                    Playback.Disconnected();
                    Playback = null;
                    connection.Cancel();
                    try { await incoming; }
                    catch (Exception ex) when (ex is OperationCanceledException or WebSocketException) { }
                    if (!token.IsCancellationRequested)
                        Record(new CaptureRecord(GameCapture.Now(), session.Id, "CaptureGapStarted", new JsonObject()));
                }
            }
            catch (Exception ex) when (!token.IsCancellationRequested &&
                ex is WebSocketException or IOException or OperationCanceledException or UnauthorizedAccessException)
            {
                _local = ex is IOException or UnauthorizedAccessException ? "Lokaler Puffer prüfen" : "Stats API getrennt";
            }
            await Task.Delay(900, token);
        }
    }

    private static void SaveSession(string path, GameSession session)
    {
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(session, Settings.Json));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    private async Task Simulate(CancellationToken token)
    {
        string session = Guid.NewGuid().ToString(), match = Guid.NewGuid().ToString();
        _local = "Simulation aktiv";
        Record(new CaptureRecord(GameCapture.Now(), session, "SessionStarted", new JsonObject()));
        try
        {
            for (int tick = -60; ; tick++)
            {
                int seconds = Math.Max(0, tick / 20);
                int blue = seconds / 15 % 6, orange = seconds / 23 % 4;
                Interlocked.Increment(ref _packets);
                var state = new JsonObject
                {
                    ["Game"] = new JsonObject
                    {
                        ["PlaylistId"] = 2, ["TimeSeconds"] = 300 - seconds % 300, ["Arena"] = "Stadium_P",
                        ["Teams"] = new JsonArray(new JsonObject { ["TeamNum"] = 0, ["Score"] = blue },
                            new JsonObject { ["TeamNum"] = 1, ["Score"] = orange })
                    },
                    ["Players"] = new JsonArray(new JsonObject
                    {
                        ["PlayerSlot"] = settings.Player, ["TeamNum"] = 0,
                        ["Goals"] = blue, ["Shots"] = seconds / 6, ["Saves"] = seconds / 14
                    })
                };
                Record(new CaptureRecord(GameCapture.Now(), session, "UpdateState", state, match, "casual"));
                if (tick is -60 or 0)
                    Record(new CaptureRecord(GameCapture.Now(), session, tick == 0 ? "RoundStarted" : "CountdownBegin",
                        new JsonObject(), match, "casual"));
                if (tick > 0 && tick % 160 == 0)
                    Record(new CaptureRecord(GameCapture.Now(), session, "StatfeedEvent", new JsonObject
                    {
                        ["EventName"] = "Demolish",
                        ["MainTarget"] = new JsonObject { ["Participant"] = 3, ["TeamNum"] = 1 },
                        ["SecondaryTarget"] = new JsonObject { ["PlayerSlot"] = settings.Player, ["TeamNum"] = 0 },
                    }, match, "casual"));
                if (tick > 0 && tick % 280 == 0)
                    Record(new CaptureRecord(GameCapture.Now(), session, "StatfeedEvent", new JsonObject
                    {
                        ["EventName"] = "Save",
                        ["MainTarget"] = new JsonObject { ["PlayerSlot"] = settings.Player, ["TeamNum"] = 0 },
                    }, match, "casual"));
                if (tick > 0 && tick % 300 == 0)
                    Record(new CaptureRecord(GameCapture.Now(), session, "GoalScored", new JsonObject
                    {
                        ["Scorer"] = new JsonObject { ["PlayerSlot"] = settings.Player, ["TeamNum"] = 0 },
                        ["GoalSpeed"] = 104.4, ["GoalTime"] = 15
                    }, match, "casual"));
                await Task.Delay(50, token);
            }
        }
        finally
        {
            Record(new CaptureRecord(GameCapture.Now(), session, "MatchEnded", new JsonObject(), match, "casual"));
            Record(new CaptureRecord(GameCapture.Now(), session, "SessionEnded", new JsonObject(), null, null));
        }
    }

    private void Record(CaptureRecord record)
    {
        lock (_gate)
        {
            _pending.Add(record);
            if (_pending.Count >= 128) Flush(force: true);
        }
        Recorded?.Invoke(record);
    }

    private void Flush(bool force)
    {
        lock (_gate)
        {
            if (_pending.Count == 0 || !force && Environment.TickCount64 - _lastFlush < 240) return;
            _lastFlush = Environment.TickCount64;
            while (_pending.Count > 0)
            {
                var records = _pending.Take(128).ToArray();
                var batch = new SpoolBatch(Guid.NewGuid().ToString(), 1, _source, records);
                byte[] json = JsonSerializer.SerializeToUtf8Bytes(batch, Settings.Json);
                string final = Path.Combine(_scope, $"{DateTime.UtcNow.Ticks:D19}-{++_ordinal:D8}-{batch.Id}.batch");
                using (var stream = new FileStream(final + ".tmp", FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(json);
                    stream.Flush(flushToDisk: true);
                }
                File.Move(final + ".tmp", final);
                _pending.RemoveRange(0, records.Length);
            }
        }
    }

    private async Task Synchronize(CancellationToken token)
    {
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            BaseAddress = new Uri(settings.Server.TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromSeconds(6)
        };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", settings.Token);
        bool checkedVersion = false;
        long lastLive = -10000, lastMatches = -10000, lastPerformance = -60000;
        while (!token.IsCancellationRequested)
        {
            try
            {
                Flush(force: false);
                if (_simulateOffline) throw new InvalidOperationException("Simulierter Serverausfall.");
                if (!checkedVersion)
                {
                    var version = await Get(http, "api/version", token);
                    if (GameCapture.Integer(version, "version") != 1)
                        throw new InvalidOperationException("Client und Server benötigen kompatible Versionen.");
                    checkedVersion = true;
                }
                foreach (string file in BatchFiles().Take(5))
                {
                    if (await Upload(http, file, token)) Interlocked.Increment(ref _sent);
                }
                long now = Environment.TickCount64;
                if (now - lastLive > 650)
                {
                    if ((await Get(http, $"api/live?source={_source}", token))?["players"] is JsonArray live) Live?.Invoke(live);
                    lastLive = now;
                }
                if (now - lastMatches > 7500)
                {
                    if ((await Get(http, $"api/matches?source={_source}", token))?["matches"] is JsonArray matches) Matches?.Invoke(matches);
                    lastMatches = now;
                }
                if (Performance != null && now-lastPerformance>=60000)
                {
                    lastPerformance=now;
                    _=ReadPerformance(token);
                }
                _server = "Verbunden";
                _error = null;
                await Task.Delay(180, token);
            }
            catch (Exception ex) when (!token.IsCancellationRequested &&
                ex is IOException or HttpRequestException or JsonException or InvalidOperationException or OperationCanceledException)
            {
                checkedVersion = false;
                _server = ex switch
                {
                    HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } => "Token wird abgelehnt",
                    InvalidOperationException => ex.Message,
                    IOException => "Lokaler Puffer prüfen",
                    _ => "Server nicht erreichbar"
                };
                _error = "Ausstehende Aufzeichnungen werden erneut übertragen.";
                await Task.Delay(1300, token);
            }
        }
    }

    private async Task ReadPerformance(CancellationToken token)
    {
        try {
            using var api=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){
                BaseAddress=new Uri(settings.Server.TrimEnd('/')+"/"),Timeout=TimeSpan.FromSeconds(10)};
            api.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",settings.Token);
            if((await Get(api,$"api/performance?source={_source}",token))?["totals"] is JsonArray values)Performance?.Invoke(values);
        } catch(Exception e) when(e is HttpRequestException or JsonException or OperationCanceledException){}
    }
    private IEnumerable<string> BatchFiles() =>
        Directory.EnumerateFiles(_scope, "*.batch").OrderBy(Path.GetFileName, StringComparer.Ordinal);

    private static async Task<JsonObject?> Get(HttpClient http, string path, CancellationToken token)
    {
        using var response = await http.GetAsync(path, token);
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(token)) as JsonObject;
    }

    private static async Task<bool> Upload(HttpClient http, string file, CancellationToken token)
    {
        byte[] data = await File.ReadAllBytesAsync(file, token);
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true)) await gzip.WriteAsync(data, token);
        using var content = new ByteArrayContent(buffer.ToArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        content.Headers.ContentEncoding.Add("gzip");
        using var response = await http.PostAsync("api/batches", content, token);
        // Only isolate payload failures. A version conflict (409) can resolve after an update.
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge
            or HttpStatusCode.UnprocessableEntity)
        {
            File.Move(file, $"{file}.{(int)response.StatusCode}.rejected");
            return false;
        }
        response.EnsureSuccessStatusCode();
        using var batch = JsonDocument.Parse(data);
        var reply = JsonNode.Parse(await response.Content.ReadAsStringAsync(token)) as JsonObject;
        if (!GameCapture.Flag(reply, "committed") || GameCapture.Str(reply, "id") != batch.RootElement.GetProperty("id").GetString())
            throw new InvalidOperationException("Speicherbestätigung ist ungültig");
        File.Delete(file);
        return true;
    }

    private async Task Measure(CancellationToken token)
    {
        // Older versions wrote directly into the parent directory without destination metadata.
        var legacy = Path.GetDirectoryName(_scope)!;
        while (!token.IsCancellationRequested)
        {
            await Task.Delay(1000, token);
            long packets = Interlocked.Read(ref _packets);
            long pending=0,bytes=0;
            int rejected = 0;
            var error = _error;
            try {
                if (Directory.EnumerateFiles(legacy, "*.batch").Any())
                    error = $"Alte Upload-Pakete ohne Server- und Kontozuordnung bleiben lokal.\n{error}".TrimEnd();
                foreach (var file in new DirectoryInfo(_scope).EnumerateFiles("*.batch*"))
                {
                    if (file.Extension == ".rejected") rejected++;
                    else if (file.Extension == ".batch") { pending++; bytes += file.Length; }
                }
                if(new DriveInfo(Path.GetPathRoot(_scope)!).AvailableFreeSpace<1024L*1024*1024)
                    error = $"Weniger als 1 GiB lokaler Speicher frei.\n{error}".TrimEnd();
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                error = $"Puffergröße vorübergehend unbekannt.\n{error}".TrimEnd();
            }
            if (rejected > 0)
                error = $"Abgelehnte Upload-Pakete: {rejected}. Lokal aufbewahrt in {_scope} (*.rejected, HTTP-Code im Dateinamen).\n{error}".TrimEnd();
            Status?.Invoke(new ClientStatus(_local, _server, (int)(packets - _rate), pending,bytes,Interlocked.Read(ref _sent), error, simulation ? null : _capture.Decision));
            _rate = packets;
        }
    }
}
