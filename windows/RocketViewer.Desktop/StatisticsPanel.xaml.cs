using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace RocketViewer;

public partial class StatisticsPanel : UserControl
{
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(8) };
    private static readonly (string Key, string Caption, string Raw)[] Metrics =
    [
        ("goals", "Tore", "Goals"), ("shots", "Schüsse", "Shots"), ("assists", "Vorlagen", "Assists"),
        ("saves", "Paraden", "Saves"), ("demolitions", "Demolierungen", "Demos"),
        ("points", "Punkte", "Score"), ("touches", "Ballkontakte", "Touches")
    ];
    private Settings? _settings;
    private bool _detailed;
    private string? _roundMatch;
    public bool Detailed
    {
        get => _detailed;
        set
        {
            _detailed = value;
            StatisticsScroll.VerticalScrollBarVisibility = value ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
            RoundContent.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            TrendContent.Visibility = TrendFilters.Visibility = MetricTiles.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            ComparisonTitle.Text = value ? "Spielervergleich" : "Gesamtübersicht";
        }
    }
    private string _source = "real";
    private JsonArray _recent = new(), _days = new(), _totals = new();
    private Replay[] _replays = [];
    private bool _includesReplays;
    private ReplayNames _aliases = new();
    internal void UpdateReplays(Settings settings, Replay[] library, ReplayNames aliases)
    {
        _replays = library;
        _aliases = aliases;
        _settings ??= settings;
        Render(true);
        if (IsVisible) _ = Load(false);
    }
    private JsonArray? _vehicles;
    private CancellationTokenSource? _request;
    private bool _ready;

    public StatisticsPanel()
    {
        InitializeComponent();
        _ready = true;
        IsVisibleChanged += (_, _) => { if (IsVisible) _ = Load(false); };
        Unloaded += (_, _) => _request?.Cancel();
    }

    internal void Update(Settings settings, string source, JsonArray recent)
    {
        bool newSource = _source != source || !ReferenceEquals(_settings, settings);
        _settings = settings;
        _source = source;
        _recent = recent;
        if (!Detailed)
        {
            LastGoals.Update(settings, source);
            if (newSource) _roundMatch = null;
            if (_roundMatch is null)
            {
                var previous = recent.OfType<JsonObject>().FirstOrDefault(match =>
                    (match["recordings"] as JsonArray)?.OfType<JsonObject>()
                        .Any(row => GameCapture.Str(row, "player") == settings.Player) == true &&
                    LiveMatchState.FinalRecording(match["recordings"] as JsonArray) is not null);
                var recording = (previous?["recordings"] as JsonArray)?.OfType<JsonObject>()
                    .FirstOrDefault(row => GameCapture.Str(row, "player") == settings.Player);
                var final = LiveMatchState.FinalRecording(previous?["recordings"] as JsonArray);
                var state = (final?["state"] ?? recording?["state"]) as JsonObject;
                var personal = (state?["Players"] as JsonArray)?.OfType<JsonObject>()
                    .FirstOrDefault(row => GameCapture.Str(row, "PlayerSlot") == settings.Player);
                string NumberOrDash(int team) => LiveMatchState.TeamScore(state, team)?.ToString() ?? "–";
                RoundOverview.Text = recording is null ? "Noch kein abgeschlossenes Match geladen." :
                    $"Blau {NumberOrDash(0)} : {NumberOrDash(1)} Orange · {LiveMatchState.TeamLabel(GameCapture.Integer(personal, "TeamNum")) ?? "Team unbekannt"}";
                RoundPerformance.Text = RoundMetrics(personal ?? Personal(recording?["state"] as JsonObject, settings.Player));
            }
            else if (recent.OfType<JsonObject>().FirstOrDefault(match =>
                GameCapture.Str(match, "match_guid") == _roundMatch)?["recordings"] is JsonArray combined)
            {
                var local = combined.OfType<JsonObject>().FirstOrDefault(row => GameCapture.Str(row, "player") == settings.Player);
                var final = LiveMatchState.FinalRecording(combined);
                if (local is not null && final?["state"] is JsonObject finalState &&
                    LiveMatchState.TeamScore(finalState, 0) is int blue && LiveMatchState.TeamScore(finalState, 1) is int orange)
                {
                    var player = Personal(finalState, settings.Player) ?? Personal(local["state"] as JsonObject, settings.Player);
                    int? team = GameCapture.Integer(player, "TeamNum");
                    var winners = combined.OfType<JsonObject>().Select(row => GameCapture.Integer(row, "winner"))
                        .Where(value => value is 0 or 1).Distinct().ToArray();
                    string result = winners.Length == 1 && team is 0 or 1 ? team == winners[0] ? "Sieg" : "Niederlage" : "Abgeschlossen";
                    string text = $"{result} · Blau {blue} : {orange} Orange · {LiveMatchState.TeamLabel(team) ?? "Team unbekannt"}";
                    if (GameCapture.Str(final, "player") != settings.Player) text += " · Endstand aus der zweiten Aufnahme";
                    RoundOverview.Text = text;
                    RoundPerformance.Text = RoundMetrics(player);
                    LastGoals.UpdateDescription(_roundMatch, text);
                }
            }
        }
        if(newSource) _tiles.SetNames(settings);
        string first = settings.NameFor("spieler1");
        string second = settings.NameFor("spieler2");
        PlayerOneColumn.Header = PlayerOneChoice.Content = first;
        PlayerTwoColumn.Header = PlayerTwoChoice.Content = second;
        PlayerOneLegend.Text = "● " + first;
        PlayerTwoLegend.Text = "● " + second;
        if (newSource) { _includesReplays = false; _vehicles = null; _totals = new(); _days = new(); Render(true); }
        if (IsVisible) _ = Load(newSource);
    }

    internal void RefreshNames(Settings settings)
    {
        _tiles.SetNames(settings);
        Update(settings,_source,_recent);
        Render(false);
    }

    internal void FinishMatch(string match, string description, JsonObject? personal, IEnumerable<CaptureRecord> records, IEnumerable<ShotOrigin> shots)
    {
        _roundMatch = match;
        RoundOverview.Text = description;
        RoundPerformance.Text = RoundMetrics(personal);
        LastGoals.Finish(match, description, records, shots, GameCapture.Integer(personal,"TeamNum"));
    }

    private static JsonObject? Personal(JsonObject? state, string slot) =>
        (state?["Players"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(row => GameCapture.Str(row, "PlayerSlot") == slot);

    private static string RoundMetrics(JsonObject? personal) => personal is null ? "" : string.Join("   ·   ",
        new[] { ("Goals", "Tore"), ("Shots", "Schüsse"), ("Saves", "Paraden"), ("Assists", "Vorlagen"),
            ("Demos", "Demolierungen"), ("Score", "Punkte") }.Select(metric =>
                $"{metric.Item2} {GameCapture.Integer(personal, metric.Item1)?.ToString() ?? "–"}"));

    internal void ThemeChanged()
    {
        if (_ready) Render(false);
    }

    private static string SelectedValue(ComboBox selector, string fallback) =>
        (selector.SelectedItem as ComboBoxItem)?.Tag as string ?? fallback;

    private async Task Load(bool reset)
    {
        if (!_ready || _settings is not { } settings || settings.Validate(requireAccount: false) is not null) return;
        _request?.Cancel();
        using var request = new CancellationTokenSource();
        _request = request;
        string period = Detailed ? SelectedValue(Range, "30") : "all";
        string category = Detailed ? SelectedValue(Category, "") : "";
        try
        {
            string query = $"api/statistics?source={_source}&days={period}" +
                (!_includesReplays && _source == "real" && category.Length == 0 && _replays.Length > 0 ? "&samples=1" : "") +
                (category.Length == 0 ? "" : $"&category={category}");
            using var message = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(settings.Server.TrimEnd('/') + "/"), query));
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.Token);
            using var response = await Http.SendAsync(message, request.Token);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                var fallback = FromRecent(_recent, period, category);
                _includesReplays = false;
                _vehicles = null;
                _days = fallback.Days;
                _totals = fallback.Totals;
                Status.Text = "Vorschau aus den letzten 30 Servermatches. Der vollständige Verlauf ist nach dem Serverupdate verfügbar.";
            }
            else
            {
                response.EnsureSuccessStatusCode();
                var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(request.Token)) as JsonObject;
                request.Token.ThrowIfCancellationRequested();
                _vehicles = body?["vehicles"] as JsonArray;
                _includesReplays = body?["includesReplays"]?.GetValue<bool>() == true;
                _days = body?["days"] as JsonArray ?? new JsonArray();
                _totals = body?["totals"] as JsonArray ?? new JsonArray();
                Status.Text = "Abgeschlossene und verlassene Matches. Unbekannte Ergebnisse bleiben bei der Siegquote außen vor.";
            }
            Render(reset);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            Status.Text = "Statistiken sind vorübergehend nicht erreichbar.";
            Render(reset);
        }
        finally { if (ReferenceEquals(_request, request)) _request = null; }
    }

    private readonly WidgetBoard _tiles=new();
    private static string CarName(string? body) => body switch
    {
        "body_grain" => "Fennec",
        "body_octane" => "Octane",
        null => "Ohne Fahrzeugdaten",
        _ => body
    };

    private void RenderVehicles(string players)
    {
        var rows = (_vehicles ?? new JsonArray()).OfType<JsonObject>()
            .Where(r => players == "both" || GameCapture.Str(r,"player") == players)
            .Select(r => new {
                Player = _settings?.NameFor(GameCapture.Str(r,"player")!) ?? GameCapture.Str(r,"player"),
                Car = CarName(GameCapture.Str(r,"body")),
                Matches = Number(r,"matches"), Wins = Number(r,"wins"), Losses = Number(r,"losses"),
                WinRate = ReadMetric(r,"winrate"), Goals = ReadMetric(r,"goals")
            }).OrderBy(r => r.Player).ThenByDescending(r => r.Matches).ThenBy(r => r.Car).ToArray();
        Vehicles.ItemsSource = rows;
        VehicleNote.Text = _vehicles == null ? "Fahrzeugdaten benötigen die aktuelle Serverversion." :
            rows.Length == 0 ? "Keine Spiele für diese Auswahl." :
            "Siegquote aus entschiedenen Spielen · Ø Tore aus Spielen mit erfassten Torwerten";
    }

    private void Render(bool reset)
    {
        var days = _days;
        var totals = _totals;
        ReplaySummary.Text = "";
        if (_includesReplays && _source == "real")
            ReplaySummary.Text = $"{totals.OfType<JsonObject>().Sum(row => Number(row, "replays") ?? 0)} Spielergebnisse mit Replay auf dem Server.";
        else if (_source == "real" && _settings != null && _replays.Length > 0 &&
            (!Detailed || SelectedValue(Category, "") == ""))
        {
            days = (JsonArray)_days.DeepClone();
            totals = (JsonArray)_totals.DeepClone();
            int count = ReplayStatistics.Merge(_replays, _settings, _aliases, _recent, totals, days,
                Detailed ? SelectedValue(Range, "30") : "all");
            ReplaySummary.Text = $"{count} zusätzliche Spielergebnisse aus lokalen Replays. Frühere Namen unter „Replays“ zuordnen.";
        }
        string key = SelectedValue(Metric, "goals"), players = SelectedValue(Players, "both");
        RenderVehicles(players);
        var lines = Settings.Slots.Where(slot => players == "both" || slot == players)
            .Select(slot =>
            {
                var points = days.OfType<JsonObject>().Where(row => GameCapture.Str(row, "player") == slot)
                    .Select(row =>
                    {
                        if (!DateOnly.TryParseExact(GameCapture.Str(row, "day"), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                            DateTimeStyles.None, out DateOnly day) || ReadMetric(row, key) is not double value) return null;
                        int count = GameCapture.Integer(row, "matches") ?? 0;
                        return new TrendPoint(day, value, count);
                    }).OfType<TrendPoint>().OrderBy(point => point.Day).ToArray();
                return new TrendLine(_settings?.NameFor(slot) ?? (slot == "spieler1" ? "Spieler 1" : "Spieler 2"),
                    (Brush)FindResource(slot == "spieler1" ? "Accent" : "SecondaryAccent"), points);
            }).ToArray();
        Chart.Data(lines, key == "winrate", reset);
        var first = totals.OfType<JsonObject>().FirstOrDefault(row => GameCapture.Str(row, "player") == "spieler1");
        var second = totals.OfType<JsonObject>().FirstOrDefault(row => GameCapture.Str(row, "player") == "spieler2");
        var comparison = new List<ComparisonRow>();
        foreach (var (id, label) in new[] { ("matches", "Matches"), ("wins", "Siege"), ("losses", "Niederlagen"), ("unknown", "Ohne Ergebnis") })
            comparison.Add(new ComparisonRow(label, Format(Number(first, id)), Format(Number(second, id))));
        comparison.Add(new ComparisonRow("Siegquote", Rate(first), Rate(second)));
        foreach (var (id, label, _) in Metrics)
            comparison.Add(new ComparisonRow(label + " · Ø / Median",
                Format(ReadMetric(first, id)) + " / " + Format(Number(first, id + "_median")),
                Format(ReadMetric(second, id)) + " / " + Format(Number(second, id + "_median"))));
        Comparison.ItemsSource = Detailed ? comparison : comparison.Where(row =>
            row.Label is "Matches" or "Siege" or "Niederlagen" or "Siegquote" or "Tore · Ø / Median").ToArray();
        if (!Detailed) return;
        if(MetricTiles.Children.Count==0)MetricTiles.Children.Add(_tiles);
        var content=new Dictionary<string,string>();
        foreach(var item in comparison){
            content["1 · "+item.Label]=item.First;
            content["2 · "+item.Label]=item.Second;
        }
        _tiles.Update(content,"1 · Matches","1 · Siegquote","2 · Matches","2 · Siegquote");
    }

    private static double? Number(JsonObject? row, string property)
    {
        if (row?[property] is not JsonValue data) return null;
        if (data.TryGetValue<double>(out double value) && double.IsFinite(value)) return value;
        return data.TryGetValue<int>(out int integer) ? integer : null;
    }
    private static double? ReadMetric(JsonObject? row, string key)
    {
        if (key == "matches") return Number(row, key);
        if (key == "winrate")
        {
            double wins = Number(row, "wins") ?? 0, losses = Number(row, "losses") ?? 0;
            return wins + losses > 0 ? 100 * wins / (wins + losses) : null;
        }
        return Number(row, key + "_samples") is double n && n > 0 ? Number(row, key) / n : null;
    }
    private static string Format(double? number) => number?.ToString("0.#") ?? "–";
    private static string Rate(JsonObject? row) => ReadMetric(row, "winrate") is double value ? $"{value:0.#} %" : "–";

    private void ScopeChanged(object sender, SelectionChangedEventArgs e) { if (_ready) _ = Load(true); }
    private void MetricChanged(object sender, SelectionChangedEventArgs e) { if (_ready) Render(true); }
    private void ResetZoom(object sender, RoutedEventArgs e) => Chart.ResetView();

    private sealed record ComparisonRow(string Label, string First, string Second);
    private sealed record Sample(string Player, string Day, int? Team, int? Winner, JsonObject? PlayerState);

    private static (JsonArray Days, JsonArray Totals) FromRecent(JsonArray matches, string period, string category)
    {
        var samples = new List<Sample>();
        var cutoff = int.TryParse(period, out int days) ? DateTimeOffset.UtcNow.AddDays(-days) : DateTimeOffset.MinValue;
        foreach (var match in matches.OfType<JsonObject>())
        {
            if (match["recordings"] is not JsonArray recordings) continue;
            var outcomes = recordings.OfType<JsonObject>().Select(row => GameCapture.Integer(row, "winner"))
                .Where(winner => winner is 0 or 1).Distinct().ToArray();
            int? winner = outcomes.Length == 1 ? outcomes[0] : null;
            foreach (var recording in recordings.OfType<JsonObject>())
            {
                if (GameCapture.Str(recording, "player") is not string player ||
                    GameCapture.Str(recording,"type") is "freeplay" or "training" ||
                    (!string.IsNullOrEmpty(category) && GameCapture.Str(recording, "type") != category) ||
                    !DateTimeOffset.TryParse(GameCapture.Str(recording, "ended") ?? GameCapture.Str(recording, "left"),
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out var end) || end < cutoff) continue;
                var own = ((recording["state"] as JsonObject)?["Players"] as JsonArray)?.OfType<JsonObject>()
                    .FirstOrDefault(p => GameCapture.Str(p, "PlayerSlot") == player);
                samples.Add(new Sample(player, end.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    GameCapture.Integer(own, "TeamNum"), winner, own));
            }
        }
        return (
            new JsonArray(samples.GroupBy(row => (row.Player, row.Day)).Select(group => Aggregate(group, group.Key.Player, group.Key.Day)).ToArray()),
            new JsonArray(samples.GroupBy(row => row.Player).Select(group => Aggregate(group, group.Key, null)).ToArray())
        );
    }

    private static JsonObject Aggregate(IEnumerable<Sample> values, string player, string? day)
    {
        var rows = values.ToArray();
        bool Known(Sample row) => row.Team is 0 or 1 && row.Winner is 0 or 1;
        var result = new JsonObject
        {
            ["player"] = player, ["day"] = day, ["matches"] = rows.Length,
            ["wins"] = rows.Count(row => Known(row) && row.Team == row.Winner),
            ["losses"] = rows.Count(row => Known(row) && row.Team != row.Winner),
            ["unknown"] = rows.Count(row => !Known(row)),
        };
        foreach (var (key, _, raw) in Metrics)
        {
            var numbers = rows.Select(row => Number(row.PlayerState, raw)).OfType<double>().Order().ToArray();
            result[key + "_samples"] = numbers.Length;
            if (numbers.Length == 0) continue;
            result[key] = numbers.Sum();
            result[key + "_median"] = (numbers[(numbers.Length - 1) / 2] + numbers[numbers.Length / 2]) / 2;
        }
        return result;
    }
}
