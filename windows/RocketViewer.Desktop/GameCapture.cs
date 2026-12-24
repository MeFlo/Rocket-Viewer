using System.Diagnostics;
using System.Globalization;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace RocketViewer;

internal sealed record CaptureRecord(string At, string SessionId, string Event, JsonObject Data,
    string? MatchGuid = null, string? MatchType = null, [property: JsonIgnore] int? OpponentRun = null,
    [property: JsonIgnore] string? OwnDisplayName = null, [property: JsonIgnore] string? LocalDemolisherName = null,
    [property: JsonIgnore] string? LocalActorName = null, [property: JsonIgnore] string? LocalAssistName = null,
    [property: JsonIgnore] Encounter[]? Encounters = null)
{
    [JsonIgnore] internal long? KickoffAt { get; init; }
}

internal sealed class GameCapture(Settings settings)
{
    private (string Session, string Match, long At)? _earlyKickoff;
    private string? _demolishedMatch;
    private long _demoUntil;
    private readonly Dictionary<string, string> _qualified = new();
    private readonly Dictionary<string, Dictionary<string, int>> _participants = new();
    private readonly HashSet<string> _replays = new();
    private readonly Dictionary<string, List<SlotAlias>> _slots = new();
    private sealed record SlotAlias(string Slot, string? Name, int? Shortcut, int? Team);
    private readonly OpponentSeries _series = new();
    internal string Decision { get; private set; } = "Warte auf einen bestätigten Matchzustand.";
    private static readonly HashSet<string> Lifecycle = new(StringComparer.Ordinal)
    {
        "CountdownBegin", "GoalReplayEnd", "GoalReplayStart", "GoalReplayWillEnd", "MatchCreated",
        "MatchDestroyed", "MatchEnded", "MatchInitialized", "MatchPaused", "MatchUnpaused", "PodiumStart", "RoundStarted"
    };
    private static readonly Regex MatchId = new(@"^(?:[a-z0-9]{32}|[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12})$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Asset = new(@"^[a-z0-9_.-]{1,100}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private string? _practice, _practiceSession;
    internal CaptureRecord? Parse(JsonObject packet, string session)
    {
        string? kind = Str(packet, "Event");
        var data = packet["Data"] as JsonObject;
        if (kind is null || data is null) return null;
        string? match = Str(data,"MatchGuid");
        if (string.IsNullOrEmpty(match) || match == new string('0',32) || match == Guid.Empty.ToString())
        {
            if (_practiceSession != session || kind == "MatchCreated") _practice = null;
            _practiceSession = session;
            if (kind == "UpdateState")
            {
                if (Integer(data["Game"] as JsonObject,"PlaylistId") is not int id || id==6 ||
                    !settings.VerifiedPlaylists.TryGetValue(id,out var categoryName) ||
                    categoryName is not ("training" or "freeplay"))
                { _practice = null; return null; }
                _practice ??= Guid.NewGuid().ToString();
            }
            if (_practice is null) return null;
            match = _practice;
            if (kind == "MatchDestroyed") _practice = null;
        }
        else _practice = null;
        if (!MatchId.IsMatch(match)) return null;
        match = match.ToLowerInvariant();
        if (kind == "ReplayCreated")
        {
            _qualified.Remove(match);
            _series.Interrupt(match);
            if (_replays.Count >= 12) _replays.Remove(_replays.First());
            _replays.Add(match);
            return null;
        }
        if (_replays.Contains(match))
        {
            if (kind == "MatchDestroyed") _replays.Remove(match);
            return null;
        }

        int? opponentRun = null;
        string? ownDisplayName = null;
        if (kind == "UpdateState")
        {
            var game = data["Game"] as JsonObject;
            var players = data["Players"] as JsonArray;
            var own = players?.OfType<JsonObject>().FirstOrDefault(p => Str(p, "PrimaryId") == settings.OwnAccount);
            int? playlist = Integer(game, "PlaylistId");
            int? ownTeam = Integer(own, "TeamNum");
            bool spectator = Flag(game, "bHasTarget") || players?.OfType<JsonObject>().Any(
                player => new[] { "Speed", "Boost", "bHasCar", "bOnGround", "bOnWall", "bSupersonic" }.Any(player.ContainsKey)) == true;
            bool knownMatch = _qualified.ContainsKey(match);
            if (playlist is null || playlist == 6 || !settings.VerifiedPlaylists.TryGetValue(playlist.Value, out string? type) ||
                type is not ("ranked" or "casual" or "turnier" or "training" or "freeplay"))
            {
                Decision = playlist.HasValue ? $"Playlist {playlist}: nicht zur Aufnahme freigegeben." : "Warte auf eine Playlist-ID.";
                if (playlist.HasValue) { _qualified.Remove(match); _series.Interrupt(match); }
                return null;
            }
            if (players?.OfType<JsonObject>().Any(p => p != own) == true &&
                players.OfType<JsonObject>().Where(p=>p!=own).All(p=>Flag(p,"bBot")) && !knownMatch &&
                type is not ("training" or "freeplay")) return null;
            if (own is null || ownTeam is not (0 or 1))
            {
                _qualified.Remove(match);
                Decision = $"Playlist {playlist}: eigenes Konto ist keinem Team zugeordnet.";
                return null;
            }
            if (spectator && !IsOwnTarget(game?["Target"] as JsonObject, own) && !(knownMatch && Flag(game, "bReplay")))
            {
                // Ignore the camera packet while the verified player has no car.
                if (knownMatch && match == _demolishedMatch && Environment.TickCount64 <= _demoUntil)
                    return null;
                _qualified.Remove(match);
                Decision = $"Playlist {playlist}: warte auf eigenes Fahrzeug als Kameraziel.";
                return null;
            }
            Decision = $"Playlist {playlist}: Aufnahme aktiv ({type}).";
            ownDisplayName = Settings.DisplayName(Str(own, "Name"));
            if (_qualified.Count >= 12 && !_qualified.ContainsKey(match))
            {
                string oldest = _qualified.Keys.First();
                _qualified.Remove(oldest);
                _participants.Remove(oldest);
                _slots.Remove(oldest);
            }
            _qualified[match] = type;
            _slots[match] = ResolveSlots(players);
            if (type is not ("training" or "freeplay")) opponentRun = _series.Observe(match, playlist.Value, ownTeam.Value, players);
            if (Flag(game, "bHasWinner")) _series.Complete(match);
        }

        // CountdownBegin can precede the first state confirming our participation.
        if (kind is "RoundStarted" or "MatchDestroyed" or "MatchEnded" or "MatchPaused" or "GoalScored")
            _earlyKickoff = null;
        if (!_qualified.TryGetValue(match, out var category))
        {
            if (kind == "CountdownBegin") _earlyKickoff = (session, match, Environment.TickCount64);
            return null;
        }
        long? kickoff = kind == "CountdownBegin" ? Environment.TickCount64 : null;
        if (kind == "UpdateState" && _earlyKickoff is { } pending)
        {
            if (pending.Match == match && pending.Session == session && Environment.TickCount64 - pending.At < 3000)
                kickoff = pending.At;
            _earlyKickoff = null;
        }
        JsonObject? clean = Clean(kind, data, match);
        if (kind == "MatchEnded") _series.Complete(match);
        if (kind == "MatchDestroyed")
        {
            _qualified.Remove(match);
            _participants.Remove(match);
            _slots.Remove(match);
            _series.Interrupt(match);
        }
        if (kind == "StatfeedEvent" && IsDemolition(Str(data, "EventName")) &&
            Str(clean?["SecondaryTarget"] as JsonObject, "PlayerSlot") == settings.Player)
        {
            _demolishedMatch = match;
            _demoUntil = Environment.TickCount64 + 5000;
        }
        if (kind is "MatchDestroyed" or "MatchEnded" or "RoundStarted") _demolishedMatch = null;
        string? localDemolisher = kind == "StatfeedEvent" && IsDemolition(Str(data, "EventName")) &&
            Str(clean?["SecondaryTarget"] as JsonObject, "PlayerSlot") == settings.Player
            ? Settings.DisplayName(Str(data["MainTarget"] as JsonObject, "Name")) : null;
        return clean is null ? null : new CaptureRecord(Now(), session, kind, clean, match, category, opponentRun,
            ownDisplayName, localDemolisher,
            Settings.DisplayName(Str(data[kind == "GoalScored" ? "Scorer" : "MainTarget"] as JsonObject, "Name")),
            kind == "GoalScored" ? Settings.DisplayName(Str(data["Assister"] as JsonObject, "Name")) : null,
            kind=="UpdateState" && category is not ("training" or "freeplay") ? _series.Current : null)
            { KickoffAt = kickoff };
    }

    internal void ResetSeries()
    {
        _earlyKickoff = null;
        _practice=null;
        _series.Reset();
        _qualified.Clear();
        _demolishedMatch=null;
        _participants.Clear();
        _slots.Clear();
        _replays.Clear();
        Decision = "Warte auf einen bestätigten Matchzustand.";
    }

    private JsonObject? Clean(string kind, JsonObject source, string match)
    {
        JsonObject result = kind switch
        {
            "UpdateState" => new()
            {
                ["Players"] = Array(source["Players"], item => Player(item, match, true)),
                ["Game"] = CleanGame(source["Game"] as JsonObject, match)
            },
            "GoalScored" => WithBallTouch(source, match, "GoalTime GoalSpeed", "ImpactLocation", "Scorer", "Assister"),
            "CrossbarHit" => WithBallTouch(source, match, "BallSpeed ImpactForce", "BallLocation"),
            "BallHit" => new()
            {
                ["Players"] = Array(source["Players"], item => Player(item, match)),
                ["Ball"] = Values(source["Ball"] as JsonObject, "PreHitSpeed PostHitSpeed",
                    extra: ("Location", Values((source["Ball"] as JsonObject)?["Location"] as JsonObject, "X Y Z")))
            },
            "ClockUpdatedSeconds" => Values(source, "TimeSeconds", "bOvertime"),
            "MatchEnded" => Values(source, "WinnerTeamNum"),
            "PlayerJoined" or "PlayerLeft" => Player(source, match),
            "StatfeedEvent" => Values(source, text: "EventName",
                extra: ("MainTarget", Player(source["MainTarget"] as JsonObject, match))),
            _ => new()
        };
        if (kind == "StatfeedEvent" && source["SecondaryTarget"] is JsonObject second)
            result["SecondaryTarget"] = Player(second, match);
        return result.Count > 0 || Lifecycle.Contains(kind) ? result : null;
    }

    private JsonObject CleanGame(JsonObject? game, string match)
    {
        var result = Values(game, "PlaylistId TimeSeconds Frame Elapsed", "bOvertime bReplay bHasWinner bHasTarget", "Arena");
        if (Str(game, "Winner") is "Blue" or "Orange" or "") result["Winner"] = Str(game, "Winner");
        if (game?["Ball"] is JsonObject ball) result["Ball"] = Values(ball, "Speed TeamNum");
        if (game?["Target"] is JsonObject target) result["Target"] = Player(target, match);
        if (game?["Teams"] is JsonArray teams) result["Teams"] = Array(teams, team =>
        {
            var entry = Values(team, "TeamNum Score");
            if (Str(team, "Name") is "Blue" or "Orange") entry["Name"] = Str(team, "Name");
            return entry;
        });
        return result;
    }

    private List<SlotAlias> ResolveSlots(JsonArray? players)
    {
        var roster = (players ?? new JsonArray()).OfType<JsonObject>().ToArray();
        return roster.Where(p => Str(p, "PrimaryId") is not null).Select(p =>
        {
            string? slot = Settings.Slots.FirstOrDefault(name => settings.Accounts.GetValueOrDefault(name) == Str(p, "PrimaryId"));
            int? shortcut = Integer(p, "Shortcut");
            string? name = Str(p, "Name");
            int? team = Integer(p, "TeamNum");
            bool uniqueName = !string.IsNullOrEmpty(name) &&
                roster.Count(other => Str(other, "Name") == name && Integer(other, "TeamNum") == team) == 1;
            bool uniqueShortcut = shortcut is > 0 &&
                roster.Count(other => Integer(other, "Shortcut") == shortcut && Integer(other, "TeamNum") == team) == 1;
            return slot is null ? null : new SlotAlias(slot, uniqueName ? name : null, uniqueShortcut ? shortcut : null, team);
        }).OfType<SlotAlias>().ToList();
    }

    private JsonObject Player(JsonObject? raw, string match, bool stats = false)
    {
        var result = Values(raw, stats ? "Shortcut TeamNum Score Goals Shots Assists Saves Touches CarTouches Demos" : "Shortcut TeamNum", stats ? "bBot" : "");
        string? id = Str(raw, "PrimaryId");
        string? name = Str(raw, "Name") ?? Str(raw, "PlayerName");
        if (Settings.DisplayName(name) is string displayName) result["DisplayName"] = displayName;
        string? slot = id is null ? null : Settings.Slots.FirstOrDefault(key => settings.Accounts.GetValueOrDefault(key) == id);
        if (id is null && _slots.TryGetValue(match, out var aliases))
        {
            int? shortcut = Integer(raw, "Shortcut");
            int? team = Integer(raw, "TeamNum");
            slot = aliases.FirstOrDefault(alias => alias.Team == team &&
                (shortcut is > 0 && alias.Shortcut is not null ? alias.Shortcut == shortcut : name is not null && alias.Name == name))?.Slot;
        }
        if (slot is not null) result["PlayerSlot"] = slot;
        if (!_participants.TryGetValue(match, out var known)) _participants[match] = known = new(StringComparer.Ordinal);
        string? key = id ?? name;
        if (!string.IsNullOrEmpty(key))
        {
            if (!known.TryGetValue(key, out int number) && known.Count < 120) known[key] = number = known.Count + 1;
            if (number > 0)
            {
                result["Participant"] = number;
                if (id is not null && !string.IsNullOrEmpty(name) && known.Count < 120) known.TryAdd(name, number);
            }
        }
        if (stats && raw?["Attacker"] is JsonObject attacker) result["Attacker"] = Player(attacker, match);
        if (stats && raw?["Loadout"] is JsonArray loadout)
            result["Loadout"] = new JsonArray(loadout.Take(64).OfType<JsonValue>()
                .Where(item => item.TryGetValue<string>(out string? itemName) && Asset.IsMatch(itemName))
                .Select(item => item.DeepClone()).ToArray());
        return result;
    }

    private JsonObject WithBallTouch(JsonObject source, string match, string numbers, string position, params string[] players)
    {
        var result = Values(source, numbers);
        if (source[position] is JsonObject vector) result[position] = Values(vector, "X Y Z");
        if (source["BallLastTouch"] is JsonObject touch)
            result["BallLastTouch"] = Values(touch, "Speed", extra: ("Player", Player(touch["Player"] as JsonObject, match)));
        foreach (string key in players)
            if (source[key] is JsonObject player) result[key] = Player(player, match);
        return result;
    }

    private static JsonArray Array(JsonNode? raw, Func<JsonObject, JsonObject> clean) =>
        new((raw as JsonArray ?? new JsonArray()).Take(64).OfType<JsonObject>().Select(clean).ToArray());

    private static JsonObject Values(JsonObject? raw, string numbers = "", string flags = "", string text = "",
        (string Key, JsonObject Value)? extra = null)
    {
        var result = new JsonObject();
        foreach (string key in numbers.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (Number(raw, key) is double value) result[key] = value;
        foreach (string key in flags.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (raw?[key] is JsonValue b && b.TryGetValue<bool>(out bool value)) result[key] = value;
        foreach (string key in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (Str(raw, key) is string value && Asset.IsMatch(value)) result[key] = value;
        if (extra is { } field) result[field.Key] = field.Value;
        return result;
    }

    private static bool IsOwnTarget(JsonObject? target, JsonObject own)
    {
        if (target is null || Integer(target, "TeamNum") != Integer(own, "TeamNum")) return false;
        int? self = Integer(own, "Shortcut");
        int? focus = Integer(target, "Shortcut");
        if (self > 0 && focus > 0) return self == focus;
        return Str(own, "Name") is string name && name.Length > 0 && Str(target, "Name") == name;
    }

    internal static async Task<JsonObject?> Receive(ClientWebSocket socket, CancellationToken token)
    {
        var buffer = new byte[16384];
        using var stream = new MemoryStream();
        ValueWebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer.AsMemory(), token);
            if (result.MessageType == WebSocketMessageType.Close) return null;
            if (stream.Length + result.Count > 131072) throw new InvalidDataException("Stats-API-Paket zu groß.");
            stream.Write(buffer, 0, result.Count);
        } while (!result.EndOfMessage);
        if (result.MessageType != WebSocketMessageType.Text) return new JsonObject();
        try
        {
            var packet = JsonNode.Parse(stream.GetBuffer().AsSpan(0, (int)stream.Length)) as JsonObject;
            if (Str(packet, "Data") is string encoded && packet is not null) packet["Data"] = JsonNode.Parse(encoded);
            return packet ?? new JsonObject();
        }
        catch (JsonException) { return new JsonObject(); }
    }

    internal static bool IsDemolition(string? name) => name?.ToLowerInvariant() is "demolish" or "demolition";

    internal static string? Str(JsonObject? obj, string key) =>
        obj?[key] is JsonValue value && value.TryGetValue<string>(out string? text) ? text : null;
    internal static int? Integer(JsonObject? obj, string key)
    {
        double? value = Number(obj, key);
        return value is double number && number >= int.MinValue && number <= int.MaxValue &&
            number == Math.Truncate(number) ? (int)number : null;
    }
    internal static double? Number(JsonObject? obj, string key)
    {
        if (obj?[key] is not JsonValue data || data.GetValueKind() != JsonValueKind.Number) return null;
        if (data.TryGetValue<double>(out double floating) && double.IsFinite(floating)) return floating;
        if (data.TryGetValue<int>(out int integer)) return integer;
        if (data.TryGetValue<long>(out long longInteger)) return longInteger;
        if (data.TryGetValue<float>(out float single) && float.IsFinite(single)) return single;
        if (data.TryGetValue<decimal>(out decimal money)) return (double)money;
        return null;
    }
    internal static bool Flag(JsonObject? obj, string key) =>
        obj?[key] is JsonValue value && value.TryGetValue<bool>(out bool flag) && flag;
    internal static string Now() => DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    internal static DateTime? ProcessStarted()
    {
        var instances = Process.GetProcessesByName("RocketLeague");
        try
        {
            foreach (Process instance in instances)
            {
                try { return instance.StartTime.ToUniversalTime(); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
            return null;
        }
        finally { foreach (Process instance in instances) instance.Dispose(); }
    }
}
