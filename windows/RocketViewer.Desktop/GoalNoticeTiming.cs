namespace RocketViewer;

internal sealed class GoalNoticeTiming
{
    private bool _sawReplay;
    private bool _explicitReplay;
    private DateTimeOffset? _inactiveSince;
    private DateTimeOffset _latest;
    private int? _clock;
    internal string? Match { get; private set; }
    internal DateTimeOffset Started { get; private set; }

    internal void Start(string? match, DateTimeOffset at, int? clock, bool replay)
    {
        Match = match;
        Started = at;
        _clock = clock;
        _sawReplay = replay;
        _explicitReplay = false;
        _inactiveSince = null;
        _latest = at;
    }

    internal bool ShouldHide(string? match, string kind, DateTimeOffset at, bool? replay, int? clock)
    {
        if (Match is null || at < Started) return false;
        if (!LiveMatchState.SameMatch(Match, match)) return kind == "UpdateState" && match is not null;
        if (kind is "GoalReplayEnd" or "CountdownBegin" or "RoundStarted" or "MatchEnded" or "MatchDestroyed") return true;
        // Explicit replay events take precedence over clock ticks and transient state flags.
        if (kind is "GoalReplayStart" or "GoalReplayWillEnd") _explicitReplay = true;
        if (_explicitReplay || at < _latest) return false;
        _latest = at;
        if (replay == true)
        {
            _sawReplay = true;
            _inactiveSince = null;
            return false;
        }
        // Partner snapshots may be the only replay signal. Require sustained inactivity.
        if (_sawReplay)
        {
            if (kind != "UpdateState" || replay != false) return false;
            _inactiveSince ??= at;
            return at - _inactiveSince.Value >= TimeSpan.FromSeconds(1);
        }
        if (clock is not int seconds) return false;
        if (_clock is null || (at - Started).TotalSeconds < 1.5) _clock = seconds;
        return seconds != _clock;
    }
}
