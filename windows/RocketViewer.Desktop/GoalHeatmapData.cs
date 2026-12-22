using System.Text.Json.Nodes;
namespace RocketViewer;

internal sealed record GoalSample(DateTimeOffset At, JsonObject Data);

internal static class GoalHeatmapData
{
    internal static IReadOnlyList<(int Column, int Row, bool BlueGoal)> Project(IEnumerable<GoalSample> events) =>
        Points(events).Select(point => (Math.Clamp((int)(point.X * 3), 0, 2), Math.Clamp((int)(point.Y * 3), 0, 2), point.BlueGoal)).ToArray();

    internal static IReadOnlyList<(double X, double Y, bool BlueGoal)> Points(IEnumerable<GoalSample> events)
        => ConfirmedGoals(events).Select(p => (p.X, p.Y, p.BlueGoal)).ToArray();

    internal record Hit(double X, double Y, bool BlueGoal, DateTimeOffset At, string? Slot, double? Speed);

    internal static IReadOnlyList<Hit> ConfirmedGoals(IEnumerable<GoalSample> events)
    {
        var goals = events.OrderBy(sample => sample.At).ToArray();
        var result = new List<Hit>();
        GoalSample? previous = null;
        for (int i = 0; i < goals.Length; i++)
        {
            var sample = goals[i];
            if (!LiveEventFeed.IsGoal(sample.Data)) continue;
            double? speed = LiveEventFeed.GoalSpeedKmh(sample.Data);
            if (previous is not null && speed == LiveEventFeed.GoalSpeedKmh(previous.Data) &&
                (sample.At - previous.At).TotalMilliseconds < 1200) continue;
            previous = sample;

            var touch = Read(sample.Data["BallLastTouch"], "Speed");
            JsonObject? impact = null;
            // Some real API packets deliver the updated goal position in the later empty replay packet.
            if (touch is > 0)
            {
                for (int j = i + 1; j < goals.Length && (goals[j].At - sample.At).TotalSeconds <= 20; j++)
                {
                    if (LiveEventFeed.IsGoal(goals[j].Data))
                    {
                        if ((goals[j].At - sample.At).TotalMilliseconds < 1200 &&
                            speed == LiveEventFeed.GoalSpeedKmh(goals[j].Data)) continue;
                        break;
                    }
                    impact = ConfirmedImpact(sample.Data, goals[j].Data, goals[j].At - sample.At);
                    if (impact is not null) break;
                }
            }
            if (Position(impact) is { } point)
                result.Add(new(Math.Clamp((point.X - 30) / 200, 0, 1), Math.Clamp((point.Y - 38) / 72, 0, 1),
                    Read(impact, "Y") < 0, sample.At, GameCapture.Str(sample.Data["Scorer"] as JsonObject, "PlayerSlot"), speed));
        }
        return result;
    }

    internal static JsonObject? ProvisionalImpact(JsonObject goal, JsonObject? previousReported, JsonObject? previousConfirmed)
    {
        if (goal["ImpactLocation"] is not JsonObject impact || Position(impact) is null ||
            SameImpact(impact, previousReported) || SameImpact(impact, previousConfirmed)) return null;
        int? scorer = GameCapture.Integer(goal["Scorer"] as JsonObject, "TeamNum");
        double? end = Read(impact, "Y");
        return (scorer == 0 && end < 0 || scorer == 1 && end > 0) ? null : impact;
    }

    private static bool SameImpact(JsonObject first, JsonObject? second) =>
        second is not null && new[] { "X", "Y", "Z" }.All(key =>
            Read(first, key) is double a && Read(second, key) is double b && Math.Abs(a - b) < 1);

    internal static JsonObject? ConfirmedImpact(JsonObject goal, JsonObject update, TimeSpan delay)
    {
        if (delay.TotalSeconds is < 0 or > 20 || LiveEventFeed.IsGoal(update) ||
            Read(goal["BallLastTouch"], "Speed") is not double first || first <= 0 ||
            Read(update["BallLastTouch"], "Speed") is not double second || Math.Abs(first - second) >= .05 ||
            update["ImpactLocation"] is not JsonObject impact || Position(impact) is null)
            return null;
        int? scorer = GameCapture.Integer(goal["Scorer"] as JsonObject, "TeamNum");
        double? end = Read(impact, "Y");
        if (scorer == 0 && end < 0 || scorer == 1 && end > 0) return null;
        return impact;
    }

    internal static JsonObject? ShotContact(CaptureRecord goal, CaptureRecord? hit)
    {
        if (hit is null || !LiveMatchState.SameMatch(hit.MatchGuid, goal.MatchGuid) ||
            !DateTimeOffset.TryParse(goal.At, out var end) || !DateTimeOffset.TryParse(hit.At, out var start) ||
            (end - start).TotalSeconds is < 0 or > 8 ||
            hit.Data["Players"] is not JsonArray { Count: 1 } players ||
            GameCapture.Integer(goal.Data["Scorer"] as JsonObject, "Participant") is not int scorer ||
            scorer != GameCapture.Integer(players[0] as JsonObject, "Participant") ||
            scorer != GameCapture.Integer(goal.Data["BallLastTouch"]?["Player"] as JsonObject, "Participant") ||
            Read(hit.Data["Ball"], "PostHitSpeed") is not double contactSpeed ||
            Read(goal.Data["BallLastTouch"], "Speed") is not double goalContactSpeed ||
            contactSpeed <= 0 || Math.Abs(contactSpeed - goalContactSpeed) >= .2)
            return null;
        return hit.Data["Ball"]?["Location"] as JsonObject;
    }

    private static (double X, double Y)? Position(JsonNode? position) =>
        Read(position, "X") is double x && Read(position, "Y") is double y && Read(position, "Z") is double z
        ? GoalFrontProjection.Position(x, y, z) : null;

    private static double? Read(JsonNode? node, string key) =>
        node?[key] is JsonValue value && value.TryGetValue<double>(out double number) && double.IsFinite(number) ? number : null;
}
