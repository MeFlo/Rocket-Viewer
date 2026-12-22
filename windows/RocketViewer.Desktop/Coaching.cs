using System.Globalization;
using System.Text.Json.Nodes;

namespace RocketViewer;

internal sealed record CoachingMatch(string Id, string Slot, DateTimeOffset At, string Category,
    string Mode, string Result, int? Goals, int? Shots, int? Saves, int? Assists, int? Score,
    int? Touches, int? Against, int? TeamGoals, string? Arena)
{
    internal bool LiveOnly { get; init; }
    internal CoachingMatch? LiveVariant { get; init; }
    internal string? Session { get; init; }
    internal int[] ScoringTeams { get; init; } = [];
    internal int? Team { get; init; }
    internal static CoachingMatch[] Read(JsonArray history)
    {
        var games = new List<CoachingMatch>();
        foreach (var m in history.OfType<JsonObject>())
        {
            if (m["done"]?.GetValue<bool>() != true || m["conflict"]?.GetValue<bool>() == true ||
                m["aborted"]?.GetValue<bool>() == true || m["category"]?.ToString() is "training" or "freeplay" ||
                m["id"]?.ToString() is not string id || m["player"]?.ToString() is not ("spieler1" or "spieler2") ||
                !DateTimeOffset.TryParse(m["at"]?.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
                continue;
            var stats = m["stats"] as JsonObject;
            int? Stat(string field) => GameCapture.Integer(stats, field) is int n && n >= 0 ? n : null;
            int? team = Stat("TeamNum");
            int? ScoreFor(int? side)
            {
                if (side is not (0 or 1)) return null;
                if (m["finalScore"] is JsonArray { Count: 2 } score && int.TryParse(score[side.Value]?.ToString(), out int goals))
                    return goals;
                return LiveMatchState.TeamScore(m["replay"] as JsonObject, side.Value);
            }
            var game=new CoachingMatch(id, m["player"]!.ToString(), at, m["category"]?.ToString() ?? "",
                m["mode"]?.ToString() ?? "", m["result"]?.ToString() ?? "Offen",
                Stat("Goals"), Stat("Shots"), Stat("Saves"), Stat("Assists"), Stat("Score"),
                Stat("Touches"), ScoreFor(1-team), ScoreFor(team), m["arena"]?.ToString())
            {
                LiveOnly=m["origin"]?.ToString()=="live" && m["replay"]==null && m["category"]?.ToString()!="replay" && m["liveDone"]?.GetValue<bool>()!=false,
                Session=m["session"]?.ToString(), Team=team,
                ScoringTeams=(m["events"] as JsonArray)?.OfType<JsonObject>()
                    .Where(e=>e["replay"]?.GetValue<bool>()!=true && e["event"]?.ToString()=="GoalScored" && e["data"] is JsonObject d && LiveEventFeed.IsGoal(d))
                    .OrderBy(e=>e["at"]?.ToString(),StringComparer.Ordinal)
                    .Select(e=>GameCapture.Integer(e["data"]?["Scorer"] as JsonObject,"TeamNum"))
                    .OfType<int>().Where(t=>t is 0 or 1).ToArray() ?? []
            };
            if(m["origin"]?.ToString() is "live" or "live+replay" && m["liveDone"]?.GetValue<bool>()==true &&
                m["liveConflict"]?.GetValue<bool>()!=true &&
                m["liveStats"] is JsonObject liveStats && m["liveResult"]?.ToString() is string result)
            {
                stats=liveStats;
                int? side=Stat("TeamNum");
                int? LiveScore(int? index) => index is 0 or 1 && m["liveScore"] is JsonArray {Count:2} scores
                    && int.TryParse(scores[index.Value]?.ToString(),out int value)?value:null;
                game=game with { LiveVariant=game with { LiveOnly=true,Team=side,Result=result,
                    Goals=Stat("Goals"),Shots=Stat("Shots"),Saves=Stat("Saves"),Assists=Stat("Assists"),
                    Score=Stat("Score"),Touches=Stat("Touches"),TeamGoals=LiveScore(side),Against=LiveScore(1-side) }};
            }
            games.Add(game);
        }
        return games.OrderByDescending(g=>g.At).DistinctBy(g=>(g.Id,g.Slot)).ToArray();
    }
}

internal sealed class LiveCoaching
{
    internal readonly CoachingMatch[] Today, Baseline, AfterLosses, Other;
    internal readonly List<(CoachingMatch Game,string Evidence)> Reviews=[];
    internal bool Decline => AfterLosses.Length>=5 && Other.Length>=10 && WinRate(Other)-WinRate(AfterLosses)>=15;
    internal static double WinRate(CoachingMatch[] games) => games.Length==0 ? double.NaN :
        100d*games.Count(g=>g.Result=="Sieg")/games.Length;

    internal LiveCoaching(IEnumerable<CoachingMatch> matches,int count,DateTime day)
    {
        var live=matches.Select(g=>g.LiveVariant??g).Where(g=>g.LiveOnly).OrderBy(g=>g.At).ToArray();
        Today=live.Where(g=>g.At.LocalDateTime.Date==day.Date).ToArray();
        Baseline=live.Where(g=>g.At.LocalDateTime.Date<day.Date).TakeLast(count).ToArray();
        var after=new List<CoachingMatch>();
        var other=new List<CoachingMatch>();
        int losses=0;
        CoachingMatch? previous=null;
        foreach(var game in live)
        {
            if(previous==null || game.Session!=previous.Session || (game.At-previous.At).TotalMinutes>30) losses=0;
            if(game.Result is "Sieg" or "Niederlage")
                (losses>=2 ? after : other).Add(game);
            losses=game.Result=="Niederlage"?losses+1:0;
            previous=game;
        }
        AfterLosses=after.ToArray();
        Other=other.ToArray();
        foreach(var game in live.TakeLast(count).Reverse())
        {
            var evidence=new List<string>();
            if(game.Goals==0 && game.Shots>=3)
                evidence.Add($"{game.Shots} Schüsse ohne Tor. Prüfe, ob du vor dem Abschluss mehr Zeit zum Platzieren hattest.");
            if(game.Shots==0 && game.Touches>=15)
                evidence.Add($"{game.Touches} Kontakte ohne Schuss. Gab es eine freie Schussbahn?");
            if(game.Team is 0 or 1 && game.ScoringTeams.Length==game.TeamGoals+game.Against &&
                game.ScoringTeams.Count(t=>t==game.Team)==game.TeamGoals)
            {
                int lead=0,peak=0;
                foreach(int t in game.ScoringTeams){lead+=t==game.Team?1:-1;peak=Math.Max(lead,peak);}
                if(lead<0 && peak>=2)
                    evidence.Add($"Nach {peak} Toren Vorsprung verloren. Prüfe die Absicherung vor dem Ausgleich.");
                if(game.ScoringTeams.Length>=2 && game.ScoringTeams.Take(2).All(t=>t!=game.Team))
                    evidence.Add("Start mit 0:2. Wer sichert nach dem Anstoß ab?");
            }
            if(evidence.Count>0)Reviews.Add((game,string.Join(" ",evidence)));
        }
    }
}

internal record CoachMetric(string Title, double? Current, double? Previous, string Unit, int Samples)
{
    internal string Value(double? n) => n is double value ? $"{value:0.##}{Unit}" : "–";
    internal string Change => Current is double a && Previous is double b
        ? $"{a-b:+0.##;-0.##;0}{(Unit == " %" ? " Pkt." : "")}" : "–";
}

internal record TrainingFocus(string Key, string Title, string Evidence, string Exercise, string Target,
    Func<CoachingMatch, bool?> Achieved, CoachingMatch? Example);

internal sealed class Coaching
{
    internal readonly CoachingMatch[] Current, Previous;
    internal readonly CoachMetric[] Metrics;
    internal readonly List<TrainingFocus> Focus = [];
    internal Coaching(IEnumerable<CoachingMatch> matches, int count)
    {
        var ordered = matches.OrderByDescending(g=>g.At).Take(2*count).ToArray();
        Current = ordered.Take(count).ToArray();
        Previous = ordered.Skip(count).ToArray();
        CoachMetric Mean(string title, Func<CoachingMatch,int?> value) =>
            new(title, Current.Average(value), Previous.Average(value), "", Current.Count(g=>value(g)!=null));
        static double? Ratio(CoachingMatch[] games, bool wins)
        {
            if (wins)
            {
                int known = games.Count(g=>g.Result is "Sieg" or "Niederlage");
                return known == 0 ? null : games.Count(g=>g.Result=="Sieg") * 100d / known;
            }
            var valid = games.Where(g=>g.Shots!=null && g.Goals!=null).ToArray();
            int shots = valid.Sum(g=>g.Shots) ?? 0;
            return shots == 0 ? null : valid.Sum(g=>g.Goals) * 100d / shots;
        }
        Metrics = [
            new("Siegquote",Ratio(Current,true),Ratio(Previous,true)," %",Current.Count(g=>g.Result is "Sieg" or "Niederlage")),
            new("Trefferquote",Ratio(Current,false),Ratio(Previous,false)," %",Current.Count(g=>g.Shots!=null && g.Goals!=null)),
            Mean("Schüsse",g=>g.Shots), Mean("Tore",g=>g.Goals), Mean("Vorlagen",g=>g.Assists),
            Mean("Paraden",g=>g.Saves), Mean("Gegentore",g=>g.Against),
            Mean("Ballkontakte",g=>g.Touches), Mean("Punkte",g=>g.Score)
        ];
        // Suggestions are ordered by the share of matches showing the pattern.
        var suggestions = new List<(double Priority, TrainingFocus Focus)>();
        void Suggest(string key, string title, Func<CoachingMatch,bool?> achieved,
            string evidence, string exercise, string target)
        {
            var known = Current.Where(g=>achieved(g).HasValue).ToArray();
            var missed = known.Where(g=>achieved(g)==false).ToArray();
            if (known.Length == 0) return;
            suggestions.Add(((double)missed.Length / known.Length,
                new(key,title,$"{missed.Length} von {known.Length} Spielen {evidence}",exercise,target,achieved,missed.FirstOrDefault())));
        }
        Suggest("accuracy","Abschlüsse platzieren",g=>g.Shots is >=2 && g.Goals.HasValue ? g.Goals>0 : null,
            "mit mindestens zwei Schüssen blieben ohne eigenen Treffer.",
            "Spiele im freien Training zehn flache Bälle abwechselnd auf beide Pfosten. Wähle die Ecke vor dem letzten Kontakt.",
            "Bei mindestens zwei Schüssen ein Tor erzielen");
        Suggest("volume","Schussgelegenheiten schaffen",g=>g.Shots.HasValue ? g.Shots>=2 : null,
            "endeten mit weniger als zwei eigenen Schüssen.",
            "Lege dir bei freiem Raum den ersten Kontakt in Schussrichtung vor. Schließe beim zweiten Kontakt ab, wenn das Tor offen ist.",
            "Mindestens zwei Schüsse abgeben");
        Suggest("defense","Rückweg zum Tor prüfen",g=>g.Against.HasValue ? g.Against<=2 : null,
            "endeten mit mindestens drei Gegentoren.",
            "Sieh dir die fünf Sekunden vor dem ersten Gegentor an. Prüfe, ob du den langen Pfosten rechtzeitig erreicht hast. Probiere diesen Rückweg im nächsten Spiel.",
            "Als Team höchstens zwei Gegentore zulassen");
        Suggest("passing","Mitspieler einbinden",
            g=>g.Mode=="Team" && g.Assists.HasValue && g.TeamGoals>0 ? g.Assists>0 : null,
            "im Duo mit Teamtoren blieben ohne eigene Vorlage.",
            "Suche vor dem Abschluss den freien Mitspieler. Spiele aus spitzem Winkel flach zurück, wenn er zentral wartet.",
            "Im Duo bei mindestens einem Teamtor eine Vorlage geben");
        Focus.AddRange(suggestions.OrderByDescending(s=>s.Priority).Select(s=>s.Focus));
    }
}
