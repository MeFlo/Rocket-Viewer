using System.Globalization;
using System.Text.Json.Nodes;

namespace RocketViewer;

internal sealed class LiveMatchState
{
    internal CaptureRecord? Snapshot { get; private set; }
    internal bool Active { get; private set; }
    internal bool Completed { get; private set; }
    internal bool IsFresh => Active && Snapshot is { } current &&
        DateTimeOffset.TryParse(current.At, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) &&
        Math.Abs((DateTimeOffset.UtcNow - at).TotalSeconds) < 12;

    internal void Update(CaptureRecord update)
    {
        bool sameMatch = Snapshot?.MatchGuid == update.MatchGuid;
        if (!sameMatch) Completed = false;
        Snapshot = sameMatch && Snapshot is not null
            ? update with { Data = Merge(update.Data, Snapshot.Data) } : update;
        Completed |= GameCapture.Flag(Snapshot.Data["Game"] as JsonObject, "bHasWinner");
        Active = !Completed;
    }

    internal void End(string? match, bool completed)
    {
        if (Snapshot?.MatchGuid != match || Snapshot is null) return;
        Active = false;
        Completed |= completed;
    }

    internal void SessionEnded() => Active = false;

    internal void Reset()
    {
        Snapshot = null;
        Active = false;
        Completed = false;
    }

    internal static bool? IsTeamGoal(int? team, bool blueGoal) => team switch { 0 => !blueGoal, 1 => blueGoal, _ => null };

    internal static string? TeamLabel(int? team) => team switch { 0 => "Team Blau", 1 => "Team Orange", _ => null };

    internal static bool SameMatch(string? first, string? second) =>
        !string.IsNullOrEmpty(first) && string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    internal static JsonObject? PreferCompleteScore(JsonObject? preferred, JsonObject? alternate) =>
        TeamScore(preferred, 0) is not null && TeamScore(preferred, 1) is not null ? preferred :
        TeamScore(alternate, 0) is not null && TeamScore(alternate, 1) is not null ? alternate :
        preferred ?? alternate;

    internal static JsonObject? FinalRecording(JsonArray? recordings)
    {
        var ended = recordings?.OfType<JsonObject>().Where(item => item["ended"] is not null).ToArray();
        return ended?.OrderByDescending(item => item["state"] is JsonObject state &&
            TeamScore(state, 0) is not null && TeamScore(state, 1) is not null)
            .ThenByDescending(item => GameCapture.Str(item, "ended"), StringComparer.Ordinal).FirstOrDefault();
    }

    internal static int? TeamScore(JsonObject? state, int teamNumber)
    {
        var teams = (state?["Game"] as JsonObject)?["Teams"] as JsonArray;
        var team = teams?.OfType<JsonObject>().FirstOrDefault(entry => GameCapture.Integer(entry, "TeamNum") == teamNumber);
        return GameCapture.Integer(team, "Score");
    }

    private static JsonObject Merge(JsonObject current, JsonObject previous)
    {
        if (TeamScore(current, 0) is not null && TeamScore(current, 1) is not null) return current;
        if (previous["Game"] is not JsonObject oldGame || oldGame["Teams"] is not JsonArray oldTeams) return current;
        var result = (JsonObject)current.DeepClone();
        if (result["Game"] is not JsonObject)
            result["Game"] = new JsonObject();
        var game = (JsonObject)result["Game"]!;
        var currentTeams = game["Teams"] as JsonArray;
        var merged = new JsonArray();
        for (int team = 0; team < 2; team++)
        {
            var fresh = currentTeams?.OfType<JsonObject>().FirstOrDefault(entry => GameCapture.Integer(entry, "TeamNum") == team);
            var last = oldTeams.OfType<JsonObject>().FirstOrDefault(entry => GameCapture.Integer(entry, "TeamNum") == team);
            if (GameCapture.Integer(fresh, "Score") is not null) merged.Add(fresh!.DeepClone());
            else if (last is not null) merged.Add(last.DeepClone());
        }
        game["Teams"] = merged;
        return result;
    }
}
