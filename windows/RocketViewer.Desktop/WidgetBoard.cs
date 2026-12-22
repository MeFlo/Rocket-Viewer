using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace RocketViewer;

// Fixed metrics for the overview and statistics. No saved layout or editing state.
public sealed class WidgetBoard : UniformGrid
{
    private Settings names = new();
    private readonly Dictionary<string,(TextBlock Label,TextBlock Value)> cells = new();

    public WidgetBoard() { Rows=1; }
    internal void SetNames(Settings settings)
    {
        names=settings;
        foreach(var (key,cell) in cells)
            cell.Label.Text=names.WidgetLabel(key);
    }

    internal void Update(Dictionary<string,string> data, params string[] keys)
    {
        if(cells.Count==0)
        {
            foreach(var key in keys)
            {
                var label=new TextBlock {Text=names.WidgetLabel(key),FontSize=12,TextWrapping=TextWrapping.Wrap};
                label.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
                var value=new TextBlock {FontSize=21,FontWeight=FontWeights.SemiBold};
                var stack=new StackPanel {Margin=new Thickness(5,4,5,10)};
                stack.Children.Add(label);
                stack.Children.Add(value);
                Children.Add(stack);
                cells.Add(key,(label,value));
            }
        }
        foreach(var (key,cell) in cells)cell.Value.Text=data.GetValueOrDefault(key,"–");
    }
}
