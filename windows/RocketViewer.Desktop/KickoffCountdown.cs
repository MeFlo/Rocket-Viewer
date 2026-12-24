namespace RocketViewer;

internal sealed class KickoffCountdown
{
    private string? match;
    private bool used;
    private long? start;

    internal void Observe(CaptureRecord record, long now)
    {
        if (record.Event is "SessionEnded" or "CaptureGapStarted")
        {
            start = null;
            return;
        }
        if (record.MatchGuid is not string id || record.MatchType is "training" or "freeplay") return;
        if (id != match)
        {
            if (record.Event is not ("UpdateState" or "CountdownBegin")) return;
            match = id;
            used = false;
            start = null;
        }
        if (!used && (record.Event == "CountdownBegin" || record.KickoffAt.HasValue))
        {
            used = true;
            start = record.KickoffAt ?? now;
        }
        if (record.Event is "RoundStarted" or "BallHit")
        {
            used = true;
            if (start is long at && now - at < 3000) start = now - 3000;
        }
        if (record.Event == "UpdateState")
        {
            var game = record.Data["Game"] as System.Text.Json.Nodes.JsonObject;
            if (!GameCapture.Flag(game,"bOvertime") && !GameCapture.Flag(game,"bReplay") &&
                !GameCapture.Flag(game,"bHasWinner") &&
                LiveMatchState.TeamScore(record.Data,0) is not > 0 &&
                LiveMatchState.TeamScore(record.Data,1) is not > 0) return;
        }
        else if (record.Event is not ("GoalScored" or "MatchEnded" or "MatchDestroyed" or "MatchPaused" or "GoalReplayStart")) return;
        used = true;
        start = null;
    }

    internal int? Step(long now)
    {
        if (start is not long at) return null;
        long elapsed = now - at;
        if (elapsed < 3800) return 3 - (int)(elapsed / 1000);
        start = null;
        return null;
    }
}
