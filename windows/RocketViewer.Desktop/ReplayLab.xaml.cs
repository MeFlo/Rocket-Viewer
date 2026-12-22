using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace RocketViewer;

public partial class ReplayLab : UserControl
{
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(33)};
    readonly SemaphoreSlim decoder=new(1);
    CancellationTokenSource? loading;
    PitchFrame[] frames=[];
    double[] commits=[],goals=[],shots=[];
    double[]? lastSeries;
    double lastSeek, lastEvent;
    long tick;
    public ReplayLab()
    {
        InitializeComponent();
        timer.Tick+=(_,_)=>{
            long now=Environment.TickCount64;
            Seek.Value+=Math.Min(.25,(now-tick)/1000d)*Math.Pow(2,Rate.SelectedIndex-1);
            tick=now;
            if(Seek.Value>=Seek.Maximum)Stop();
        };
        IsVisibleChanged+=(_,_)=>{if(!IsVisible)Stop();};
    }

    internal async void Open(Replay replay, string? preferred, Replay[] library, Settings settings, ReplayNames aliases)
    {
        Stop();
        comparing?.Cancel();
        loading?.Cancel();
        using var request=new CancellationTokenSource();
        loading=request;
        Body.Visibility=Visibility.Collapsed;
        Status.Text="Lese Ball- und Fahrzeugpositionen …";
        try
        {
            await decoder.WaitAsync(request.Token);
            PitchFrame[] result;
            try {result=await Task.Run(()=>ReplayFrames.Read(replay,request.Token));}
            finally {decoder.Release();}
            if(request.IsCancellationRequested)return;
            frames=result;
            context=(replay,library,settings,aliases);
            goals=replay.Goals.Select(g=>frames.FirstOrDefault(f=>f.Index>=g.Frame)?.Time??frames[^1].Time).Order().ToArray();
            commits=[];
            Status.Text=$"{replay.Date}   ·   {replay.Map}   ·   Blau {replay.Blue} : {replay.Orange} Orange";
            Seek.Maximum=frames[^1].Time;
            Seek.Value=frames[0].Time;
            Players.SelectedIndex=-1;
            Players.ItemsSource=frames.SelectMany(f=>f.Cars).Select(c=>c.Name).Distinct().ToArray();
            Players.SelectedIndex=preferred!=null && Players.Items.Contains(preferred)?Players.Items.IndexOf(preferred):0;
            Body.Visibility=Visibility.Visible;
            RenderFrame();
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            if(!request.IsCancellationRequested) Status.Text="Replay konnte nicht ausgewertet werden. "+ex.Message.Split('\n')[0];
        }
        finally{if(loading==request)loading=null;}
    }

    async void Choose(object sender,SelectionChangedEventArgs args)
    {
        if(Players.SelectedItem is not string name)return;
        var source=frames;
        var stats=new PitchAnalysis(source,name);
        ShowReview(name,stats);
        commits=stats.DoubleCommits.ToArray();
        shots=stats.Shots.Select(s=>s.Time).ToArray();
        ShotSummary.Text=shots.Length==0 ? "Keine Schüsse mit bestätigter Schusswertung und Ballnähe." :
            $"{shots.Length} geschätzte Schussorte · Ø {stats.Shots.Average(s=>s.Distance):0.0} m · Ø {stats.Shots.Average(s=>s.Angle):0}° · Anklicken zum Ansehen";
        ShotLinks.Children.Clear();
        foreach(var shot in stats.Shots)
        {
            var link=new Button { Content=$"{TimeSpan.FromSeconds(shot.Time):mm\\:ss} · {shot.Distance:0.0} m · {shot.Angle:0}°" };
            link.Click+=(_,_)=>{Stop();Seek.Value=Math.Max(0,shot.Time-2);};
            ShotLinks.Children.Add(link);
        }
        RenderFrame();
        Heat.Source=null;
        if(stats.Seconds<=0){Summary.Text="Keine aktive Spielzeit erfasst.";return;}
        string Percent(double n,double? d=null)=>(d??stats.Seconds)>0?$"{100*n/(d??stats.Seconds):0.#} %":"–";
        Summary.Text=string.Join("\n",
            $"Offensive Hälfte   {Percent(stats.Offensive)}",
            $"Ballbesitz Team   {Percent(stats.Control,stats.TouchTime)}",
            $"Letzter Spieler   {Percent(stats.Last,stats.Supported)}",
            stats.Supported>0?$"Rollenwechsel   {stats.Rotations} · Ø Abstand zum nächsten Mitspieler   {stats.Spacing/stats.Supported:0.0} m":"Keine Mitspielerdaten",
            $"Doppelcommits   {commits.Length}",
            $"Torbereich leer   {Percent(stats.Empty)}",
            $"Bei Gegnerdruck leer   {Percent(stats.UncoveredThreat,stats.Threat)}",
            $"Luftzeit   {Percent(stats.Air)}",
            $"Luftphasen mit Ballnähe   {stats.AerialContacts}/{stats.Aerials}",
            $"Unter 10 Boost   {Percent(stats.Low,stats.FuelTime)}",
            stats.FuelTime>0?$"Boost pro Minute   {stats.Used*60/stats.FuelTime:0}":"Keine Boostdaten");
        if(stats.Heat.Count==0)return;
        var heat=await Task.Run(()=>{
            var image=LastMatchGoals.DensityImage(stats.Heat.ToArray(),172);
            image.Freeze();
            return image;
        });
        if(frames==source && Equals(Players.SelectedItem,name))Heat.Source=heat;
    }
    void Stop(){timer.Stop();Play.Content="Abspielen";}
    void Toggle(object sender,RoutedEventArgs args)
    {
        if(timer.IsEnabled){Stop();return;}
        if(Seek.Value>=Seek.Maximum)Seek.Value=0;
        tick=Environment.TickCount64;
        timer.Start();
        Play.Content="Pause";
    }
    void Jump(double[] times,double lead)
    {
        if(times.Length==0)return;
        Stop();
        double from=times==lastSeries && Math.Abs(Seek.Value-lastSeek)<.01 ? lastEvent : Seek.Value;
        lastEvent=times.FirstOrDefault(t=>t>from+.01,times[0]);
        lastSeries=times;
        Seek.Value=lastSeek=Math.Max(0,lastEvent-lead);
    }
    void NextGoal(object sender,RoutedEventArgs args)=>Jump(goals,4);
    void NextCommit(object sender,RoutedEventArgs args)=>Jump(commits,1);
    void NextShot(object sender,RoutedEventArgs args)=>Jump(shots,2);
    void SeekChanged(object sender,RoutedPropertyChangedEventArgs<double> args)=>RenderFrame();
    void RenderFrame()
    {
        if(frames.Length==0)return;
        int lo=0, hi=frames.Length-1;
        while(lo<hi){int mid=(lo+hi+1)/2;if(frames[mid].Time<=Seek.Value)lo=mid;else hi=mid-1;}
        var f=frames[lo];
        Clock.Text=$"{TimeSpan.FromSeconds(f.Time):mm\\:ss} / {TimeSpan.FromSeconds(Seek.Maximum):mm\\:ss}";
        Actors.Children.Clear();
        void Marker(PitchPoint point, Brush color,string? label,bool chosen)
        {
            double x=350+point.Y/16,y=262-point.X/16;
            double radius=label==null?7:10;
            var dot=new Ellipse{Width=2*radius,Height=2*radius,Fill=color,Stroke=chosen?Brushes.Yellow:Brushes.White,StrokeThickness=chosen?4:1};
            Canvas.SetLeft(dot,x-radius);Canvas.SetTop(dot,y-radius);Actors.Children.Add(dot);
            if(label==null)return;
            var title=new TextBlock{Text=label,Foreground=Brushes.White,Background=Brushes.Black,FontSize=14,Padding=new Thickness(3),MaxWidth=190,TextTrimming=TextTrimming.CharacterEllipsis};
            title.Measure(new Size(190,40));
            Canvas.SetLeft(title,Math.Clamp(x-title.DesiredSize.Width/2,0,700-title.DesiredSize.Width));
            Canvas.SetTop(title,y<40?y+12:y-36);
            Actors.Children.Add(title);
        }
        foreach(var c in f.Cars)
            Marker(c.Position,c.Team==0?Brushes.DodgerBlue:Brushes.DarkOrange,c.Name+(c.Boost is double b?$" · {b:0}":""),Equals(c.Name,Players.SelectedItem));
        Marker(f.Ball,Brushes.White,null,false);
    }
}
