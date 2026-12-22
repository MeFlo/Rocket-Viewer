using System.Text.Json.Nodes;

namespace RocketViewer;

internal sealed record Encounter(string Name, int? Run, int? Total)
{
    public string Summary => Run is null ? "nicht zugeordnet" : $"{Run} in Folge · {Total} in Session";
}

internal sealed class OpponentSeries
{
    private readonly Dictionary<string, int> _matches = new();
    private readonly Dictionary<string, HashSet<int>> _visits = new(StringComparer.OrdinalIgnoreCase);
    private string? _match;
    private bool _finished;
    private string? _roster;
    internal Encounter[] Current { get; private set; } = [];

    internal int? Observe(string match, int playlist, int team, JsonArray? players)
    {
        if (_match != match)
        {
            _match = match;
            _matches.TryAdd(match, _matches.Count);
            _roster = null;
            _finished = false;
            Current = [];
        }
        if (_finished) return Current.FirstOrDefault()?.Run;
        var opponents = players?.OfType<JsonObject>()
            .Where(p => GameCapture.Integer(p,"TeamNum")==1-team)
            .Select(p => (Id: GameCapture.Flag(p,"bBot") ? null : GameCapture.Str(p,"PrimaryId"),
                Name: Settings.DisplayName(GameCapture.Str(p,"Name")) ?? "Unbekannt"))
            .OrderBy(p=>p.Id,StringComparer.OrdinalIgnoreCase).ToArray() ?? [];
        if (opponents.Length == 0) return null;
        string roster = playlist + ":" + string.Concat(opponents.Select(p=>$"{p.Id?.Length}:{p.Id}{p.Name.Length}:{p.Name}"));
        if (roster == _roster) return Current[0].Run;
        _roster = roster;
        Encounter Count(string name,string? key)
        {
            if (key==null) return new(name,null,null);
            if (!_visits.TryGetValue(key,out var visits)) _visits[key]=visits=new();
            int index=_matches[match];
            visits.Add(index);
            int run=1;
            while (visits.Contains(index-run)) run++;
            return new(name,run,visits.Count);
        }
        int size=playlist switch { 1 or 10=>1, 2 or 11=>2, 3 or 13=>3, 4=>4, _=>0 };
        bool full=size==opponents.Length && opponents.All(p=>IsPlayerAccount(p.Id)) &&
            opponents.Select(p=>p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count()==size;
        string? group=full ? "team:"+string.Concat(opponents.Select(p=>$"{p.Id!.Length}:{p.Id}")) : null;
        var rows=new List<Encounter>{ Count("Gegnerteam",group) };
        foreach(var p in opponents) rows.Add(Count(p.Name,IsPlayerAccount(p.Id)?"player:"+p.Id:null));
        Current=rows.ToArray();
        return Current[0].Run;
    }

    private static bool IsPlayerAccount(string? id)
    {
        if (id is null) return false;
        string[] fields = id.Split('|');
        return fields.Length == 3 && fields[0].ToUpperInvariant() is
            ("EPIC" or "STEAM" or "PSN" or "PS4" or "PS5" or "XBOX" or "XBOXONE" or "SWITCH" or "NINTENDO") &&
            fields[1].Length > 0 && fields[1] != "0" && int.TryParse(fields[2], out _);
    }

    internal void Complete(string match) { if (_match==match) _finished=true; }
    internal void Interrupt(string match) { if (_match==match) _match=null; }
    internal void Reset()
    {
        _matches.Clear();
        _visits.Clear();
        _match=_roster=null;
        Current=[];
        _finished=false;
    }
}
