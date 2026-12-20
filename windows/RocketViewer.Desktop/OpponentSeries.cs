using System.Text.Json.Nodes;

namespace RocketViewer;

internal sealed class OpponentSeries
{
    private string? _match;
    private HashSet<string>? _current;
    private HashSet<string>? _previous;
    private int _previousLength;
    private bool _finished;

    internal int? Observe(string match, int playlist, int team, JsonArray? players)
    {
        if (_match != match)
        {
            if (!_finished) Reset();
            _match = match;
            _current = null;
            _finished = false;
        }
        if (_finished) return Length();
        int size = playlist switch { 1 or 10 => 1, 2 or 11 => 2, 3 or 13 => 3, _ => 0 };
        var opponents = players?.OfType<JsonObject>()
            .Where(player => GameCapture.Integer(player, "TeamNum") == 1 - team)
            .Select(player => GameCapture.Str(player, "PrimaryId"))
            .ToArray();
        _current = size > 0 && opponents?.Length == size && opponents.All(IsPlayerAccount)
            ? new HashSet<string>(opponents.Select(id => id!), StringComparer.OrdinalIgnoreCase) : null;
        if (_current?.Count != size) _current = null;
        return Length();
    }

    private static bool IsPlayerAccount(string? id)
    {
        if (id is null) return false;
        string[] fields = id.Split('|');
        return fields.Length == 3 && fields[0].ToUpperInvariant() is
            ("EPIC" or "STEAM" or "PSN" or "PS4" or "PS5" or "XBOX" or "XBOXONE" or "SWITCH" or "NINTENDO") &&
            fields[1].Length > 0 && fields[1] != "0" && int.TryParse(fields[2], out _);
    }

    internal void Complete(string match)
    {
        if (match != _match || _finished) return;
        _previousLength = Length() ?? 0;
        _previous = _current;
        _finished = true;
    }

    internal void Interrupt(string match)
    {
        if (match != _match || !_finished) Reset();
    }

    internal void Reset()
    {
        _match = null;
        _current = null;
        _previous = null;
        _previousLength = 0;
        _finished = false;
    }

    private int? Length() => _current is null ? null :
        _finished ? _previousLength : _previous?.SetEquals(_current) == true ? _previousLength + 1 : 1;
}
