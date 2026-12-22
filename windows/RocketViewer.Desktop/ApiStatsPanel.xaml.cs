using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

namespace RocketViewer;

public partial class ApiStatsPanel : UserControl
{
    private sealed record Metric(string Heading, string Label, string A, string B, string Note);
    public ApiStatsPanel() => InitializeComponent();

    internal void Update(Settings settings, ApiStatistics a, ApiStatistics b)
    {
        First.Text = $"{settings.NameFor("spieler1")} · {a.Matches}";
        Second.Text = $"{settings.NameFor("spieler2")} · {b.Matches}";
        bool empty = a.Matches+b.Matches==0;
        Empty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        Metrics.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;

        Metric Row(string title, string label, Func<ApiStatistics,string> value, string note) =>
            new(title,label,a.Matches>0 ? value(a) : "–", b.Matches>0 ? value(b) : "–",note);
        static string Share(int own,int total) => total>0 ? $"{100d*own/total:0.#} % ({own}/{total})" : "–";
        Metrics.ItemsSource = new[] {
            Row("Anstoß · Erstkontakt", "Team / Gegner / gemeinsam · selbst beteiligt",
                s=> s.TeamFirst+s.OpponentFirst+s.SharedFirst==0 ? "–" :
                    $"{s.TeamFirst} / {s.OpponentFirst} / {s.SharedFirst} · {s.PersonalFirst}",
                "Erster Kontakt bis 8 s nach Rundenstart im Radius von 3 m um die Mitte. Erstkontakt sagt nichts über den gewonnenen Anstoß aus."),
            Row("50/50 · Näherung", "Eigene Beteiligungen / alle Duelle",
                s=>s.HitEvents==0 ? "–" : $"{s.PersonalContested} / {s.Contested}",
                "Kontakte beider Teams im selben Ereignis oder innerhalb von 0,2 s und 3 m. Kein Rückschluss auf den Sieger."),
            Row("Folgekontakt im eigenen Team", "Nach Anstoß / nach eigenem 50:50",
                s=>$"{Share(s.KickOwn,s.KickFollow)} / {Share(s.DuelOwn,s.DuelFollow)}",
                "Anteil des eigenen Teams an eindeutigen Folgekontakten nach 0,2 bis 3 Sekunden. Ohne Folgekontakt bleibt die Situation offen."),
            Row("Kontaktzonen", "Eigenes Drittel / Mitte / Angriff",
                s=>s.Defence+s.Middle+s.Attack==0 ? "–" : $"{s.Defence} / {s.Middle} / {s.Attack}",
                "Eigene Ballkontakte nach Längsdritteln des Standardfelds. Die Zonen wechseln mit der Teamseite."),
            Row("Druckphasen · Näherung", "Eigenes Team / Gegner",
                s=>s.ZoneEvents==0 ? "–" : $"{s.PressureFor} / {s.PressureAgainst}",
                "Mindestens drei eindeutige Angriffskontakte im letzten Drittel in 8 s. Eine neue Phase beginnt nach Zonenwechsel oder über 8 s ohne Angriffskontakt."),
            Row("Eigene Kontakte", "Erste / letzte Minute · mit Uhr gesamt",
                s=>s.TimedHits==0 ? "–" : $"{s.EarlyTouches} / {s.LateTouches} · {s.TimedHits}",
                "Gezählt werden Kontakte bei über 4 und bis 5 Minuten oder bei höchstens 60 Sekunden Restzeit. Verlängerungen zählen nicht."),
            Row("Tore des Teams und Gegentore", "Erste / letzte Minute · mit Uhr gesamt",
                s=>s.TimedGoals==0 ? "–" : $"{s.EarlyFor}:{s.EarlyAgainst} / {s.LateFor}:{s.LateAgainst} · {s.TimedGoals}",
                "Die Minutenwerte benötigen Ereignisse mit Spieluhr. Ohne Zeitstempel bleibt die Zuordnung offen.")
        };
    }
}
