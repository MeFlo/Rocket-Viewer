namespace RocketViewer;

internal sealed class GoalNoticeTiming
{
    private bool _sawReplay;
    private int? _clock;
    internal string? Match { get; private set; }
    internal DateTimeOffset Started { get; private set; }

    internal void Start(string? match, DateTimeOffset at, int? clock, bool replay)
    {
        Match = match;
        Started = at;
        _clock = clock;
        _sawReplay = replay;
    }

    internal bool ShouldHide(string? match, string kind, DateTimeOffset at, bool? replay, int? clock)
    {
        if (Match is null || at < Started) return false;
        if (!LiveMatchState.SameMatch(Match, match)) return kind == "UpdateState" && match is not null;
        if (kind is "GoalReplayEnd" or "RoundStarted" or "MatchEnded" or "MatchDestroyed") return true;
        if (kind == "GoalReplayStart" || replay == true)
        {
            _sawReplay = true;
            return false;
        }
        if (_sawReplay && replay == false) return true;
        if (clock is not int seconds) return false;
        if (_clock is null) _clock = seconds;
        return seconds != _clock && (_sawReplay || (at - Started).TotalSeconds >= 1.5);
    }
}
