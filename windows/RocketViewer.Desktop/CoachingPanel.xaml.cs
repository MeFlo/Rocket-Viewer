using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace RocketViewer;

public partial class CoachingPanel : UserControl
{
    private sealed record Plan(string Focus, DateTimeOffset Start, int Category);
    private CoachingMatch[] _games = [];
    private bool _changing, _simulation;
    private Settings? _settings;
    private string Slot => Player.SelectedIndex==1 ? "spieler2" : "spieler1";
    private string PlanPath => Path.Combine(Settings.Root,$"training-{Slot}-{(_simulation?"simulation":"real")}.json");
    internal event Action? RefreshRequested;
    internal event Action<string,string>? ReviewRequested;

    public CoachingPanel()
    {
        InitializeComponent();
        Pin.IsEnabled=Review.IsEnabled=false;
    }

    internal void Update(Settings settings, CoachingMatch[] games, bool simulation)
    {
        _changing=true;
        int choice=_settings==settings && Player.SelectedIndex>=0 ? Player.SelectedIndex : settings.Player=="spieler2"?1:0;
        _settings=settings;
        _games=games;
        _simulation=simulation;
        Player.ItemsSource=Settings.Slots.Select(settings.NameFor).ToArray();
        Player.SelectedIndex=choice;
        _changing=false;
        Render();
    }

    private void Reload(object sender,RoutedEventArgs e) => RefreshRequested?.Invoke();
    private void FilterChanged(object sender,SelectionChangedEventArgs e)
    {
        if (!_changing && _settings!=null) Render();
    }

    private IEnumerable<CoachingMatch> Games(int category) => _games.Where(g=>g.Slot==Slot && category switch
    {
        1=>g.Category=="ranked", 2=>g.Category=="casual", 3=>g.Category=="turnier", 4=>g.Mode=="Team", _=>true
    });

    private void Render()
    {
        int count=int.Parse(((ComboBoxItem)WindowSize.SelectedItem).Tag.ToString()!);
        var report=new Coaching(Games(Pool.SelectedIndex),count);
        ShowLive(count);
        _changing=true;
        FocusPicker.ItemsSource=report.Focus;
        FocusPicker.SelectedIndex=report.Focus.Count==0 ? -1 : 0;
        _changing=false;
        Explain();
        var games=report.Current;
        if (games.Length==0)
            Evidence.Text="Wähle einen anderen Filter oder ordne im Replay-Tab deine früheren Spielernamen zu.";
        Warning.Text=games.Length<5 ? "Für einen ersten Vergleich sind mindestens fünf abgeschlossene Spiele hilfreich."
            : "Die erste Empfehlung zeigt das am häufigsten verfehlte Trainingsziel. Du kannst einen anderen Schwerpunkt auswählen.";
        Period.Text=games.Length==0 ? "Keine abgeschlossenen Matches in dieser Auswahl." :
            $"{games.Length} Spiele vom {games[^1].At.LocalDateTime:dd.MM.yyyy} bis {games[0].At.LocalDateTime:dd.MM.yyyy} · {report.Previous.Length} vorherige Spiele · neuestes Spiel links";
        Form.Children.Clear();
        foreach (var g in games)
        {
            var button=new Button { Content=g.Result switch { "Sieg"=>"S","Niederlage"=>"N",_=>"?" },
                Padding=new Thickness(5,2,5,2),MinHeight=27,Width=28,Margin=new Thickness(0,0,4,4),
                ToolTip=$"{g.At.LocalDateTime:g} · {g.Arena} · {g.Result} · Analyse öffnen" };
            button.SetResourceReference(BorderBrushProperty,g.Result switch {"Sieg"=>"Accent","Niederlage"=>"SecondaryAccent",_=>"Line"});
            button.Click+=(_,_)=>ReviewRequested?.Invoke(g.Id,g.Slot);
            Form.Children.Add(button);
        }
        Metrics.Children.Clear();
        Metrics.RowDefinitions.Clear();
        void Line(params string[] cells)
        {
            int row=Metrics.RowDefinitions.Count;
            Metrics.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
            for(int col=0;col<cells.Length;col++)
            {
                var cell=new TextBlock { Text=cells[col],Margin=new Thickness(0,5,5,5),
                    TextWrapping=TextWrapping.Wrap,TextAlignment=col==0?TextAlignment.Left:TextAlignment.Right,
                    FontWeight=row==0 || col==1 ? FontWeights.SemiBold : FontWeights.Normal };
                if(row==0 || col==4) cell.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
                Grid.SetRow(cell,row);
                Grid.SetColumn(cell,col);
                Metrics.Children.Add(cell);
            }
        }
        Line("Kennzahl","Aktuell","Davor","Änderung","Spiele");
        foreach(var metric in report.Metrics)
            Line(metric.Title,metric.Value(metric.Current),metric.Value(metric.Previous),metric.Change,metric.Samples.ToString());
        ShowPlan();
    }

    private void FocusChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_changing && _settings!=null) Explain();
    }

    private void Explain()
    {
        var item=FocusPicker.SelectedItem as TrainingFocus;
        Heading.Text=item?.Title ?? "Noch zu wenig Daten";
        Evidence.Text=item?.Evidence ?? "Für ein Trainingsziel fehlen Messwerte.";
        Drill.Text=item?.Exercise ?? "";
        Target.Text=item==null ? "" : $"Ziel für fünf auswertbare Spiele · {item.Target}";
        Review.IsEnabled=item?.Example!=null;
        Pin.IsEnabled=item!=null;
    }

    private void ReviewGame(object sender,RoutedEventArgs e)
    {
        if (FocusPicker.SelectedItem is TrainingFocus { Example: {} game }) ReviewRequested?.Invoke(game.Id,game.Slot);
    }

    private void ShowLive(int count)
    {
        LiveCard.Visibility=_simulation?Visibility.Collapsed:Visibility.Visible;
        if(_simulation)return;
        var live=new LiveCoaching(Games(Pool.SelectedIndex),count,DateTime.Today);
        static string FormLine(CoachingMatch[] games)
        {
            int wins=games.Count(g=>g.Result=="Sieg"), losses=games.Count(g=>g.Result=="Niederlage");
            string Average(Func<CoachingMatch,int?> value)=>games.Average(value)?.ToString("0.#")??"–";
            return $"{games.Length} Spiele · {wins} S / {losses} N · Ø Punkte {Average(g=>g.Score)} · Ø Tore {Average(g=>g.Goals)} · Ø Paraden {Average(g=>g.Saves)}";
        }
        DailyForm.Text=(live.Today.Length>0?"Heute   "+FormLine(live.Today):"Heute noch keine abgeschlossenen Live-Spiele im Filter.")+
            (live.Baseline.Length>0?"\nVor heute   "+FormLine(live.Baseline):"");
        static string Quote(CoachingMatch[] games)=>games.Length>0?$"{LiveCoaching.WinRate(games):0.#} % ({games.Length} Spiele)":"–";
        StreakCheck.Text=$"Siegquote nach mindestens zwei Niederlagen   {Quote(live.AfterLosses)} · Sonst   {Quote(live.Other)}\n"+
            (live.AfterLosses.Length<5||live.Other.Length<10
                ?"Für den Vergleich fehlen noch Spiele. Benötigt werden 5 nach Serien und 10 andere."
                :live.Decline?"Die Siegquote sinkt um mindestens 15 Prozentpunkte. Probiere nach zwei Niederlagen eine kurze Pause."
                :"Die Siegquote sinkt nach Serien um weniger als 15 Prozentpunkte oder bleibt stabil bzw. steigt.");
        ReviewNote.Text=$"Letzte {count} Live-Spiele im Filter · "+(live.Reviews.Count==0
            ?"Keine auffälligen Muster in den verfügbaren Daten.":"Öffne ein Spiel, um die Situation zu prüfen.");
        LiveExamples.Children.Clear();
        foreach(var (game,text) in live.Reviews)
        {
            var row=new DockPanel{Margin=new Thickness(0,8,0,0)};
            var button=new Button{Content="Analyse",ToolTip=game.Id,VerticalAlignment=VerticalAlignment.Top};
            button.Click+=(_,_)=>ReviewRequested?.Invoke(game.Id,game.Slot);
            DockPanel.SetDock(button,Dock.Right);
            row.Children.Add(button);
            row.Children.Add(new TextBlock{Text=$"{game.At.LocalDateTime:g} · {game.Arena} · {game.Result}\n{text}",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,10,0)});
            LiveExamples.Children.Add(row);
        }
    }

    private void StartGoal(object sender,RoutedEventArgs e)
    {
        if (FocusPicker.SelectedItem is not TrainingFocus focus) return;
        try
        {
            Directory.CreateDirectory(Settings.Root);
            File.WriteAllBytes(PlanPath,JsonSerializer.SerializeToUtf8Bytes(new Plan(focus.Key,DateTimeOffset.UtcNow,Pool.SelectedIndex)));
            ShowPlan();
        }
        catch(Exception ex) when (ex is IOException or UnauthorizedAccessException) { Warning.Text=ex.Message; }
    }

    private void ClearGoal(object sender,RoutedEventArgs e)
    {
        try { File.Delete(PlanPath); ShowPlan(); }
        catch(Exception ex) when (ex is IOException or UnauthorizedAccessException) { Warning.Text=ex.Message; }
    }

    private void ShowPlan()
    {
        GoalCard.Visibility=Visibility.Collapsed;
        Pin.Content="Ziel starten";
        if (!File.Exists(PlanPath)) return;
        try
        {
            var plan=JsonSerializer.Deserialize<Plan>(File.ReadAllBytes(PlanPath));
            if(plan==null || plan.Category<0 || plan.Category>=Pool.Items.Count) return;
            var games=Games(plan.Category).ToArray();
            var focus=new Coaching(games,games.Length).Focus.FirstOrDefault(x=>x.Key==plan.Focus);
            if(focus==null) return;
            GoalCard.Visibility=Visibility.Visible;
            Pin.Content="Ziel ersetzen";
            ActiveTitle.Text=focus.Target;
            var attempts=games.Where(g=>g.At>plan.Start).OrderBy(g=>g.At).Select(focus.Achieved).OfType<bool>().Take(5).ToArray();
            Progress.Text=$"{((ComboBoxItem)Pool.Items[plan.Category]).Content} seit {plan.Start.LocalDateTime:g} · {attempts.Length}/5 Spiele · {attempts.Count(x=>x)} Mal erreicht";
            ProgressSteps.Children.Clear();
            for(int i=0;i<5;i++)
            {
                bool? success=i<attempts.Length ? attempts[i] : null;
                var cell=new Border { CornerRadius=new CornerRadius(4),Margin=new Thickness(0,0,6,0),Padding=new Thickness(4) };
                cell.SetResourceReference(Border.BackgroundProperty,success switch {true=>"Accent",false=>"SecondaryAccent",_=>"Line"});
                cell.Child=new TextBlock { Text=success switch {true=>"Erreicht",false=>"Verfehlt",_=>"Offen"},
                    HorizontalAlignment=HorizontalAlignment.Center,Foreground=success==null?Brushes.White:Brushes.Black };
                ProgressSteps.Children.Add(cell);
            }
        }
        catch(Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { Warning.Text=ex.Message; }
    }
}
