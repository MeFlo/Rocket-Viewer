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
        Density.Source=selected.Length==0?null:LastMatchGoals.DensityImage(selected.Select(p=>(p.X,p.Y,false)).ToArray(),172);
        Markers.Children.Clear();
        CombinedMarkers.Children.Clear();
        if(impacts!=null){
            var aligned=selected.Select(p=>p.TowardsRight).ToArray();
            CombinedDensity.Source=aligned.Length==0?null:LastMatchGoals.DensityImage(
                aligned.Select(p=>(p.X,p.Y,false)).ToArray(),172);
            foreach(var p in aligned){
                var marker=new Ellipse{Width=8,Height=8,Stroke=Brushes.White,StrokeThickness=1.2,Fill=Brushes.Turquoise};
                Canvas.SetLeft(marker,p.X*400-4);
                Canvas.SetTop(marker,p.Y*320-4);
                CombinedMarkers.Children.Add(marker);
            }
            var hits=impacts.Where(Includes).Select(p=>(p.X,p.Y,p.Team==1)).ToArray();
            FrontHeat.Source=hits.Length==0?null:LastMatchGoals.DensityImage(hits);
            FrontEmpty.Visibility=hits.Length==0?Visibility.Visible:Visibility.Collapsed;
            FrontCount.Text=hits.Length==1?"1 bestätigter Treffer":$"{hits.Length} bestätigte Treffer";
        }
        foreach(var p in selected){
            var dot=new Ellipse{Width=8,Height=8,Stroke=Brushes.White,StrokeThickness=1.2,
                Fill=p.Team==0?Brushes.DodgerBlue:Brushes.DarkOrange,
                ToolTip=$"{p.At.LocalDateTime:g} · {LiveMatchState.TeamLabel(p.Team)}"};
            Canvas.SetLeft(dot,p.X*400-4); Canvas.SetTop(dot,p.Y*320-4);
            Markers.Children.Add(dot);
        }
    }
}
