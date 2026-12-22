using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace RocketViewer;

public partial class ShotMap : UserControl
{
    ShotOrigin[] points=[];
    ShotOrigin[]? impacts;
    Dictionary<string,int?> teams=new();
    string slot="",name="";
    public ShotMap(){ InitializeComponent(); Draw(); }
    internal void Update(IEnumerable<ShotOrigin> data,Dictionary<string,int?> sides,string player,string label,
        IEnumerable<ShotOrigin>? goalImpacts=null)
    {
        points=ShotOrigin.Unique(data);
        impacts=goalImpacts==null?null:ShotOrigin.Unique(goalImpacts);
        CombinedColumn.Width=FrontColumn.Width=impacts==null?new GridLength(0):new GridLength(1,GridUnitType.Star);
        CombinedPanel.Visibility=FrontPanel.Visibility=impacts==null?Visibility.Collapsed:Visibility.Visible;
        teams=sides; slot=player; name=label;
        Draw();
    }
    private static Color SpeedColor(double speed)
    {
        double f=Math.Clamp(speed / 60,0,2);
        return f<1 ? Color.FromRgb(25,(byte)(95+150*f),(byte)(255-45*f))
                   : Color.FromRgb((byte)(25+230*(f-1)),(byte)(245-185*(f-1)),(byte)(210-155*(f-1)));
    }
    private ImageSource? Heat(IEnumerable<ShotOrigin> data, int height, bool aligned=false)
    {
        var items=data.Select(p=>(Point:aligned?p.TowardsRight:(p.X,p.Y), p.Speed)).ToArray();
        if(items.Length==0)return null;
        if(Mode.SelectedIndex!=1)
            return LastMatchGoals.DensityImage(items.Select(p=>(p.Point.X,p.Point.Y,false)).ToArray(),height);
        // Local weighted mean. Only opacity falls with distance from a measured point.
        const int width=216, radius=18;
        var weight=new double[width*height];
        var total=new double[weight.Length];
        foreach(var item in items)
        {
            if(item.Speed is not double speed)continue;
            int cx=(int)Math.Round(item.Point.X*(width-1)), cy=(int)Math.Round(item.Point.Y*(height-1));
            for(int y=Math.Max(0,cy-radius);y<=Math.Min(height-1,cy+radius);y++)
            for(int x=Math.Max(0,cx-radius);x<=Math.Min(width-1,cx+radius);x++)
            {
                double w=Math.Max(0,1-((x-cx)*(x-cx)+(y-cy)*(y-cy))/(double)(radius*radius));
                weight[y*width+x]+=w*w;
                total[y*width+x]+=speed*w*w;
            }
        }
        var pixels=new byte[weight.Length*4];
        for(int i=0;i<weight.Length;i++)
        {
            if(weight[i]<=0)continue;
            var c=SpeedColor(total[i]/weight[i]);
            pixels[4*i]=c.B; pixels[4*i+1]=c.G; pixels[4*i+2]=c.R;
            pixels[4*i+3]=(byte)(255*Math.Min(1,weight[i]));
        }
        return System.Windows.Media.Imaging.BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);
    }
    void Changed(object sender,SelectionChangedEventArgs e)=>Draw();
    void Draw()
    {
        if(Markers==null)return;
        bool Includes(ShotOrigin p) => Scope.SelectedIndex switch{
            1=>p.Slot==slot,
            2=>teams.GetValueOrDefault(p.Match)==p.Team,
            3=>teams.GetValueOrDefault(p.Match)==1-p.Team,
            _=>true
        };
        var selected=points.Where(Includes).ToArray();
        Coverage.Text=(Scope.SelectedIndex>0?name+" · ":"")+(selected.Length==0
            ?"Keine eindeutig zugeordneten Schussorte in dieser Auswahl."
            :$"{selected.Length} bestätigte Schussorte · letzter Ballkontakt des Torschützen");
        bool speedMode=Mode.SelectedIndex==1;
        Legend.Visibility=speedMode?Visibility.Visible:Visibility.Collapsed;
        Metrics.Text=selected.Length==0?"":$"Zur Tormitte · Ø {selected.Average(p=>p.DistanceMetres):0.0} m · längstes Tor {selected.Max(p=>p.DistanceMetres):0.0} m · Ø Winkel {selected.Average(p=>p.AngleDegrees):0}° (0° frontal, flach gemessen)";
        string Tip(ShotOrigin p)=>$"{p.At.LocalDateTime:g} · {LiveMatchState.TeamLabel(p.Team)}\n{p.DistanceMetres:0.0} m · {p.AngleDegrees:0}°"+(p.Speed is double speed?$" · {speed:0} km/h":"");
        Brush Fill(ShotOrigin p, Brush fallback)=>!speedMode?fallback:p.Speed is double speed?new SolidColorBrush(SpeedColor(speed)):Brushes.Gray;
        Density.Source=Heat(selected,172);
        Markers.Children.Clear();
        CombinedMarkers.Children.Clear();
        if(impacts!=null){
            CombinedDensity.Source=Heat(selected,172,true);
            foreach(var shot in selected){
                var p=shot.TowardsRight;
                var marker=new Ellipse{Width=8,Height=8,Stroke=Brushes.White,StrokeThickness=1.2,Fill=Fill(shot,Brushes.Turquoise),ToolTip=Tip(shot)};
                Canvas.SetLeft(marker,p.X*400-4);
                Canvas.SetTop(marker,p.Y*320-4);
                CombinedMarkers.Children.Add(marker);
            }
            var hits=impacts.Where(p=>Includes(p)&&(!speedMode||p.Speed!=null)).ToArray();
            FrontHeat.Source=Heat(hits,78);
            FrontEmpty.Visibility=hits.Length==0?Visibility.Visible:Visibility.Collapsed;
            FrontCount.Text=hits.Length==1?"1 bestätigter Treffer":$"{hits.Length} bestätigte Treffer";
        }
        foreach(var p in selected){
            var dot=new Ellipse{Width=8,Height=8,Stroke=Brushes.White,StrokeThickness=1.2,
                Fill=Fill(p,p.Team==0?Brushes.DodgerBlue:Brushes.DarkOrange),
                ToolTip=Tip(p)};
            Canvas.SetLeft(dot,p.X*400-4); Canvas.SetTop(dot,p.Y*320-4);
            Markers.Children.Add(dot);
        }
    }
}
