using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace RocketViewer;

public sealed class WidgetBoard : DockPanel
{
    public sealed record Tile(string Key,int Width=1,int Height=1);
    public sealed class Layouts
    {
        public Dictionary<string,List<Tile>> Profiles { get; set; } = new();
        public Dictionary<string,string> Auto { get; set; } = new();
    }
    readonly Layouts layouts;
    readonly string file;
    readonly ComboBox profiles = new(){ MinWidth=108 };
    readonly ComboBox catalog = new(){ MinWidth=136, DisplayMemberPath="Label", SelectedValuePath="Key" };
    Settings names=new();
    internal void SetNames(Settings settings)
    {
        names=settings;
        if(current=="")return;
        RefreshCatalog();
        Render();
    }
    void RefreshCatalog()
    {
        var selected=catalog.SelectedValue;
        catalog.ItemsSource=data.Keys.Select(key=>new {Key=key,Label=names.WidgetLabel(key)}).ToArray();
        catalog.SelectedValue=selected;
        if(catalog.SelectedIndex<0)catalog.SelectedIndex=0;
    }
    readonly TextBox name = new(){ Width=105, ToolTip="Profilname" };
    readonly CheckBox locked = new(){ Content="Sperren", IsChecked=true };
    readonly Grid grid = new();
    readonly WrapPanel tools = new();
    readonly Dictionary<string,TextBlock> values = new();
    string context="", current="";
    string[] defaults = [];
    Dictionary<string,string> data = new();
    int columns;
    bool updating;

    public WidgetBoard() : this("live") {}
    internal WidgetBoard(string area)
    {
        file=Path.Combine(Settings.Root,"layouts-"+area+".json");
        try { layouts=JsonSerializer.Deserialize<Layouts>(File.ReadAllText(file)) ?? new(); }
        catch(Exception e) when(e is IOException or JsonException or UnauthorizedAccessException){layouts=new();}
        var top=new StackPanel();
        SetDock(top,Dock.Top);
        Children.Add(top);
        var row=new WrapPanel();
        top.Children.Add(row);
        top.Children.Add(tools);
        row.Children.Add(profiles);
        row.Children.Add(locked);
        row.Children.Add(new TextBlock{VerticalAlignment=VerticalAlignment.Center,Text="  Layout bearbeiten durch Entsperren"});
        tools.Children.Add(name);
        void Action(string title,Action click)
        {
            var b=new Button{Content=title,Margin=new Thickness(2)};
            b.Click+=(_,_)=>click();
            tools.Children.Add(b);
        }
        Action("Neu",()=>Create(false));
        Action("Kopie",()=>Create(true));
        Action("Löschen",()=>{
            if(current=="Standard" || MessageBox.Show("Profil löschen?",current,MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
            layouts.Profiles.Remove(current);
            foreach(var k in layouts.Auto.Where(x=>x.Value==current).Select(x=>x.Key).ToList())layouts.Auto.Remove(k);
            Choose("Standard");
        });
        Action("Zurücksetzen",()=>{layouts.Profiles[current]=Default(); Save(); Render();});
        tools.Children.Add(catalog);
        Action("Hinzufügen",()=>{
            if(catalog.SelectedValue is string key && !Tiles.Any(x=>x.Key==key)){Tiles.Add(new(key));Save();Render();}
        });
        Children.Add(grid);
        profiles.SelectionChanged+=(_,_)=>{if(!updating && profiles.SelectedItem is string p)Choose(p);};
        locked.Checked+=(_,_)=>Render();
        locked.Unchecked+=(_,_)=>Render();
        SizeChanged+=(_,_)=>{if(Columns!=columns)Render();};
    }

    int Columns=>Math.Clamp((int)(ActualWidth/155),1,8);
    List<Tile> Tiles=>layouts.Profiles[current];
    List<Tile> Default()=>defaults.Select(k=>new Tile(k)).ToList();
    void Create(bool copy)
    {
        string p=name.Text.Trim();
        if(p.Length==0||layouts.Profiles.ContainsKey(p))return;
        layouts.Profiles[p]=copy ? new(Tiles) : Default();
        name.Clear(); Choose(p);
    }
    void Save()
    {
        try {
            Directory.CreateDirectory(Settings.Root);
            File.WriteAllText(file+".tmp",JsonSerializer.Serialize(layouts));
            File.Move(file+".tmp",file,true);
        } catch(Exception e) when(e is IOException or UnauthorizedAccessException){ToolTip="Layout konnte nicht gespeichert werden.";}
    }
    void Choose(string p)
    {
        updating=true;
        current=p;
        profiles.ItemsSource=layouts.Profiles.Keys.ToArray();
        profiles.SelectedItem=p;
        layouts.Auto[context]=p;
        updating=false;
        Save(); Render();
    }
    internal void Update(string situation,Dictionary<string,string> content,params string[] initial)
    {
        data=content;
        if(context!=situation){
            defaults=initial;
            context=situation;
            RefreshCatalog();
            layouts.Profiles.TryAdd("Standard",Default());
            Choose(layouts.Auto.TryGetValue(context,out var p)&&layouts.Profiles.ContainsKey(p)?p:"Standard");
            return;
        }
        foreach(var (key,t) in values)t.Text=data.GetValueOrDefault(key,"–");
    }
    void Render()
    {
        if(current=="")return;
        bool edit=locked.IsChecked!=true;
        tools.Visibility=edit?Visibility.Visible:Visibility.Collapsed;
        grid.Children.Clear();grid.ColumnDefinitions.Clear();grid.RowDefinitions.Clear();values.Clear();
        columns=Columns;
        for(int i=0;i<columns;i++)grid.ColumnDefinitions.Add(new());
        HashSet<(int,int)> occupied=new();
        foreach(var tile in Tiles){
            int w=Math.Min(columns,tile.Width),h=tile.Height;
            int x=0,y=0;
            while(x+w>columns || occupied.Contains((x,y)) || Enumerable.Range(x,w).Any(c=>occupied.Contains((c,y)))){
                if(++x==columns){x=0;y++;}
            }
            for(int i=x;i<x+w;i++)for(int j=y;j<y+h;j++)occupied.Add((i,j));
            while(grid.RowDefinitions.Count<y+h)grid.RowDefinitions.Add(new(){Height=new GridLength(edit?110:74)});
            var box=new Border{Margin=new Thickness(3),Padding=new Thickness(8),CornerRadius=new CornerRadius(4)};
            box.SetResourceReference(Border.BorderBrushProperty, "Line");
            box.BorderThickness=new Thickness(1);
            var stack=new StackPanel();
            stack.Children.Add(new TextBlock{Text=names.WidgetLabel(tile.Key),FontSize=12,TextTrimming=TextTrimming.CharacterEllipsis,ToolTip=names.WidgetLabel(tile.Key)});
            var value=new TextBlock{Text=data.GetValueOrDefault(tile.Key,"–"),FontSize=23,FontWeight=FontWeights.SemiBold};
            values[tile.Key]=value;
            stack.Children.Add(new Viewbox{Height=34+(h-1)*40,Stretch=Stretch.Uniform,HorizontalAlignment=HorizontalAlignment.Left,Child=value});
            if(edit){
                box.Cursor=Cursors.SizeAll;box.AllowDrop=true;
                box.MouseMove+=(_,e)=>{if(e.LeftButton==MouseButtonState.Pressed)DragDrop.DoDragDrop(box,tile.Key,DragDropEffects.Move);};
                box.Drop+=(_,e)=>{
                    var key=e.Data.GetData(DataFormats.StringFormat) as string;
                    var item=Tiles.Find(t=>t.Key==key);
                    if(item==null||item==tile)return;
                    int index=Tiles.IndexOf(tile);
                    Tiles.Remove(item);Tiles.Insert(index,item);Save();Render();
                };
                var bar=new StackPanel{Orientation=Orientation.Horizontal};
                void Button(string caption,Tile? replace){
                    var b=new Button{Content=caption,Padding=new Thickness(6,1,6,1),Margin=new Thickness(2)};
                    b.Click+=(_,_)=>{if(replace==null)Tiles.Remove(tile);else Tiles[Tiles.IndexOf(tile)]=replace; Save();Render();};
                    bar.Children.Add(b);
                }
                Button("↔",tile with{Width=tile.Width%3+1});
                Button("↕",tile with{Height=tile.Height%2+1});
                Button("×",null);stack.Children.Add(bar);
            }
            box.Child=stack;
            Grid.SetRow(box,y);Grid.SetColumn(box,x);Grid.SetColumnSpan(box,w);Grid.SetRowSpan(box,h);
            grid.Children.Add(box);
        }
    }
}
