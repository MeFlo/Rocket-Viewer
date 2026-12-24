namespace RocketViewer;

internal sealed record ArenaRow(string Arena, int Games, int Wins)
{
    public double WinRate => 100d * Wins / Games;
    public string Name => (Arena.EndsWith("_P", StringComparison.OrdinalIgnoreCase) ? Arena[..^2] : Arena).Replace('_', ' ');
    public string Record => $"{Wins} S · {Games - Wins} N";
    public string Rate => $"{WinRate:0.#} %";
}

internal sealed class ArenaInsights
{
    internal const int Minimum = 5;
    internal ArenaRow[] Rows { get; }
    internal ArenaRow[] Best { get; } = [];
    internal ArenaRow[] Worst { get; } = [];
    internal int Games => Rows.Sum(row => row.Games);
    internal int Wins => Rows.Sum(row => row.Wins);

    internal ArenaInsights(IEnumerable<CoachingMatch> games, string slot)
    {
        Rows = games.Where(g => g.Slot == slot && g.Result is "Sieg" or "Niederlage"
                && !string.IsNullOrWhiteSpace(g.Arena) && g.Arena.Trim() is not ("-" or "–" or "?"))
            .DistinctBy(g => g.Id)
            .GroupBy(g => g.Arena!.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => new ArenaRow(g.Key, g.Count(), g.Count(x => x.Result == "Sieg")))
            .OrderByDescending(row => row.WinRate).ThenByDescending(row => row.Games).ThenBy(row => row.Name)
            .ToArray();
        var ranked = Rows.Where(row => row.Games >= Minimum).ToArray();
        if (ranked.Length < 2 || ranked[0].WinRate == ranked[^1].WinRate) return;
        Best = ranked.Where(row => row.WinRate == ranked[0].WinRate).ToArray();
        Worst = ranked.Where(row => row.WinRate == ranked[^1].WinRate).ToArray();
    }
}

// Keep the recommendation local so it also works while uploads are queued.
internal sealed class BreakAdvisor
{
    internal const int Threshold = 3;
    private readonly HashSet<string> _finished = new(StringComparer.OrdinalIgnoreCase);
    private string? _session;
    private DateTimeOffset _previous;
    private int _losses;

    internal bool Finish(string session, string match, DateTimeOffset at, int? team, int? winner)
    {
        if (_session != session)
        {
            _session = session;
            _finished.Clear();
            _losses = 0;
        }
        if (!_finished.Add(match)) return false;
        if (at - _previous > TimeSpan.FromMinutes(30) || at < _previous) _losses = 0;
        _previous = at;
        _losses = team is 0 or 1 && winner is 0 or 1 && team != winner ? _losses + 1 : 0;
        return _losses == Threshold;
    }
}
