using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Path=System.IO.Path;

namespace RocketViewer;

public partial class AnalysisPanel : UserControl
{
    sealed record Event(DateTime at,string @event,JsonObject data);
    sealed record Match(string id,string player,string category,string mode,string result,DateTime at,
        int? playlist,string? arena,string? session,string? sharedSession,bool done,bool aborted,bool conflict,
        bool supplemented,DateTime[][]? gapTimes,bool? bot,bool rejoined,bool late,int gaps,double? seconds,double? active,double? sharedSeconds,
        JsonObject? stats,Event[] events)
    {
        public int? Stat(string field)=>GameCapture.Integer(stats,field);
        public string Quality=>conflict?"Konflikt":gaps>0?"Lücke":stats==null||session==null?"Unvollständig":aborted?"Abbruch":!done?"Laufend":"Ohne Befund";
    }
    sealed record Session(string player,string session_id,DateTime? started_at,DateTime? ended_at,bool? uncertain);
    sealed record Page(Match[] matches,Session[] sessions,int? next);
    sealed record Row(DateTime Datum,string Spieler,string Team,string Typ,string Art,int? Playlist,string? Arena,string Ergebnis,
        string Qualität,int? Tore,int? Schüsse,int? Vorlagen,int? Paraden,int? Punkte,int? Kontakte,int? Demos,string Dauer,string Aktiv,string Bots,string Wiedereintritt);
    sealed record Preset(string[] options,DateTime? start,DateTime? end,string count);
    readonly Dictionary<Row,Match> byRow=new(ReferenceEqualityComparer.Instance);
    readonly List<Match> matches=[];
    readonly Dictionary<string,Preset> presets=new();
    readonly List<ComboBox> inputs=[];
    readonly WidgetBoard board=new("analyse");
    readonly string file=Path.Combine(Settings.Root,"filter.json");
    readonly HttpClient client=new(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(35)};
    Session[] sessions=[];
    Match[] visible=[];
    Settings settings=new();
    bool simulation,changing;
    int? next;
    int generation;
    string? focused;
    string? focusSession;
    public AnalysisPanel()
    {
        InitializeComponent();
        Cards.Children.Add(board);
        void Choice(params string[] labels){
            var box=new ComboBox{ItemsSource=labels,SelectedIndex=0,MinWidth=105,Margin=new Thickness(0,0,6,6)};
            inputs.Add(box); Filters.Children.Add(box);
            box.SelectionChanged+=(_,_)=>{if(!changing)Apply();};
        }
        Choice("Beide","Spieler 1","Spieler 2");
        Choice("Wettkampf & Casual","Ranked","Casual","Turnier","Training","Freies Spiel");
        Choice("Alle Spielarten","Team","Duell","Einzel");
        Choice("Alle Ergebnisse","Sieg","Niederlage","Offen");
        Choice("Alle Aufnahmen","Ohne Befund","Lücke","Abbruch","Konflikt","Unvollständig","Laufend","Ohne Abbrüche","Bot erkannt","Wiedereintritt","Später Beitritt (Hinweis)");
        Choice("Geladener Zeitraum","Heute","Gestern","7 Tage","30 Tage","90 Tage");
        Choice("Alle Playlists");
        Choice("Alle Sessions");
        Choice("Alle Team-Sessions");
        Chart.ItemsSource=new[]{"Siegquote nach Uhrzeit","Ballkontakte","Tor-Heatmap (Torfront)","Tore nach Tag","Tore nach Woche","Tore nach Monat","Torursprung (Draufsicht)"};
        Chart.SelectedIndex=0;
        try{
            foreach(var pair in JsonSerializer.Deserialize<Dictionary<string,Preset>>(File.ReadAllText(file))??new())presets[pair.Key]=pair.Value;
            Saved.ItemsSource=presets.Keys.ToArray();
        }catch(Exception e)when(e is IOException or JsonException or UnauthorizedAccessException){}
        Point? drag=null;
        Plot.PreviewMouseLeftButtonDown+=(_,e)=>{if(e.OriginalSource is Shape or Canvas){drag=e.GetPosition(Plot);Plot.CaptureMouse();}};
        Plot.MouseMove+=(_,e)=>{if(drag is Point a){var p=e.GetPosition(Plot);Plot.ScrollToHorizontalOffset(Plot.HorizontalOffset+a.X-p.X);Plot.ScrollToVerticalOffset(Plot.VerticalOffset+a.Y-p.Y);drag=p;}};
        Plot.MouseLeftButtonUp+=(_,_)=>{drag=null;Plot.ReleaseMouseCapture();};
    }
    internal void UpdateTrends(Settings current, bool simulate, JsonArray recent) =>
        Trends.Update(current, simulate ? "simulation" : "real", recent);

    internal void RefreshNames(Settings current){
        settings=current;
        board.SetNames(current);
        changing=true;
        int choice=Ix(0);
        inputs[0].ItemsSource=new[]{"Beide",current.NameFor("spieler1"),current.NameFor("spieler2")};
        inputs[0].SelectedIndex=Math.Max(0,choice);
        changing=false;
        Options(); Apply();
    }
    internal void Configure(Settings current,bool sim){
        generation++; settings=current; simulation=sim;matches.Clear();sessions=[];next=null;
        Pinned.Text=""; focused=focusSession=null; Reset(); Options(); Apply();Status.Text="Aktualisieren, um Daten zu laden.";
    }
    internal async void Open(string? match=null,string? session=null){
        focused=match; focusSession=session;
        if(match!=null||session!=null){Reset();Pinned.Text="";}
        int id=++generation;
        if(match!=null||session!=null)await Task.Delay(1800);
        if(id==generation)await Fetch(false,false);
    }
    async void Reload(object s,RoutedEventArgs e)=>await Fetch(false,false);
    async void Next(object s,RoutedEventArgs e)=>await Fetch(true,false);
    async void All(object s,RoutedEventArgs e)=>await Fetch(false,true);
    async Task Fetch(bool append,bool all){
        int request=++generation;
        try{
            int? offset=append?next:0;
            var list=append?new List<Match>(matches):new List<Match>();
            var history=sessions;
            while(offset!=null){
                Status.Text=$"Lade ab Match {offset+1} …";
                using var msg=new HttpRequestMessage(HttpMethod.Get,settings.Server.TrimEnd('/')+"/api/analysis?source="+(simulation?"simulation":"real")+"&offset="+offset);
                msg.Headers.Authorization=new("Bearer",settings.Token);
                using var res=await client.SendAsync(msg);
                res.EnsureSuccessStatusCode();
                var page=JsonSerializer.Deserialize<Page>(await res.Content.ReadAsStringAsync())??throw new JsonException();
                if(generation!=request)return;
                if(offset==0)history=page.sessions;
                list.AddRange(page.matches);
                offset=page.next;
                if(!all)break;
            }
            next=offset; sessions=history;
            matches.Clear(); matches.AddRange(list.DistinctBy(m=>(m.player,m.id)));
            Options();Apply();
            More.IsEnabled=next!=null;
            Status.Text=(simulation?"Simulation · ":"")+$"{matches.DistinctBy(m=>m.id).Count()} Matches geladen"+(next!=null?" · weitere verfügbar":"");
        }catch(Exception ex)when(ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or FormatException){
            if(request==generation)Status.Text="Analyse nicht erreichbar. Serverversion und Verbindung prüfen. Letzter Stand bleibt sichtbar.";
        }
    }
    string Pick(int n)=>inputs[n].SelectedItem as string??"";
    int Ix(int n)=>inputs[n].SelectedIndex;
    string SessionLabel(Session s)=>settings.NameFor(s.player)+" · "+(s.started_at?.ToLocalTime().ToString("g")??"Beginn offen")+" · "+s.session_id[..8];
    void Options(){
        changing=true;
        void Set(int n,string label,IEnumerable<string> options){
            string old=Pick(n); var items=options.Prepend(label).ToArray();
            inputs[n].ItemsSource=items;inputs[n].SelectedItem=items.Contains(old)?old:label;
        }
        Set(6,"Alle Playlists",matches.Where(m=>m.playlist!=null).Select(m=>m.playlist.ToString()!).Distinct());
        Set(7,"Alle Sessions",sessions.Select(SessionLabel));
        Set(8,"Alle Team-Sessions",matches.Where(m=>m.sharedSession?.Length==73).Select(m=>m.sharedSession!).Distinct().Select(k=>"Team "+k[..8]+" · "+k.Split('/').Last()[..8]));
        if(matches.FirstOrDefault(m=>m.id==focused)?.category is string type && type is "training" or "freeplay")inputs[1].SelectedIndex=type=="training"?4:5;
        if(focusSession!=null){
            inputs[7].SelectedIndex=1+Array.FindIndex(sessions,s=>s.session_id==focusSession&&s.player==settings.Player);
        }
        changing=false;
    }
    void Reset(){
        changing=true;foreach(var b in inputs)b.SelectedIndex=0;
        From.SelectedDate=Until.SelectedDate=null;Count.Clear();changing=false;
    }
    void ColumnMenu(object s,EventArgs e){
        Columns.Children.Clear();
        var menu=new ContextMenu();
        var b=new Button{Content="Spalten auswählen",ContextMenu=menu};
        b.Click+=(_,_)=>{menu.PlacementTarget=b;menu.IsOpen=true;};
        foreach(var col in Table.Columns){
            var item=new MenuItem{Header=col.Header,IsCheckable=true,IsChecked=col.Visibility==Visibility.Visible,StaysOpenOnClick=true};
            item.Click+=(_,_)=>col.Visibility=item.IsChecked?Visibility.Visible:Visibility.Collapsed;
            menu.Items.Add(item);
        }
        Columns.Children.Add(b);
    }
    void Pin(object s,RoutedEventArgs e){
        if(visible.Length==0)return;
        Pinned.Text=$"Vergleich · {visible.Min(m=>m.at).ToLocalTime():d} – {visible.Max(m=>m.at).ToLocalTime():d}\n"+Overview.Text;
    }
    void Clear(object s,RoutedEventArgs e){Pinned.Text="";focused=focusSession=null;Reset();Apply();}
    void Filter(object s,RoutedEventArgs e)=>Apply();
    void SaveFilter(object s,RoutedEventArgs e){
        if(Label.Text.Trim() is not {Length:>0} key)return;
        presets[key]=new(inputs.Select((b,i)=>i==0&&b.SelectedIndex>0?"Spieler "+b.SelectedIndex:b.SelectedItem?.ToString()??"").ToArray(),From.SelectedDate,Until.SelectedDate,Count.Text);
        try{Directory.CreateDirectory(Settings.Root);File.WriteAllText(file,JsonSerializer.Serialize(presets));Saved.ItemsSource=presets.Keys.ToArray();}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){Status.Text="Filter konnte nicht gespeichert werden.";}
    }
    void LoadFilter(object s,SelectionChangedEventArgs e){
        if(Saved.SelectedItem is not string key||!presets.TryGetValue(key,out var f))return;
        changing=true;Label.Text=key;
        for(int i=0;i<Math.Min(inputs.Count,f.options.Length);i++)inputs[i].SelectedIndex=i==0 ? f.options[i] switch {"Spieler 1"=>1,"Spieler 2"=>2,_=>0} : Math.Max(0,inputs[i].Items.IndexOf(f.options[i]));
        From.SelectedDate=f.start;Until.SelectedDate=f.end;Count.Text=f.count;changing=false;Apply();
    }
    static string Duration(double? seconds)=>seconds is >0?TimeSpan.FromSeconds(Math.Round(seconds.Value)).ToString("g"):"–";
    static string Num(double? n)=>n?.ToString("0.##")??"–";
    static string Rate(int a,int b)=>b==0?"–":(100d*a/b).ToString("0.#")+" %";
    void Apply(){
        var session=Ix(7)>0?sessions[Ix(7)-1]:null;
        focusSession=session?.session_id;
        var today=DateTime.Today;
        var first=Ix(5) switch{1=>today,2=>today.AddDays(-1),3=>today.AddDays(-6),4=>today.AddDays(-29),5=>today.AddDays(-89),_=>From.SelectedDate};
        var last=Ix(5)==2?today.AddDays(-1):Ix(5)>0?today:Until.SelectedDate;
        int max=int.TryParse(Count.Text,out int n)&&n>0?n:int.MaxValue;
        visible=matches.Where(m=>
            (Ix(0)==0||m.player=="spieler"+Ix(0)) &&
            (Ix(1)==0?m.category is not ("training" or "freeplay"):m.category==new[]{"","ranked","casual","turnier","training","freeplay"}[Ix(1)]) &&
            (Ix(2)==0||m.mode==Pick(2))&&(Ix(3)==0||m.result==Pick(3))&&
            (Ix(4) switch{0=>true,3=>m.aborted,7=>!m.aborted,8=>m.bot==true,9=>m.rejoined,10=>m.late,_=>m.Quality==Pick(4)})&&
            (first==null||m.at.ToLocalTime().Date>=first)&&(last==null||m.at.ToLocalTime().Date<=last)&&
            (Ix(6)==0||m.playlist.ToString()==Pick(6))&&(session==null||m.session==session.session_id&&m.player==session.player)&&
            (Ix(8)==0||m.sharedSession?.Length>10&&Pick(8)=="Team "+m.sharedSession[..8]+" · "+m.sharedSession.Split('/').Last()[..8]))
            .GroupBy(m=>m.player).SelectMany(g=>g.Take(max)).OrderByDescending(m=>m.at).ToArray();
        byRow.Clear();
        foreach(var m in visible){
            var row=new Row(m.at.ToLocalTime(),settings.NameFor(m.player),LiveMatchState.TeamLabel(m.Stat("TeamNum")) ?? "Unbekannt",m.category switch{"ranked"=>"Ranked","casual"=>"Casual","turnier"=>"Turnier","training"=>"Training",_=>"Freies Spiel"},m.mode,m.playlist,m.arena,m.result,m.Quality,
                m.Stat("Goals"),m.Stat("Shots"),m.Stat("Assists"),m.Stat("Saves"),m.Stat("Score"),m.Stat("Touches"),m.Stat("Demos"),
                Duration(m.seconds),Duration(m.active),m.bot==true?"Ja":"–",m.rejoined?"Ja":"–");
            byRow[row]=m;
        }
        Table.ItemsSource=byRow.Keys.ToList();
        string duration=session==null?"":SessionLabel(session)+" · "+(session.ended_at==null?"Ende offen":Duration((session.ended_at-session.started_at)?.TotalSeconds))+(session.uncertain==true?" · Ende unsicher":"")+"\n";
        SessionInfo.Text=duration+$"{visible.DistinctBy(m=>m.id).Count()} Matches · {visible.Where(m=>!m.done).DistinctBy(m=>m.id).Count()} ohne Abschluss · gemeinsame beobachtete Zeit {Duration(visible.DistinctBy(m=>m.id).Sum(m=>m.sharedSeconds))}";
        if(session!=null){
            var sessionRows=matches.Where(m=>m.session==session.session_id&&m.player==session.player).ToArray();
            SessionInfo.Text+=$"\nMatchzeit {Duration(sessionRows.Where(m=>m.category is not ("training" or "freeplay")).Sum(m=>m.seconds))} · Aktiv {Duration(sessionRows.Where(m=>m.category is not ("training" or "freeplay")).Sum(m=>m.active))} · Training / Freies Spiel {Duration(sessionRows.Where(m=>m.category is "training" or "freeplay").Sum(m=>m.seconds))}";
        }
        var content=new Dictionary<string,string>();
        var summaries=new List<string>();
        foreach(string slot in Settings.Slots){
            var rows=visible.Where(m=>m.player==slot&&m.done).ToArray();
            int wins=rows.Count(m=>m.result=="Sieg"),losses=rows.Count(m=>m.result=="Niederlage");
            string prefix=slot=="spieler1"?"1 · ":"2 · ";
            content[prefix+"Matches"]=rows.Length.ToString();content[prefix+"Siegquote"]=Rate(wins,wins+losses);
            content[prefix+"Siege"]=wins.ToString();content[prefix+"Niederlagen"]=losses.ToString();
            var shots=rows.Where(m=>m.Stat("Shots")!=null&&m.Stat("Goals")!=null).ToArray();
            content[prefix+"Trefferquote"]=Rate(shots.Sum(m=>m.Stat("Goals"))??0,shots.Sum(m=>m.Stat("Shots"))??0);
            foreach(var (field,title) in new[]{("Goals","Tore"),("Score","Punkte"),("Shots","Schüsse"),("Saves","Paraden"),("Assists","Vorlagen"),("Demos","Demos"),("Touches","Kontakte")}){
                var known=rows.Where(m=>m.Stat(field)!=null).ToArray();
                var values=known.Select(m=>m.Stat(field)!.Value).Order().ToArray();
                var timed=known.Where(m=>m.seconds>0).ToArray();
                content[prefix+title]=values.Length==0?"–":values.Sum().ToString();
                content[prefix+title+" Ø"]=values.Length==0?"–":Num(values.Average());
                content[prefix+title+" Median"]=values.Length==0?"–":Num((values[(values.Length-1)/2]+(double)values[values.Length/2])/2);
                content[prefix+title+" / min"]=timed.Length==0?"–":Num(60d*timed.Sum(m=>m.Stat(field))/timed.Sum(m=>m.seconds));
                content[prefix+title+" Min / Max"]=values.Length==0?"–":values.First()+" / "+values.Last();
            }
            if(rows.Length==0)continue;
            int Run(string result){
                int best=0,run=0;
                foreach(var m in rows){run=m.result==result?run+1:0;best=Math.Max(best,run);}
                return best;
            }
            string Split(string type){
                var subset=rows.Where(m=>m.mode==type&&m.result!="Offen").ToList();
                return type+" "+Rate(subset.Count(m=>m.result=="Sieg"),subset.Count);
            }
            int assists=rows.Where(m=>m.mode=="Team").SelectMany(m=>m.events).Count(e=>e.@event=="GoalScored"&&e.data["Assister"]?["PlayerSlot"]?.ToString()==slot&&e.data["Scorer"]?["PlayerSlot"]?.ToString()==(slot=="spieler1"?"spieler2":"spieler1"));
            summaries.Add($"{settings.NameFor(slot)} · Ø Tore {content[prefix+"Tore Ø"]} · Ø Punkte {content[prefix+"Punkte Ø"]} · {wins} Siege · {losses} Niederlagen · {rows.Length-wins-losses} offen · längste Serie {Run("Sieg")} Siege / {Run("Niederlage")} Niederlagen\n{Split("Team")} · {Split("Einzel")} · {Split("Duell")} · {assists} erfasste Vorlagen füreinander");
        }
        board.Update(session==null?"Zeitraum":"Session",content,"1 · Matches","1 · Siegquote","1 · Tore Ø","2 · Matches","2 · Siegquote","2 · Tore Ø");
        Overview.Text=string.Join("\n",summaries);
        if(focused!=null){
            var item=byRow.Where(x=>x.Value.id==focused).OrderByDescending(x=>x.Value.player==settings.Player).FirstOrDefault().Key;
            if(item!=null){Table.SelectedItem=item;Timeline.IsExpanded=true;focused=null;}
        }
        Draw();
    }
    void Details(object s,MouseButtonEventArgs e){Timeline.IsExpanded=true;Timeline.BringIntoView();}
    void Compare(object s,SelectionChangedEventArgs e){
        if(Events==null)return;
        var selected=Table.SelectedItems.OfType<Row>().Where(byRow.ContainsKey).Select(r=>byRow[r]).ToArray();
        Comparison.Text=string.Join("\n",selected.Select(m=>$"{m.at.ToLocalTime():g} · {settings.NameFor(m.player)} · {LiveMatchState.TeamLabel(m.Stat("TeamNum")) ?? "Team unbekannt"} · {m.result} · {m.Stat("Goals")?.ToString()??"–"} Tore · {m.Stat("Shots")?.ToString()??"–"} Schüsse · {m.Stat("Saves")?.ToString()??"–"} Paraden · {m.Stat("Assists")?.ToString()??"–"} Vorlagen · {m.Stat("Demos")?.ToString()??"–"} Demos · {m.Stat("Touches")?.ToString()??"–"} Kontakte · {m.Stat("Score")?.ToString()??"–"} Punkte · {m.gaps} erkannte Zeitlücken"));
        foreach(var m in selected){
            if(m.supplemented)Comparison.Text+="\nFehlende Werte aus der zweiten Aufnahme ergänzt.";
            foreach(var gap in m.gapTimes??[])Comparison.Text+=$"\nAufzeichnungslücke {gap[0].ToLocalTime():T} – {gap[1].ToLocalTime():T}";
        }
        Events.ItemsSource=selected.SelectMany(m=>m.events.Where(ev=>ev.@event!="GoalScored" || LiveEventFeed.IsGoal(ev.data)).Select(ev=>ev.at.ToLocalTime().ToString("HH:mm:ss")+"   "+settings.NameFor(m.player)+"   "+
        (LiveEventFeed.From("", new DateTimeOffset(ev.at).ToString("O"), ev.@event, ev.data, settings.Player, "", settings:settings)?.Text ?? Title(ev))+
        (LiveEventFeed.GoalSpeedKmh(ev.data) is double kmh ? $" · {kmh:0.0} km/h" : ""))).ToList();
        Draw();
    }
    static string Title(Event e)=>e.@event switch{
        "GoalScored"=>"Tor","BallHit"=>"Ballkontakt","PlayerJoined"=>"Beitritt","PlayerLeft"=>"Austritt",
        "MatchEnded"=>"Matchende","MatchDestroyed"=>"Match verlassen","RoundStarted"=>"Rundenstart",
        "CountdownBegin"=>"Countdown","CrossbarHit"=>"Lattentreffer","MatchPaused"=>"Pause","MatchUnpaused"=>"Fortsetzung",
        "StatfeedEvent"=>"Statistikereignis","MatchCreated"=>"Match erstellt","MatchInitialized"=>"Match bereit",
        "GoalReplayStart"=>"Torwiederholung","GoalReplayEnd"=>"Wiederholung beendet","GoalReplayWillEnd"=>"Ende der Wiederholung",
        "PodiumStart"=>"Siegerehrung",_=>"Spielereignis"};
    private static IReadOnlyList<(double X, double Y, bool BlueGoal)> ShotOrigins(Match match, string slot, int? team, bool ownOnly)
    {
        if (team is not (0 or 1)) return [];
        var points = new List<(double, double, bool)>();
        CaptureRecord? hit = null;
        DateTime? lastGoal = null;
        foreach (var item in match.events.OrderBy(row => row.at))
        {
            var record = new CaptureRecord(new DateTimeOffset(item.at).ToString("O"), "", item.@event, item.data, match.id);
            if (item.@event == "BallHit") { hit = record; continue; }
            if (item.@event is "RoundStarted" or "GoalReplayStart") { hit = null; continue; }
            if (item.@event != "GoalScored" || !LiveEventFeed.IsGoal(item.data) ||
                (lastGoal.HasValue && (item.at - lastGoal.Value).TotalMilliseconds < 1200)) continue;
            lastGoal = item.at;
            var scorer = item.data["Scorer"] as JsonObject;
            if (GameCapture.Integer(scorer, "TeamNum") != team ||
                ownOnly && GameCapture.Str(scorer, "PlayerSlot") != slot) continue;
            if (GoalHeatmapData.ShotContact(record, hit) is not JsonObject origin ||
                origin["X"] is not JsonValue sideways || !sideways.TryGetValue<double>(out double x) ||
                origin["Y"] is not JsonValue longitudinal || !longitudinal.TryGetValue<double>(out double y) ||
                !double.IsFinite(x) || !double.IsFinite(y)) continue;
            double direction = team == 0 ? 1 : -1;
            points.Add((Math.Clamp(.5 + direction * y / 10240, 0, 1),
                Math.Clamp(.5 - direction * x / 8192, 0, 1), false));
        }
        return points;
    }

    void ZoomChanged(object s,RoutedPropertyChangedEventArgs<double> e){if(Map!=null)Map.LayoutTransform=new ScaleTransform(Zoom.Value,Zoom.Value);}
    void ChartChange(object s,SelectionChangedEventArgs e)=>Draw();
    void Draw(){
        if(Map==null||Chart.SelectedIndex<0)return;
        Map.Children.Clear();
        if (ShotScope is not null) ShotScope.Visibility = Chart.SelectedIndex == 6 ? Visibility.Visible : Visibility.Collapsed;
        if (GoalSide is not null) GoalSide.Visibility = Chart.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        if (GoalTeamInfo is not null) GoalTeamInfo.Visibility = Chart.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        var rows=Table.SelectedItems.Count>0?Table.SelectedItems.OfType<Row>().Where(byRow.ContainsKey).Select(r=>byRow[r]).ToArray():visible.Where(m=>m.done).ToArray();
        void Box(double x,double y,double w,double h,double value,string tip){
            var r=new System.Windows.Shapes.Rectangle{Width=w,Height=h,Fill=new SolidColorBrush(Color.FromRgb(52,164,235)),Opacity=.14+.86*Math.Clamp(value,0,1),ToolTip=tip};
            Canvas.SetLeft(r,x);Canvas.SetTop(r,y);Map.Children.Add(r);
        }
        void Text(double x,double y,string text){
            var t=new TextBlock{Text=text,FontSize=12};Canvas.SetLeft(t,x);Canvas.SetTop(t,y);Map.Children.Add(t);
        }
        if(Chart.SelectedIndex==0){
            Legend.Text="Lokale Startzeit · hellere Felder zeigen höhere Siegquoten je Spieleraufzeichnung. Leere Felder haben kein bekanntes Ergebnis.";
            for(int i=0;i<24;i++)Text(40+i*24,3,i.ToString());
            for(int j=0;j<7;j++)Text(5,35+j*37,new[]{"Mo","Di","Mi","Do","Fr","Sa","So"}[j]);
            foreach(var group in rows.Where(m=>m.result!="Offen").GroupBy(m=>(m.at.ToLocalTime().Hour,((int)m.at.ToLocalTime().DayOfWeek+6)%7))){
                int wins=group.Count(m=>m.result=="Sieg");var (hour,day)=group.Key;
                Box(36+hour*24,25+day*37,22,35,(double)wins/group.Count(),$"{hour} Uhr · {wins} von {group.Count()} gewonnen");
            }
        }else if(Chart.SelectedIndex==2){
            string perspective = Ix(0) switch { 1 => "spieler1", 2 => "spieler2", _ => settings.Player };
            var groups = rows.GroupBy(m => m.id).ToArray();
            var matchIds = groups.Select(group => group.Key).ToHashSet();
            var withTeams = matches.Where(match => matchIds.Contains(match.id)).ToArray();
            var teams = withTeams.Where(match => match.player == perspective)
                .ToDictionary(match => match.id, match => match.Stat("TeamNum"));
            int filter = GoalSide?.SelectedIndex ?? 0;
            var goals = groups.SelectMany(group =>
            {
                var hits = group.Select(match => GoalHeatmapData.Points(match.events
                    .Where(e => e.@event == "GoalScored").Select(e => new GoalSample(new DateTimeOffset(e.at), e.data))))
                    .OrderByDescending(points => points.Count).First();
                int? team = teams.GetValueOrDefault(group.Key);
                return hits.Where(hit => filter switch
                {
                    1 => hit.BlueGoal,
                    2 => !hit.BlueGoal,
                    3 => LiveMatchState.IsTeamGoal(team, hit.BlueGoal) == true,
                    4 => LiveMatchState.IsTeamGoal(team, hit.BlueGoal) == false,
                    _ => true
                });
            }).ToArray();
            if (GoalTeamInfo is not null)
            {
                var summary = Settings.Slots.Select(slot =>
                {
                    var played = withTeams.Where(match => match.player == slot).ToArray();
                    if (played.Length == 0) return null;
                    return settings.NameFor(slot) + ": " + (groups.Length == 1
                        ? LiveMatchState.TeamLabel(played[0].Stat("TeamNum")) ?? "Team unbekannt"
                        : $"{played.Count(match => match.Stat("TeamNum") == 0)} Blau · {played.Count(match => match.Stat("TeamNum") == 1)} Orange" +
                            (played.Any(match => match.Stat("TeamNum") is not (0 or 1))
                                ? $" · {played.Count(match => match.Stat("TeamNum") is not (0 or 1))} unbekannt" : ""));
                }).OfType<string>();
                GoalTeamInfo.Text = string.Join("    |    ", summary);
            }
            int unknown = groups.Count(group => teams.GetValueOrDefault(group.Key) is not (0 or 1));
            string relative = filter is 3 or 4 ? $" · Sicht von {settings.NameFor(perspective)}" +
                (unknown > 0 ? $" · {unknown} ohne Teamzuordnung ausgefiltert" : "") : "";
            Legend.Text = $"{goals.Length} bestätigte Treffer · {groups.Length} ausgewählte Matches · Blick vom Spielfeld{relative}";
            if(goals.Length == 0) Text(16,24,"Keine bestätigten Torpositionen für diese Auswahl.");
            else{
                var heat = new Image { Source = LastMatchGoals.DensityImage(goals), Width = 580, Height = 208, Stretch = Stretch.Fill };
                Canvas.SetLeft(heat,25); Canvas.SetTop(heat,24); Map.Children.Add(heat);
            }
        }else if(Chart.SelectedIndex==6){
            string slot = Ix(0) switch { 1 => "spieler1", 2 => "spieler2", _ => settings.Player };
            bool ownOnly = ShotScope?.SelectedIndex == 1;
            var groups = rows.GroupBy(m => m.id).ToArray();
            var points = groups.SelectMany(group =>
            {
                int? team = matches.FirstOrDefault(m => m.id == group.Key && m.player == slot)?.Stat("TeamNum");
                return group.Select(match => ShotOrigins(match, slot, team, ownOnly))
                    .OrderByDescending(found => found.Count).First();
            }).ToArray();
            Legend.Text = $"{(ownOnly ? "Eigene Tore" : "Teamtore")} · Sicht von {settings.NameFor(slot)} · {points.Length} eindeutig zugeordnete Ballkontakte aus {groups.Length} Matches";
            if (points.Length == 0) Text(16, 24, "Keine eindeutig zugeordneten Schussorte für diese Auswahl.");
            else
            {
                var heat = new Image { Source = LastMatchGoals.DensityImage(points, 172), Width = 340, Height = 272, Stretch = Stretch.Fill };
                Canvas.SetLeft(heat, 145); Canvas.SetTop(heat, 12); Map.Children.Add(heat);
                void Field(Shape shape, double x, double y)
                {
                    shape.SetResourceReference(Shape.StrokeProperty, "Muted");
                    Canvas.SetLeft(shape, x); Canvas.SetTop(shape, y); Map.Children.Add(shape);
                }
                Field(new Rectangle { Width = 340, Height = 272, RadiusX = 12, RadiusY = 12 }, 145, 12);
                Field(new Line { X1 = 315, X2 = 315, Y1 = 12, Y2 = 284 }, 0, 0);
                Field(new Ellipse { Width = 38, Height = 38 }, 296, 129);
                Text(37, 132, "Eigenes Tor");
                Text(499, 132, "Gegnertor");
            }
        }else if(Chart.SelectedIndex==1){
            var points=rows.DistinctBy(m=>m.id).SelectMany(m=>m.events).Where(e=>e.@event=="BallHit")
                .Select(e=>e.data["Ball"]?["Location"]).Where(p=>p?["X"]!=null&&p["Y"]!=null)
                .Select(p=>(x:p!["X"]!.GetValue<double>(),y:p["Y"]!.GetValue<double>())).ToArray();
            Legend.Text=$"{points.Length} Positionen · gesamtes Match, eine Quelle je Match · X horizontal, Y vertikal · Skala nach beobachteter Ausdehnung";
            double scale=Math.Max(1,points.Select(p=>Math.Max(Math.Abs(p.x),Math.Abs(p.y))).DefaultIfEmpty().Max());
            var cells=points.GroupBy(p=>((int)(15+14.99*p.x/scale),(int)(15-14.99*p.y/scale))).ToList();
            foreach(var cell in cells)Box(165+cell.Key.Item1*10,cell.Key.Item2*10,10,10,(double)cell.Count()/cells.Max(c=>c.Count()),cell.Count()+" Ereignisse");
            if(points.Length==0)Text(16,24,"Keine Positionsdaten für diese Auswahl.");
        }else{
            Legend.Text="Durchschnittliche Tore je Spieleraufzeichnung · nur bekannte Werte · Zeitraum im Tooltip";
            DateTime Period(DateTime d)=>Chart.SelectedIndex switch{4=>d.AddDays(-((int)d.DayOfWeek+6)%7),5=>new DateTime(d.Year,d.Month,1),_=>d};
            var periods=rows.Where(m=>m.Stat("Goals")!=null).GroupBy(m=>Period(m.at.ToLocalTime().Date)).OrderBy(g=>g.Key).ToArray();
            double max=Math.Max(1,periods.Select(g=>g.Average(m=>m.Stat("Goals")!.Value)).DefaultIfEmpty().Max());
            double w=600d/Math.Max(periods.Length,1);
            for(int i=0;i<periods.Length;i++){
                var g=periods[i];double avg=g.Average(m=>m.Stat("Goals")!.Value),h=245*avg/max;
                Box(12+i*w,265-h,w*.92,h+1,.9,$"{g.Key:d} · {avg:N2} Tore · {g.Count()} Werte");
                if(i%Math.Max(1,(int)Math.Ceiling(75/w))==0)Text(12+i*w,270,g.Key.ToString("dd.MM.yy"));
            }
        }
    }
}
