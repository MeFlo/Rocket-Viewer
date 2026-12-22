using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RocketViewer;

public partial class LastMatchGoals : UserControl
{
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(8) };
    private Settings? _settings;
    private string _source = "real";
    private string? _match;
    private string? _description;
    private ShotOrigin[] _localShots=[], _storedShots=[];
    private int? _team;
    private GoalSample[] _local = [];
    private GoalSample[] _stored = [];
    private int _revision;
    private bool _loading;
    private long _lastLoad = -12000;

    public LastMatchGoals()
    {
        InitializeComponent();
        FieldShots.Scope.Visibility=Visibility.Collapsed;
        IsVisibleChanged += (_, _) => { if (IsVisible) _ = Load(); };
        Render();
    }

    internal void Update(Settings settings, string source)
    {
        if (_source != source || (_settings is not null &&
            (_settings.Player != settings.Player || _settings.Server != settings.Server)))
        {
            _revision++;
            _match = _description = null;
            _local = _stored = [];
            _localShots=_storedShots=[]; _team=null;
            _lastLoad = -12000;
            Render();
        }
        _settings = settings;
        _source = source;
        if (IsVisible) _ = Load();
    }

    internal void UpdateDescription(string match, string description)
    {
        if (_match != match || _description == description) return;
        _description = description;
        MatchInfo.Text = description;
    }

    internal void Finish(string match, string description, IEnumerable<CaptureRecord> records,IEnumerable<ShotOrigin> shots,int? team)
    {
        _revision++;
        _match = match;
        _team=team; _localShots=shots.Where(p=>p.Match==match).ToArray(); _storedShots=[];
        _description = description;
        _local = records.Where(record => record.MatchGuid == match &&
            DateTimeOffset.TryParse(record.At, out _)).Select(record =>
                new GoalSample(DateTimeOffset.Parse(record.At), record.Data)).ToArray();
        _stored = [];
        _lastLoad = -12000;
        Render();
        if (IsVisible) _ = Load();
    }

    private async Task Load()
    {
        if (_loading || Environment.TickCount64 - _lastLoad < 8000 || _settings is not { } settings ||
            settings.Validate(requireAccount: false) is not null) return;
        _lastLoad = Environment.TickCount64;
        _loading = true;
        int revision = _revision;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                settings.Server.TrimEnd('/') + "/api/analysis?source=" + _source + "&offset=0");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.Token);
            using var response = await Http.SendAsync(request);
            if (!response.IsSuccessStatusCode || revision != _revision) return;
            if (JsonNode.Parse(await response.Content.ReadAsStringAsync())?["matches"] is not JsonArray matches ||
                revision != _revision) return;
            var rows = matches.OfType<JsonObject>().ToArray();
            var selected = rows.FirstOrDefault(row => GameCapture.Str(row, "player") == settings.Player &&
                (_match is not null ? GameCapture.Str(row, "id") == _match : GameCapture.Flag(row, "done")));
            if (selected is null) return;
            if (_match is null) _match = GameCapture.Str(selected, "id");
            if (_description is null && DateTimeOffset.TryParse(GameCapture.Str(selected, "at"), out var date))
                _description = $"Abgeschlossen am {date.ToLocalTime():g}";
            _team=GameCapture.Integer(selected["stats"] as JsonObject,"TeamNum")??_team;
            _storedShots=rows.Where(row=>GameCapture.Str(row,"id")==_match).SelectMany(row=>
                ShotOrigin.Extract((row["events"] as JsonArray??new JsonArray()).OfType<JsonObject>()
                    .Where(e=>e["data"] is JsonObject && DateTimeOffset.TryParse(GameCapture.Str(e,"at"),out _))
                    .OrderBy(e=>GameCapture.Str(e,"at"),StringComparer.Ordinal)
                    .Select(e=>new CaptureRecord(GameCapture.Str(e,"at")!,"",GameCapture.Str(e,"event")??"",(JsonObject)e["data"]!,_match)))).ToArray();
            GoalSample[] Samples(JsonObject recording) => (recording["events"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
                .Where(row => GameCapture.Str(row, "event") == "GoalScored" && row["data"] is JsonObject &&
                    DateTimeOffset.TryParse(GameCapture.Str(row, "at"), out _))
                .Select(row => new GoalSample(DateTimeOffset.Parse(GameCapture.Str(row, "at")!), (JsonObject)row["data"]!)).ToArray();
            _stored = rows.Where(row => GameCapture.Str(row, "id") == _match).Select(Samples)
                .OrderByDescending(samples => GoalHeatmapData.Points(samples).Count).FirstOrDefault() ?? [];
            Render();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { }
        finally { _loading = false; }
    }

    private void FitMaps(object sender, SizeChangedEventArgs e)
    {
        bool wide=e.NewSize.Width>=1000;
        FieldColumn.Width=wide ? new GridLength(1,GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(FieldShots,wide?1:0);
        Grid.SetRow(FieldShots,wide?0:1);
    }

    internal static BitmapSource DensityImage((double X, double Y, bool BlueGoal)[] points, int height = 78)
    {
        const int width = 216;
        const double radius = 11;
        double[] density = new double[width * height];
        double peak = 0;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            double value = 0;
            foreach (var hit in points)
            {
                double dx = x - hit.X * (width - 1), dy = y - hit.Y * (height - 1);
                value += Math.Exp(-(dx * dx + dy * dy) / (2 * radius * radius));
            }
            density[y * width + x] = value;
            peak = Math.Max(peak, value);
        }
        byte[] pixels = new byte[width * height * 4];
        for (int i = 0; i < density.Length; i++)
        {
            double strength = peak > 0 ? Math.Pow(density[i] / peak, .6) : 0;
            pixels[i * 4] = (byte)(190 - strength * 110);
            pixels[i * 4 + 1] = (byte)(100 + strength * 105);
            pixels[i * 4 + 2] = (byte)(40 + strength * 215);
            pixels[i * 4 + 3] = (byte)(32 + strength * 218);
        }
        return BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
    }

    private void Render()
    {
        if (FieldShots is null) return;
        string slot=_settings?.Player??"spieler1";
        FieldShots.Update(_localShots.Concat(_storedShots),new(){[_match??""]=_team},slot,_settings?.NameFor(slot)??"");
        var local=GoalHeatmapData.Points(_local);
        var server=GoalHeatmapData.Points(_stored);
        MatchInfo.Text=_description??"Das letzte abgeschlossene Match wird vom Server geladen.";
        bool known=_team is 0 or 1;
        bool leftBlue=!known || LiveMatchState.IsTeamGoal(_team,true)==true;
        void Draw(bool blue, string label, TextBlock title, TextBlock count, Image surface, Border frame, TextBlock empty)
        {
            var a=local.Where(p=>p.BlueGoal==blue).ToArray();
            var b=server.Where(p=>p.BlueGoal==blue).ToArray();
            var points=b.Length>=a.Length?b:a;
            title.Text=label;
            string target=blue?"Blaues Tor":"Oranges Tor";
            count.Text=$"{target} · {points.Length} {(points.Length==1?"Position":"Positionen")}";
            frame.SetResourceReference(Border.BorderBrushProperty,blue?"Accent":"SecondaryAccent");
            empty.Visibility=points.Length==0?Visibility.Visible:Visibility.Collapsed;
            surface.Source=points.Length==0?null:DensityImage(points);
        }
        Draw(leftBlue,known?"Tore deines Teams":"Treffer ins blaue Tor",OwnTitle,OwnCount,OwnHeat,OwnFrame,OwnEmpty);
        Draw(!leftBlue,known?"Tore der Gegner":"Treffer ins orange Tor",RivalTitle,RivalCount,RivalHeat,RivalFrame,RivalEmpty);
    }
}
