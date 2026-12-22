using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace RocketViewer;

public partial class PerformancePanel : UserControl
{
    Settings? config;
    DuoGame[] history = [];
    static readonly (string Key,string Name)[] Axes = [
        ("Shots","Schüsse"), ("Goals","Tore"), ("Assists","Vorlagen"), ("Saves","Paraden"), ("Touches","Kontakte")];

    public PerformancePanel() => InitializeComponent();

    internal void Update(Settings settings, JsonArray matches)
        => SetHistory(settings,DuoGame.Read(matches));

    internal void SetHistory(Settings settings, DuoGame[] games)
    {
        config = settings;
        history = games;
        Render();
    }

    void Changed(object sender, SelectionChangedEventArgs args) => Render();

    static string NameOfCar(string? code) => code switch { "grain" => "Fennec", "octane" => "Octane", _ => code ?? "–" };
    static string Number(double? x) => x?.ToString("0.##") ?? "–";

    static string Records(string name, DuoGame[] games)
    {
        if (games.Length == 0) return $"{name} · Keine abgeschlossenen Matches";
        string Best(string key)
        {
            var game = games.MaxBy(g => g.Stat(key));
            return game?.Stat(key) is int best ? $"{best} ({game.Date:d})" : "–";
        }
        var longest = games.Max(g => g.Longest);
        var speed = games.SelectMany(g => g.Goals.Where(goal => goal["Scorer"]?["PlayerSlot"]?.ToString() == g.Player))
            .Max(goal => LiveEventFeed.GoalSpeedKmh(goal));
        return $"{name} · {games.Length} Matches\nSiege gesamt   {DuoGame.Rate(games)}\nSiege ohne Duo-Partner   {DuoGame.Rate(games.Where(g => g.Mode == "Einzel"))}\n" +
            $"Längste Siegesserie   {DuoGame.Streak(games)}\nSchnellstes Tor   {(speed.HasValue ? $"{speed:0.#} km/h" : "–")}\n" +
            $"Weitester Treffer bis Tormitte   {(longest.HasValue ? $"{longest:0.#} m" : "–")}\nMeiste Punkte   {Best("Score")}\nMeiste Tore   {Best("Goals")}\nMeiste Vorlagen   {Best("Assists")}\nMeiste Paraden   {Best("Saves")}\n\n" +
            DuoGame.Comebacks(games);
    }

    void Render()
    {
        if (config == null) return;
        int days = Range.SelectedIndex switch { 1 => 90, 2 => 30, 3 => 7, _ => 0 };
        var cutoff = days == 0 ? DateTime.MinValue : DateTime.Today.AddDays(1-days);
        var all = history.Where(g => g.Date >= cutoff).ToArray();
        var first = all.Where(g => g.Player == "spieler1").ToArray();
        var second = all.Where(g => g.Player == "spieler2").ToArray();
        string a = config.NameFor("spieler1"), b = config.NameFor("spieler2");
        FirstLabel.Text = "● " + a;
        SecondLabel.Text = "● " + b;
        FirstRecords.Text = Records(a, first);
        SecondRecords.Text = Records(b, second);
        DrawRadar(first,second);
        var duo = DuoPair.Find(all);
        ShowContacts(duo,a,b);
        Scope.Text = $"{all.DistinctBy(g => g.Id).Count()} Matches · {duo.Length} im selben Team";
        Team.Text = duo.Length == 0 ? "Noch keine gemeinsamen Matches mit bestätigter Teamseite." :
            $"Gemeinsame Siege   {DuoGame.Rate(duo.Select(p => p.First))}\n{a} allein   {DuoGame.Rate(first.Where(g => g.Mode == "Einzel"))}\n{b} allein   {DuoGame.Rate(second.Where(g => g.Mode == "Einzel"))}";
        Bars.Children.Clear();
        if (duo.Length == 0)
        {
            History.Text = Cars.Text = "Keine gemeinsamen Spiele im Zeitraum.";
            Passes.Text = "";
            return;
        }
        foreach (var (key,label) in Axes)
        {
            var split = DuoPair.Split(duo,key);
            Bars.Children.Add(new TextBlock { Text = split.Count == 0 ? $"{label} · keine Daten" :
                $"{label}   {split.First} / {split.Second}   ·   {split.Count} Spiele", Margin = new Thickness(0,6,0,3) });
            if (split.Share is not double fraction) continue;
            var grid = new Grid { Height = 7 };
            foreach (var (value,color) in new[] { (fraction,"Accent"), (1-fraction,"SecondaryAccent") })
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(value, GridUnitType.Star) });
                var bar = new Border();
                bar.SetResourceReference(Border.BackgroundProperty,color);
                Grid.SetColumn(bar,grid.ColumnDefinitions.Count-1);
                grid.Children.Add(bar);
            }
            Bars.Children.Add(grid);
        }
        int PassCount(string slot, string target) => duo.Sum(pair => pair.First.Goals.Count(goal =>
            goal["Assister"]?["PlayerSlot"]?.ToString() == slot && goal["Scorer"]?["PlayerSlot"]?.ToString() == target));
        Passes.Text = $"Erfasste Vorlagen\n{a} → {b}   {PassCount("spieler1","spieler2")}\n{b} → {a}   {PassCount("spieler2","spieler1")}";
        string Peak(string key) => duo.Max(p => p.Combined(key))?.ToString() ?? "–";
        string Period(string title, DuoPair[] games)
        {
            double? Avg(string key) => games.Average(g => g.Combined(key));
            return $"{title} ({games.Length})   ·   Siege {DuoGame.Rate(games.Select(p=>p.First))}   ·   Ø Tore {Number(Avg("Goals"))}   ·   Ø Vorlagen {Number(Avg("Assists"))}   ·   Ø Paraden {Number(Avg("Saves"))}";
        }
        History.Text = $"Beste Siegesserie   {DuoGame.Streak(duo.Select(g=>g.First))}   ·   Bestwerte des Duos pro Spiel   {Peak("Goals")} Tore   /   {Peak("Saves")} Paraden   /   {Peak("Score")} Punkte\n" +
            Period("Letzte Spiele", duo.TakeLast(10).ToArray()) +
            (duo.Length > 10 ? "\n" + Period("Davor", duo.SkipLast(10).TakeLast(10).ToArray()) : "");
        var cars = duo.Where(g => g.First.Car != null && g.Second.Car != null && g.First.Decided)
            .GroupBy(g => (A:g.First.Car,B:g.Second.Car))
            .OrderByDescending(g => g.Average(x => x.First.Won ? 1d : 0)).ThenByDescending(g => g.Count()).Take(10)
            .Select(g => $"{NameOfCar(g.Key.A)}  +  {NameOfCar(g.Key.B)}   ·   Siege {DuoGame.Rate(g.Select(x=>x.First))}").ToArray();
        Cars.Text = cars.Length == 0 ? "Keine entschiedenen Duo-Spiele mit beiden Fahrzeugangaben." :
            $"{a}  +  {b}   ·   Top 10 nach Siegquote\n" + string.Join("\n",cars);
    }

    void ShowContacts(DuoPair[] duo, string a, string b)
    {
        var traces = duo.Select(DuoTrace.Best).Where(t=>t.Touches.Count>0).ToArray();
        var rated = traces.Where(t=>t.Complete).ToArray();
        var positions = traces.SelectMany(t=>t.Touches).ToArray();
        var passes = rated.SelectMany(t=>t.Lanes).ToArray();
        ContactScope.Text = $"Live-Aufnahmen · {positions.Length} Ballkontakte in {traces.Length} Spielen · Angriff immer nach rechts. {rated.Length} Spiele mit beiden Spielern am Ball und ohne gemeldete Lücken für Kontaktfolgen.";
        ContactMap.Children.Clear();
        PassMap.Children.Clear();
        var bins = positions.GroupBy(t=>(X:Math.Min(19,(int)(t.X*20)),Y:Math.Min(15,(int)(t.Y*16)))).ToArray();
        int max = bins.Length == 0 ? 1 : bins.Max(g=>g.Count());
        foreach (var bin in bins)
        {
            var cell = new Rectangle { Width=20,Height=20,Fill=Brushes.Turquoise,
                Opacity=.12+.88*Math.Sqrt((double)bin.Count()/max),
                ToolTip=$"{a} · {bin.Count(p=>p.Player==1)}\n{b} · {bin.Count(p=>p.Player==2)}" };
            Canvas.SetLeft(cell,bin.Key.X*20);
            Canvas.SetTop(cell,bin.Key.Y*20);
            ContactMap.Children.Add(cell);
        }
        foreach (var field in new[]{ ContactMap,PassMap })
        {
            var pitch = new System.Windows.Shapes.Path { Data=Geometry.Parse("M1,1 H399 V319 H1 Z M200,1 V319 M1,98 H64 V222 H1 M399,98 H336 V222 H399 M162,160 A38,38 0 1 1 238,160 A38,38 0 1 1 162,160"),
                Stroke=Brushes.SlateGray,StrokeThickness=1.5,IsHitTestVisible=false };
            field.Children.Add(pitch);
            if ((field==PassMap ? passes.Length : positions.Length)==0)
            {
                var empty = new TextBlock { Text=field==PassMap?"Keine direkten Kontaktfolgen":"Keine zugeordneten Live-Kontakte",
                    Width=400, TextAlignment=TextAlignment.Center, Background=Brushes.MidnightBlue, Foreground=Brushes.White, Padding=new Thickness(6) };
                Canvas.SetTop(empty,145);
                field.Children.Add(empty);
            }
        }
        foreach (var pass in passes.TakeLast(60))
        {
            var from = new Point(pass.From.X*400,pass.From.Y*320);
            var to = new Point(pass.To.X*400,pass.To.Y*320);
            var line = new Line { X1=from.X, Y1=from.Y, X2=to.X, Y2=to.Y, StrokeThickness=2, Opacity=.78,
                ToolTip=$"{pass.From.At.LocalDateTime:g} · {pass.Length:0.#} m · {(pass.To.At-pass.From.At).TotalSeconds:0.##} s" };
            var color = pass.From.Player==1?"Accent":"SecondaryAccent";
            line.SetResourceReference(Shape.StrokeProperty,color);
            PassMap.Children.Add(line);
            var dot = new Ellipse { Width=7,Height=7 };
            dot.SetResourceReference(Shape.FillProperty,color);
            Canvas.SetLeft(dot,to.X-3.5);
            Canvas.SetTop(dot,to.Y-3.5);
            PassMap.Children.Add(dot);
        }
        PassLegend.Text = $"Bis zu 60 letzte Verbindungen · Startfarbe wie im Radar · Punkt am Ziel";
        Sequences.Text = rated.Length==0 ? "Keine auswertbaren Spiele für direkte Kontaktfolgen." :
            $"{a} → {b}   {passes.Count(p=>p.From.Player==1)}    ·    {b} → {a}   {passes.Count(p=>p.From.Player==2)}    ·    Ø Abstand {Number(passes.Average(p=>(double?)p.Length))} m";
        int returns = rated.Sum(t=>t.PartnerReturns), counters = rated.Sum(t=>t.Counters);
        Returns.Text = counters==0 ? "Keine passenden Kontaktfolgen." :
            $"Der Partner erreichte den Ball bei {returns} von {counters} Folgen zuerst ({100d*returns/counters:0.#} %).";
        string Progress(string goal, Func<DuoTrace,bool> meets)
        {
            var recent = rated.TakeLast(5).ToArray();
            int reached=recent.Count(meets);
            string trend = rated.Length < 10 ? "" : $" · davor {rated.SkipLast(5).TakeLast(5).Count(meets)}/5";
            string state = recent.Length < 5 ? $" · noch {5-recent.Length} Spiele" : reached >= 3 ? " · erreicht" : " · offen";
            return $"{goal}   {reached}/{recent.Length}{trend}{state}";
        }
        Training.Text = rated.Length==0 ? "Für den Fortschritt fehlen gemeinsame Live-Aufnahmen." :
            "Vorschlag · Erreicht jedes Ziel in mindestens drei der letzten fünf auswertbaren Spiele.\n" +
            Progress("Direkte Kontakte in beide Richtungen",t=>t.BothDirections)+"\n"+
            Progress("Kontaktfolge aus der eigenen in die gegnerische Hälfte",t=>t.Forward);
    }

    void DrawRadar(DuoGame[] first,DuoGame[] second)
    {
        Radar.Children.Clear();
        Point At(int i,double radius)
        {
            double angle = i*2*Math.PI/Axes.Length;
            return new Point(207+Math.Sin(angle)*radius,151-Math.Cos(angle)*radius);
        }
        void Line(Point p,Point q,string brush,double width)
        {
            var segment = new Line { X1=p.X,Y1=p.Y,X2=q.X,Y2=q.Y,StrokeThickness=width };
            segment.SetResourceReference(Shape.StrokeProperty,brush);
            Radar.Children.Add(segment);
        }
        double?[] Means(DuoGame[] games) => Axes.Select(axis=>games.Average(g=>g.Stat(axis.Key))).ToArray();
        var a = Means(first);
        var b = Means(second);
        var peaks = Axes.Select(axis=>first.Concat(second).Max(g=>g.Stat(axis.Key)) ?? 0).ToArray();
        Values.Text = string.Join("\n",Axes.Select((axis,i)=>$"{axis.Name}   {Number(a[i])}  /  {Number(b[i])}"));
        for(int i=0;i<Axes.Length;i++)
        {
            for(int r=27;r<=108;r+=27) Line(At(i,r),At(i+1,r),"Line",1);
            Line(At(i,0),At(i,108),"Line",1);
            var label = new TextBlock { Text=Axes[i].Name, Width=112, TextAlignment=TextAlignment.Center };
            var pos=At(i,141);
            Canvas.SetLeft(label,pos.X-56);
            Canvas.SetTop(label,pos.Y-10);
            Radar.Children.Add(label);
        }
        foreach(var (data,color) in new[]{ (a,"Accent"),(b,"SecondaryAccent") })
        {
            Point Vertex(int i)
            {
                var max=peaks[i];
                return At(i,max==0 ? 0 : 108*(data[i]??0)/max);
            }
            for(int i=0;i<Axes.Length;i++)
            {
                if(data[i] == null) continue;
                int next=(i+1)%Axes.Length;
                var point=Vertex(i);
                if(data[next]!=null) Line(point,Vertex(next),color,2);
                var dot=new Ellipse { Width=8, Height=8, ToolTip=Number(data[i]) };
                dot.SetResourceReference(Shape.FillProperty,color);
                Canvas.SetLeft(dot,point.X-4);
                Canvas.SetTop(dot,point.Y-4);
                Radar.Children.Add(dot);
            }
        }
    }
}
