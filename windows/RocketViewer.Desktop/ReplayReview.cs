namespace RocketViewer;

internal sealed record ReplaySide(Replay Game, ReplayPlayer Player)
{
    internal int For => Player.Team==0 ? Game.Blue : Game.Orange;
    internal int Against => Player.Team==0 ? Game.Orange : Game.Blue;
    internal int Shots => Game.Players.Where(p=>p.Team==Player.Team).Sum(p=>p.Shots);
    internal int Faced => Game.Players.Where(p=>p.Team!=Player.Team).Sum(p=>p.Shots);
    internal int Size => Game.Players.Count(p=>p.Team==Player.Team);
    internal bool Balanced => Size>0 && Game.Players.Length==2*Size && Game.Players.All(p=>p.Team is 0 or 1);
}

internal record ReplayMotion(double? Low, double? Commits, double? Uncovered, double? Control)
{
    internal static ReplayMotion From(PitchAnalysis stats) => new(
        stats.FuelTime>=30 ? 100*stats.Low/stats.FuelTime : null,
        stats.Supported>=60 ? 300*stats.DoubleCommits.Count/stats.Supported : null,
        stats.Threat>=10 ? 100*stats.UncoveredThreat/stats.Threat : null,
        stats.TouchTime>=60 ? 100*stats.Control/stats.TouchTime : null);
}

internal sealed record ReplayReview(ReplaySide Current, ReplaySide[] Previous)
{
    internal static ReplayReview? Create(Replay replay,string name,Replay[] library,Settings settings,ReplayNames aliases)
    {
        var indices=Enumerable.Range(0,replay.Players.Length).Where(i=>replay.Players[i].Name==name).ToArray();
        if(indices.Length!=1 || replay.Players[indices[0]].Team is not (0 or 1))return null;
        var current=new ReplaySide(replay,replay.Players[indices[0]]);
        if(!current.Balanced || !ReplayStatistics.Date(replay,out var date))return new(current,[]);
        var slot=ReplayStatistics.Assign(replay,settings,aliases).GetValueOrDefault(indices[0]);
        static string Id(Replay r)
        {
            string key=r.MatchGuid.Trim('0','-').Length>0?r.MatchGuid:r.Id;
            return key.Length>0?key.Replace("-",""):r.Path;
        }
        var previous=new List<ReplaySide>();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase){Id(replay)};
        foreach(var entry in library.Select(r=>(Game:r,Date:ReplayStatistics.Date(r,out var d)?d:DateTime.MaxValue))
            .Where(item=>item.Date<date).OrderByDescending(item=>item.Date))
        {
            var r=entry.Game;
            if(r.Players.Length!=replay.Players.Length || seen.Contains(Id(r)))continue;
            var mapped=ReplayStatistics.Assign(r,settings,aliases);
            var candidates=r.Players.Where((p,i)=>slot==null
                ? string.Equals(p.Name,name,StringComparison.OrdinalIgnoreCase)
                : mapped.GetValueOrDefault(i)==slot).ToArray();
            if(candidates.Length!=1)continue;
            var side=new ReplaySide(r,candidates[0]);
            if(!side.Balanced || side.Size!=current.Size)continue;
            seen.Add(Id(r));
            previous.Add(side);
            if(previous.Count==10)break;
        }
        return new(current,previous.ToArray());
    }

    internal (string Player,string Team,int? Frame) Describe(ReplayMotion now,IReadOnlyList<ReplayMotion> history)
    {
        var p=Current.Player;
        var personal=new List<string>();
        var team=new List<string>();
        bool compare=Previous.Length>=3;
        if(compare)
        {
            int attempts=Previous.Sum(g=>g.Player.Shots);
            double conversion=100d*Previous.Sum(g=>g.Player.Goals)/Math.Max(1,attempts);
            double goals=Previous.Average(g=>g.Player.Goals+g.Player.Assists);
            double shots=Previous.Average(g=>g.Player.Shots);
            if(p.Shots>=2 && attempts>=5 && 100d*p.Goals/p.Shots+10<=conversion)
                personal.Add($"Du hast {p.Goals} von {p.Shots} Schüssen verwandelt ({100d*p.Goals/p.Shots:0} %). Sonst sind es {conversion:0} %. Schau dir die Platzierung deiner Abschlüsse an.");
            else if(p.Shots+1<=shots)
                personal.Add($"Du kamst seltener zum Abschluss ({p.Shots} Schüsse statt Ø {shots:0.0}). Prüfe, wann ein früherer Schuss möglich war.");
            if(p.Goals+p.Assists+.75<=goals)
                personal.Add($"An {p.Goals+p.Assists} Toren warst du direkt beteiligt, sonst an Ø {goals:0.0}.");
            double conceded=Previous.Average(g=>g.Against);
            double faced=Previous.Average(g=>g.Faced);
            double created=Previous.Average(g=>g.Shots);
            if(Current.Against>=conceded+.75)
                team.Add($"Ihr habt {Current.Against} Gegentore kassiert, sonst Ø {conceded:0.0}.");
            if(Current.Faced>=faced+1.5)
                team.Add($"Der Gegner kam auf {Current.Faced} Schüsse statt Ø {faced:0.0}. Prüft, wer nach einem Ballverlust absichert.");
            if(Current.Shots+1.5<=created)
                team.Add($"Ihr habt {Current.Shots} Schüsse herausgespielt, sonst Ø {created:0.0}.");
            else if(Current.For+.75<=Previous.Average(g=>g.For))
                team.Add($"Ihr habt {Current.For} Tore erzielt, sonst Ø {Previous.Average(g=>g.For):0.0}.");
        }
        double? Mean(Func<ReplayMotion,double?> field)
        {
            var values=history.Select(field).OfType<double>().ToArray();
            return values.Length>=3?values.Average():null;
        }
        if(now.Low is double low && Mean(m=>m.Low) is double usual && low>=usual+5)
            personal.Insert(0,$"Du hattest in {low:0} % der gemessenen Zeit weniger als 10 Boost, sonst in {usual:0} %. Nimm auf dem Rückweg kleine Pads mit.");
        if(now.Commits is double commits && Mean(m=>m.Commits) is double normal && commits>=normal+2)
            personal.Insert(0,$"Du und ein Mitspieler seid häufiger gleichzeitig zum Ball gefahren ({commits:0.0} statt Ø {normal:0.0} mögliche Doppelcommits pro 5 Minuten). Prüfe beim nächsten Anlauf, wer näher am Ball ist.");
        if(now.Uncovered is double empty && Mean(m=>m.Uncovered) is double baseline && empty>=baseline+8)
            team.Insert(0,$"Bei Gegnerdruck war euer Torbereich in {empty:0} % der Zeit unbesetzt, sonst in {baseline:0} %. Prüft den Rückweg zum langen Pfosten.");
        if(now.Control is double control && Mean(m=>m.Control) is double typical && control+8<=typical)
            team.Add($"Der letzte Ballkontakt lag seltener bei euch ({control:0} % der erfassten Zeit statt {typical:0} %).");

        if(team.Count>2)team.RemoveRange(2,team.Count-2);
        int? frame=null;
        if(Current.Game.Goals.Count(g=>g.Team==p.Team)==Current.For && Current.Game.Goals.Count(g=>g.Team!=p.Team)==Current.Against)
        {
            int run=0,longest=0,own=0,other=0,lead=0;
            int? first=null, equalizer=null;
            foreach(var goal in Current.Game.Goals.OrderBy(g=>g.Frame))
            {
                if(goal.Team==p.Team){run=0;own++;lead=Math.Max(lead,own-other);continue;}
                other++;
                if(run++==0)first=goal.Frame;
                if(run>longest){longest=run;frame=first;}
                if(own==other && lead>0)equalizer=goal.Frame;
            }
            if(lead>0 && own<other)
            {
                team.Add($"Ihr habt nach einer Führung von {lead} {(lead==1?"Tor":"Toren")} verloren. Schau dir den letzten Ausgleich an.");
                frame=equalizer;
            }
            else if(longest>=2)team.Add($"Ihr habt {longest} Gegentore in Folge bekommen. Prüft den Beginn dieser Serie.");
        }
        if(personal.Count==0)
            personal.Add($"{p.Goals} Tore, {p.Assists} Vorlagen und {p.Shots} Schüsse."+(compare?" Bei den vergleichbaren Werten fällt kein deutlicher Rückgang auf.":""));
        if(team.Count==0)
            team.Add($"Aus eurer Sicht endete das Spiel {Current.For}:{Current.Against} bei {Current.Shots}:{Current.Faced} Schüssen."+(compare?" Kein deutlicher Rückgang in den verglichenen Teamwerten.":""));
        return (string.Join(" ",personal.Take(2)),string.Join(" ",team),frame);
    }
}
