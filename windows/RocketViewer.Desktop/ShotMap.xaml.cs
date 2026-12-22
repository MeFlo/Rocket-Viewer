using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace RocketViewer;

public partial class ShotMap : UserControl
{
    ShotOrigin[] points=[];
    Dictionary<string,int?> teams=new();
    string slot="",name="";
    public ShotMap(){ InitializeComponent(); Draw(); }
    internal void Update(IEnumerable<ShotOrigin> data,Dictionary<string,int?> sides,string player,string label)
    {
        points=ShotOrigin.Unique(data);
        teams=sides; slot=player; name=label;
        Draw();
    }
    void Changed(object sender,SelectionChangedEventArgs e)=>Draw();
    void Draw()
    {
        if(Markers==null)return;
        var selected=points.Where(p=>Scope.SelectedIndex switch{
            1=>p.Slot==slot,
            2=>teams.GetValueOrDefault(p.Match)==p.Team,
            3=>teams.GetValueOrDefault(p.Match)==1-p.Team,
            _=>true
        }).ToArray();
        Coverage.Text=(Scope.SelectedIndex>0?name+" · ":"")+(selected.Length==0
            ?"Keine eindeutig zugeordneten Schussorte in dieser Auswahl."
            :$"{selected.Length} bestätigte Schussorte · letzter Ballkontakt des Torschützen");
        Density.Source=selected.Length==0?null:LastMatchGoals.DensityImage(selected.Select(p=>(p.X,p.Y,false)).ToArray(),172);
        Markers.Children.Clear();
        foreach(var p in selected){
            var dot=new Ellipse{Width=8,Height=8,Stroke=Brushes.White,StrokeThickness=1.2,
                Fill=p.Team==0?Brushes.DodgerBlue:Brushes.DarkOrange,
                ToolTip=$"{p.At.LocalDateTime:g} · {LiveMatchState.TeamLabel(p.Team)}"};
            Canvas.SetLeft(dot,p.X*400-4); Canvas.SetTop(dot,p.Y*320-4);
            Markers.Children.Add(dot);
        }
    }
}
