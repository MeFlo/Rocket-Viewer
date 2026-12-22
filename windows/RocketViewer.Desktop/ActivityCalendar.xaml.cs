using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace RocketViewer;

public partial class ActivityCalendar : UserControl
{
    private CoachingMatch[] _games = [];
    private bool _changing;
    private Border? _selected;
    private readonly Brush[] _palette = [
        Brushes.Transparent, new SolidColorBrush(Color.FromRgb(28,85,80)),
        new SolidColorBrush(Color.FromRgb(26,132,100)),new SolidColorBrush(Color.FromRgb(48,183,120)),
        new SolidColorBrush(Color.FromRgb(118,232,158))];
    internal event Action? RefreshRequested;
    private void Reload(object sender,RoutedEventArgs e) => RefreshRequested?.Invoke();
    public ActivityCalendar() { InitializeComponent(); }

    internal void Update(Settings settings, CoachingMatch[] games)
    {
        _changing = true;
        _games = games;
        int choice = Math.Max(0, Player.SelectedIndex);
        Player.ItemsSource = new[] { "Beide Spieler", settings.NameFor("spieler1"), settings.NameFor("spieler2") };
        Player.SelectedIndex = choice;
        var year = Year.SelectedItem;
        Year.ItemsSource = games.Select(g=>g.At.LocalDateTime.Year).Append(DateTime.Today.Year)
            .Distinct().OrderDescending().Select(y=>y.ToString()).Prepend("Letzte 12 Monate").ToArray();
        Year.SelectedItem = year;
        if (Year.SelectedIndex < 0) Year.SelectedIndex = 0;
        _changing = false;
        Draw();
    }

    private void Changed(object sender,SelectionChangedEventArgs e) { if (!_changing && Plot != null) Draw(); }

    private Border Cell(int level)
    {
        var box = new Border { Width=15, Height=15, CornerRadius=new CornerRadius(3), Background=_palette[level] };
        if (level == 0) box.SetResourceReference(Border.BackgroundProperty,"Line");
        return box;
    }

    private void Draw()
    {
        Plot.Children.Clear();
        Legend.Children.Clear();
        _selected = null;
        var today = DateTime.Today;
        bool fixedYear = int.TryParse(Year.SelectedItem as string, out var year);
        var start = fixedYear ? new DateTime(year,1,1) : today.AddYears(-1).AddDays(1);
        var end = fixedYear ? start.AddYears(1).AddDays(-1) : today;
        var monday = start.AddDays(-((int)start.DayOfWeek+6)%7);
        var dates = _games.Where(g=>Player.SelectedIndex<=0 || g.Slot=="spieler"+Player.SelectedIndex)
            .GroupBy(g=>g.Id).Select(g=>g.First()).GroupBy(g=>g.At.LocalDateTime.Date)
            .Where(g=>g.Key>=start && g.Key<=end).ToDictionary(g=>g.Key,g=>g.ToArray());
        var summary = Activity(dates.Keys);
        Summary.Text = $"{dates.Values.Sum(g=>g.Length)} abgeschlossene Matches · {dates.Count} aktive Tage · längste Serie {summary} Tage";
        Info.Text = "Tag auswählen für Details";
        Plot.Width = 40 + ((end-monday).Days/7+1)*19;
        void Place(UIElement ui,double x,double y)
        {
            Canvas.SetLeft(ui,x); Canvas.SetTop(ui,y); Plot.Children.Add(ui);
        }
        foreach (var (day,label) in new[] { (0,"Mo"),(2,"Mi"),(4,"Fr"),(6,"So") })
            Place(new TextBlock { Text=label,FontSize=13 },0,21+day*19);
        var german = CultureInfo.GetCultureInfo("de-DE");
        for (var date=start; date<=end && date<=today; date=date.AddDays(1))
        {
            DateTime d = date;
            int offset=(d-monday).Days, x=40+offset/7*19;
            if (d.Day==1 && Plot.Width-x>=37)
                Place(new TextBlock { Text=d.ToString("MMM",german),FontSize=13 },x,0);
            var games = dates.GetValueOrDefault(d) ?? [];
            int count=games.Length;
            var box=Cell(count switch { 0=>0, <=2=>1, <=5=>2, <=9=>3, _=>4 });
            string info=$"{d:dd.MM.yyyy} · {count} Matches";
            if (Player.SelectedIndex>0 && count>0)
                info+=$" · {games.Count(g=>g.Result=="Sieg")} Siege · {games.Count(g=>g.Result=="Niederlage")} Niederlagen";
            box.ToolTip=info;
            box.Cursor=Cursors.Hand;
            box.SetResourceReference(Border.BorderBrushProperty,"Foreground");
            box.MouseLeftButtonUp+=(_,_)=>{
                if (_selected!=null) _selected.BorderThickness=new Thickness(0);
                box.BorderThickness=new Thickness(2);
                _selected=box;
                Info.Text=info;
            };
            Place(box,x,22+offset%7*19);
        }
        int index=0;
        foreach (var label in new[]{"0","1–2","3–5","6–9","10+"})
        {
            Legend.Children.Add(Cell(index++));
            Legend.Children.Add(new TextBlock { Text=label,Margin=new Thickness(4,0,9,0),FontSize=12 });
        }
    }

    private static int Activity(IEnumerable<DateTime> dates)
    {
        int best=0, run=0;
        DateTime previous=DateTime.MinValue;
        foreach (var d in dates.Order())
        {
            run=(d-previous).Days==1 ? run+1 : 1;
            best=Math.Max(best,run);
            previous=d;
        }
        return best;
    }
}
