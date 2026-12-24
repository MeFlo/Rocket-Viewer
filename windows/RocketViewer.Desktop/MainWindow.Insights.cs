using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;

namespace RocketViewer;

public partial class MainWindow
{
    private static readonly HttpClient HistoryClient = new(new HttpClientHandler { AllowAutoRedirect=false })
        { Timeout=TimeSpan.FromSeconds(40) };
    private CancellationTokenSource? _insightRequest;
    private (string Server,string Player,bool Simulation)? _insightSource;
    private string? _finishedGames;
    private DateTime _updated;

    private void ChooseReplay(object sender,RoutedEventArgs e) => Select(ReplaysTab);
    private void OpenReplayLab(object sender,RoutedEventArgs e)
    {
        if (ReplayList.SelectedItem is not Replay replay)
        {
            Select(ReplaysTab);
            PlaybackStatus.Text="Wähle für die 2D-Analyse ein lokales Replay aus.";
            return;
        }
        Select(ReplayLabTab);
        string? preferred=ReplayStatistics.Assign(replay,_settings,_aliases)
            .Where(item=>item.Value==_settings.Player).Select(item=>replay.Players[item.Key].Name).FirstOrDefault();
        Lab.Open(replay,preferred,_library,_settings,_aliases);
    }

    private void CheckHistory(JsonArray matches)
    {
        string signature=string.Join("|",matches.OfType<JsonObject>()
            .Where(m=>m["recordings"] is JsonArray rows && rows.OfType<JsonObject>().Any(r=>r["ended"]!=null))
            .Select(m=>m["match_guid"]?.ToString()).Order());
        bool changed=_finishedGames!=null && signature!=_finishedGames;
        _finishedGames=signature;
        if(changed) RefreshInsights(force:true);
    }

    private void ReloadInsights(object sender,RoutedEventArgs e)=>RefreshInsights(force:true);
    private void ShowHistoryStatus(string text) =>
        ArenaStatus.Text=CalendarPanel.Status.Text=Coach.Status.Text=InsightStatus.Text=(_simulation?"Simulation · ":"")+text;

    private async void RefreshInsights(bool force=false)
    {
        if (_shutdown) return;
        var settings=_settings;
        var key=(settings.Server,settings.Player,_simulation);
        if (_insightSource!=key)
        {
            _insightSource=key;
            _finishedGames=null;
            _breakAdvisor=new();
            HideBreak();
            UpdateArenas(settings, [], resetPlayer:true);
            CalendarPanel.Update(settings,[]);
            Coach.Update(settings,[],_simulation);
            Performance.Update(settings,[]);
            SetPhaseGames([]);
            _updated=default;
        }
        if (!force && (_insightRequest!=null || DateTime.UtcNow-_updated<TimeSpan.FromMinutes(3))) return;
        _insightRequest?.Cancel();
        if (settings.Validate(false)!=null)
        {
            ShowHistoryStatus("Für die Historie zuerst den Server und den Spielertoken einrichten.");
            return;
        }
        using var request=new CancellationTokenSource();
        _insightRequest=request;
        string source=_simulation?"simulation":"real";
        try
        {
            ShowHistoryStatus("Spielverlauf wird geladen …");
            var all=new JsonArray();
            int offset=0;
            while(true)
            {
                using var msg=new HttpRequestMessage(HttpMethod.Get,
                    $"{settings.Server.TrimEnd('/')}/api/analysis?source={source}&offset={offset}");
                msg.Headers.Authorization=new("Bearer",settings.Token);
                using var res=await HistoryClient.SendAsync(msg,request.Token);
                res.EnsureSuccessStatusCode();
                var body=await res.Content.ReadAsStringAsync(request.Token);
                int? next=await Task.Run(()=>{
                    var page=JsonNode.Parse(body) as JsonObject ?? throw new JsonException();
                    var items=page["matches"] as JsonArray ?? throw new JsonException();
                    var rows=items.ToArray();
                    items.Clear();
                    foreach(var item in rows) all.Add(item);
                    return GameCapture.Integer(page,"next");
                },request.Token);
                request.Token.ThrowIfCancellationRequested();
                if(next==null) break;
                if(next<=offset) throw new JsonException();
                offset=next.Value;
                ShowHistoryStatus($"{offset} Spiele geladen …");
            }
            var (games,duo)=await Task.Run(()=>(CoachingMatch.Read(all),DuoGame.Read(all)),request.Token);
            request.Token.ThrowIfCancellationRequested();
            CalendarPanel.Update(settings,games);
            UpdateArenas(settings, games);
            Coach.Update(settings,games,_simulation);
            Performance.SetHistory(settings,duo);
            SetPhaseGames(all);
            _updated=DateTime.UtcNow;
            ShowHistoryStatus($"Stand {_updated.ToLocalTime():HH:mm} · Ohne Training, Abbrüche und widersprüchliche Ergebnisse");
        }
        catch(OperationCanceledException) when(request.IsCancellationRequested) { }
        catch(Exception ex) when(ex is HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException or FormatException)
        {
            if(!request.IsCancellationRequested)
            {
                ShowHistoryStatus("Spielverlauf nicht verfügbar. Serververbindung prüfen und erneut aktualisieren.");
                PhaseStatus.Text="Spielverlauf nicht verfügbar. Letzter Stand bleibt sichtbar.";
            }
        }
        finally { if(_insightRequest==request) _insightRequest=null; }
    }
}
