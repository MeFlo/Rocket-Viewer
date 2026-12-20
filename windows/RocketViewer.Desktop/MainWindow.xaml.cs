using System.ComponentModel;
using System.Globalization;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace RocketViewer;

public partial class MainWindow : Window
{
    private readonly Forms.NotifyIcon _tray;
    private readonly System.Drawing.Icon _trayIcon;
    private readonly DispatcherTimer _goalTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private Settings _settings = new();
    private ViewerClient? _client;
    private CancellationTokenSource? _cancellation;
    private Task? _running;
    private readonly LiveMatchState _ownMatch = new();
    private CaptureRecord? _own => _ownMatch.Snapshot;
    private JsonObject? _serverOwn;
    private JsonObject? _other;
    private JsonArray _recent = new();
    private readonly List<DisplayEvent> _localFeed = new();
    private readonly List<(DisplayEvent Item, long Ready)> _pendingCounters = new();
    private readonly DispatcherTimer _feedTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private IReadOnlyList<DisplayEvent> _remoteFeed = Array.Empty<DisplayEvent>();
    private string? _feedMatch;
    private string _feedVersion = "";
    private string? _counterMatch;
    private JsonObject? _previousCounters;
    private long _eventSequence;
    private bool _shutdown, _navigationLock, _manualNavigation, _simulation, _switching;
    private long _lastLiveRedraw;
    private string? _activeMatch;
    private JsonArray _performance=new();
    private string _serverStatus = "";

    public MainWindow(bool background)
    {
        InitializeComponent();
        _goalTimer.Tick += (_, _) => { GoalCard.Visibility = Visibility.Collapsed; _goalTimer.Stop(); };
        _feedTimer.Tick += (_, _) => FlushCounters();
        var trayMenu = new Forms.ContextMenuStrip();
        trayMenu.Items.Add("Rocket Viewer öffnen", null, (_, _) => Dispatcher.Invoke(ShowDashboard));
        trayMenu.Items.Add("Beenden", null, (_, _) => Dispatcher.InvokeAsync(Exit));
        using (var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/RocketViewer.ico")).Stream)
        using (var image = new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize))
            _trayIcon = (System.Drawing.Icon)image.Clone();
        _tray = new Forms.NotifyIcon
        {
            Text = "Rocket Viewer", Icon = _trayIcon,
            ContextMenuStrip = trayMenu, Visible = true
        };
        _tray.DoubleClick += (_, _) => Dispatcher.Invoke(ShowDashboard);
        Closing += OnClosing;
        try { if (File.Exists(Settings.Pathname)) _settings = Settings.Read(Settings.Pathname); }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            SettingsResult.Text = "Die gespeicherten Einstellungen konnten nicht gelesen werden.";
        }
        DisplaySettings();
        if (_settings.Validate(requireAccount: true) is null) _ = StartClient(false);
        else Select(SettingsTab);
        if (!background) ShowDashboard();
    }

    private void ShowDashboard()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_shutdown) return;
        e.Cancel = true;
        Hide();
    }

    private async void Exit()
    {
        if (_shutdown) return;
        _shutdown = true;
        await StopClient();
        _tray.Dispose();
        _trayIcon.Dispose();
        _feedTimer.Stop();
        Application.Current.Shutdown();
    }

    private void RefreshPlayerNames()
    {
        string first=_settings.NameFor("spieler1"), second=_settings.NameFor("spieler2");
        ((ComboBoxItem)Player.Items[0]).Content=first;
        ((ComboBoxItem)Player.Items[1]).Content=second;
        NameLabelOne.Text="Anzeigename für "+first;
        NameLabelTwo.Text="Anzeigename für "+second;
        System.Windows.Automation.AutomationProperties.SetName(PlayerOneName,NameLabelOne.Text);
        System.Windows.Automation.AutomationProperties.SetName(PlayerTwoName,NameLabelTwo.Text);
        _homeTiles.SetNames(_settings);
        LiveBoard.SetNames(_settings);
        Reports.RefreshNames(_settings);
        UpdateForm();
    }

    private void DisplaySettings()
    {
        RefreshPlayerNames();
        Player.SelectedIndex = _settings.Player == "spieler2" ? 1 : 0;
        PlayerOneName.Text = _settings.PlayerNames.GetValueOrDefault("spieler1") ?? "";
        PlayerTwoName.Text = _settings.PlayerNames.GetValueOrDefault("spieler2") ?? "";
        Server.Text = _settings.Server;
        Token.Password = _settings.Token;
        Account.Text = _settings.OwnAccount ?? "";
        InstallPath.Text = _settings.Installation;
        Playlists.Text = string.Join(Environment.NewLine, _settings.VerifiedPlaylists.OrderBy(p => p.Key)
            .Select(p => $"{p.Key}={p.Value}"));
        LightMode.IsChecked = _settings.LightTheme;
        Fullscreen.IsChecked = _settings.FullScreen;
        AutoStart.IsChecked = _settings.AutoStart;
        AutoViews.IsChecked = _settings.AutomaticViews;
        OwnGoals.IsChecked=_settings.OwnGoals;
        TeamGoals.IsChecked=_settings.TeamGoals;
        AgainstGoals.IsChecked=_settings.AgainstGoals;
        OtherGoals.IsChecked=_settings.OtherGoals;
        StreakNotice.IsChecked=_settings.StreakNotice;
        RecordNotice.IsChecked=_settings.RecordNotice;
        PerformanceNotice.IsChecked=_settings.PerformanceNotice;
        GoalAlerts.IsChecked = _settings.GoalNotice;
        ApplyAppearance();
    }

    private void ApplyAppearance()
    {
        string[] colors = _settings.LightTheme
            ? ["#F2F5FB", "#FFFFFF", "#19243A", "#415575", "#17458D", "#BBC9DE", "#9B4210", "#E1E9F7", "#D1E2FA"]
            : ["#10141C", "#1A2230", "#F1F5FC", "#B0BED1", "#88B5FF", "#3D4B63", "#FFC276", "#26334A", "#29436A"];
        string[] keys = ["Background", "Panel", "Foreground", "Muted", "Accent", "Line", "SecondaryAccent", "Hover", "Selection"];
        for (int i = 0; i < keys.Length; i++)
            Application.Current.Resources[keys[i]] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[i]));
        Analytics.ThemeChanged();
        WindowStyle = _settings.FullScreen ? WindowStyle.None : WindowStyle.SingleBorderWindow;
        WindowState = _settings.FullScreen ? WindowState.Maximized : WindowState.Normal;
    }

    private Settings FromForm()
    {
        string selected = Player.SelectedIndex == 1 ? "spieler2" : "spieler1";
        var accounts = new Dictionary<string, string>(_settings.Accounts);
        if (string.IsNullOrWhiteSpace(Account.Text)) accounts.Remove(selected);
        else accounts[selected] = Account.Text.Trim();
        var playlists = new Dictionary<int, string>();
        foreach (string line in Playlists.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] parts = line.Split('=', StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || !int.TryParse(parts[0], out int id) || id < 1 || id == 6 ||
                parts[1] is not ("ranked" or "casual" or "turnier" or "training" or "freeplay"))
                throw new InvalidDataException("Playlist erwartet als ID=casual, ID=ranked , ID=turnier, ID=training oder ID=freeplay. Private Matches bleiben gesperrt.");
            playlists[id] = parts[1];
        }
        return new Settings
        {
            Player = selected, Token = Token.Password.Trim(), Server = Server.Text.Trim(), Accounts = accounts,
            PlayerNames = ReadNames(), ConfigurationVersion = 1,
            VerifiedPlaylists = playlists, GamePort = _settings.GamePort, Installation = InstallPath.Text.Trim(),
            LightTheme = LightMode.IsChecked == true, FullScreen = Fullscreen.IsChecked == true,
            AutoStart = AutoStart.IsChecked == true, AutomaticViews = AutoViews.IsChecked == true,
            OwnGoals=OwnGoals.IsChecked==true,TeamGoals=TeamGoals.IsChecked==true,
            AgainstGoals=AgainstGoals.IsChecked==true,OtherGoals=OtherGoals.IsChecked==true,
            StreakNotice=StreakNotice.IsChecked==true,RecordNotice=RecordNotice.IsChecked==true,
            PerformanceNotice=PerformanceNotice.IsChecked==true,
            GoalNotice = GoalAlerts.IsChecked == true
        };
    }

    private Dictionary<string, string> ReadNames()
    {
        var names = new Dictionary<string, string>();
        if (Settings.DisplayName(PlayerOneName.Text) is string first) names["spieler1"] = first;
        if (Settings.DisplayName(PlayerTwoName.Text) is string second) names["spieler2"] = second;
        return names;
    }

    private async void SaveSettings(object sender, RoutedEventArgs e)
    {
        try
        {
            var input = FromForm();
            if (input.Validate(requireAccount: false) is string invalid)
            {
                SettingsResult.Text = invalid;
                return;
            }
            await StopClient();
            _settings = input;
            _settings.Save();
            _settings.ApplyAutoStart();
            ApplyAppearance();
            SettingsResult.Text = _settings.Validate(requireAccount: true) ?? "Gespeichert. Verbindung wird aufgebaut.";
            if (_settings.Validate(requireAccount: true) is null) await StartClient(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SettingsResult.Text = ex.Message;
        }
    }

    private void ImportConfig(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Filter = "Client-Konfiguration (JSON)|*.json", FileName = "client.json" };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            var imported = Settings.Read(picker.FileName);
            if (imported.Validate(requireAccount: false) is string invalid)
            {
                SettingsResult.Text = invalid;
                return;
            }
            imported.VerifiedPlaylists.Remove(6);
            if (imported.PlayerNames.Count == 0) imported.PlayerNames = ReadNames();
            _settings = imported;
            DisplaySettings();
            SettingsResult.Text = "Konfiguration geladen. Zum Übernehmen speichern.";
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            SettingsResult.Text = "Die Client-Konfiguration konnte nicht gelesen werden.";
        }
    }

    private void SelectInstall(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFolderDialog { Title = "Rocket-League-Ordner mit TAGame wählen" };
        if (picker.ShowDialog(this) == true) InstallPath.Text = picker.FolderName;
    }

    private void ConfigureGame(object sender, RoutedEventArgs e)
    {
        try
        {
            string path = GameSetup.Configure(InstallPath.Text.Trim(), _settings.GamePort);
            SettingsResult.Text = $"Stats API eingerichtet. Rocket League starten.\n{path}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            SettingsResult.Text = ex.Message;
        }
    }

    private async void ProbeAccount(object sender, RoutedEventArgs e)
    {
        string name = DisplayName.Text.Trim();
        if (name.Length == 0)
        {
            SettingsResult.Text = "Trage deinen Anzeigenamen aus dem Spiel ein.";
            return;
        }
        bool resume = _client is not null;
        bool simulation = _simulation;
        var button = (Button)sender;
        button.IsEnabled = false;
        SettingsResult.Text = "Warte auf dein Konto in der lokalen Stats API …";
        await StopClient();
        using var socket = new ClientWebSocket();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{_settings.GamePort}"), timeout.Token);
            while (await GameCapture.Receive(socket, timeout.Token) is { } packet)
            {
                if (GameCapture.Str(packet, "Event") != "UpdateState" ||
                    (packet["Data"] as JsonObject)?["Players"] is not JsonArray players) continue;
                var matching = players.OfType<JsonObject>().Where(p =>
                    string.Equals(GameCapture.Str(p, "Name"), name, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matching.Length == 1 && GameCapture.Str(matching[0], "PrimaryId") is string account)
                {
                    Account.Text = account;
                    var playerName = Player.SelectedIndex == 1 ? PlayerTwoName : PlayerOneName;
                    if (string.IsNullOrWhiteSpace(playerName.Text)) playerName.Text = GameCapture.Str(matching[0], "Name") ?? name;
                    SettingsResult.Text = "Konto gefunden. Zum Übernehmen speichern.";
                    return;
                }
            }
            SettingsResult.Text = "Die Stats API hat die Verbindung beendet.";
        }
        catch (OperationCanceledException) { SettingsResult.Text = "Kein eindeutiges Konto gefunden. Während eines Matches erneut versuchen."; }
        catch (WebSocketException) { SettingsResult.Text = "Stats API nicht erreichbar. Rocket League und den lokalen Port prüfen."; }
        finally
        {
            socket.Abort();
            button.IsEnabled = true;
            if (resume) await StartClient(simulation);
        }
    }

    private async void ToggleSimulation(object sender, RoutedEventArgs e)
    {
        try
        {
            var input = FromForm();
            if (input.Validate(requireAccount: false) is string invalid)
            {
                Diagnostics.Text = invalid;
                return;
            }
            await StopClient();
            _settings = input;
            await StartClient(!_simulation);
        }
        catch (InvalidDataException ex) { Diagnostics.Text = ex.Message; }
    }

    private void ToggleOffline(object sender, RoutedEventArgs e)
    {
        if (_client?.Simulation == true)
            OfflineButton.Content = _client.ToggleOffline() ? "Server wieder verbinden" : "Serverausfall simulieren";
    }

    private async Task StartClient(bool simulation)
    {
        if (_switching || _shutdown) return;
        _switching = true;
        try
        {
            await StopClient();
            _simulation = simulation;
            _seenGoals.Clear(); _lastTouch=null; _remoteGoal=false; GoalCard.Visibility=Visibility.Collapsed;
            SimulationButton.Content = simulation ? "Simulation beenden" : "Simulation starten";
            OfflineButton.IsEnabled = simulation;
            OfflineButton.Content = "Serverausfall simulieren";
            if (_settings.Validate(requireAccount: !simulation) is string invalid)
            {
                Diagnostics.Text = invalid;
                return;
            }
            Reports.Configure(_settings,simulation);
            RefreshPlayerNames();
            _ownMatch.Reset();
            _serverOwn = null;
            _other = null;
            _activeMatch = null;
            _recent = new JsonArray();
            _localFeed.Clear();
            _pendingCounters.Clear();
            _feedTimer.Stop();
            _remoteFeed = Array.Empty<DisplayEvent>();
            _feedMatch = _counterMatch = null;
            _previousCounters = null;
            RefreshFeed();
            ApplyHistory();
            var client = new ViewerClient(_settings, simulation);
            _client = client;
            _cancellation = new CancellationTokenSource();
            var token = _cancellation.Token;
            client.Recorded += record =>
            {
                long now = Environment.TickCount64;
                if (record.Event == "UpdateState" && now - Interlocked.Read(ref _lastLiveRedraw) < 200) return;
                Interlocked.Exchange(ref _lastLiveRedraw, now);
                Dispatcher.BeginInvoke(() => { if (_client == client) RecordArrived(record); });
            };
            _performance=new();
            client.Performance+=rows=>Dispatcher.BeginInvoke(()=>{if(_client==client)_performance=rows;});
            client.Status += status => Dispatcher.BeginInvoke(() => { if (_client == client) DrawStatus(status); });
            client.Live += data => Dispatcher.BeginInvoke(() => { if (_client == client) DrawRemote(data); });
            client.Matches += matches => Dispatcher.BeginInvoke(() => { if (_client == client) { _recent = matches; ApplyHistory(); } });
            _running = Task.Run(() => client.Run(token), token);
        }
        finally { _switching = false; }
    }

    private async Task StopClient()
    {
        var cancellation = _cancellation;
        var running = _running;
        _client = null;
        _cancellation = null;
        _running = null;
        if (cancellation is null) return;
        cancellation.Cancel();
        try { if (running is not null) await running; }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            Diagnostics.Text = ex is OperationCanceledException ? "Client beendet." : "Der Upload-Puffer konnte nicht vollständig geschrieben werden.";
        }
        finally { cancellation.Dispose(); }
    }

    private void RecordArrived(CaptureRecord record)
    {
        UpdateFeed(record);
        switch (record.Event)
        {
            case "UpdateState":
                _ownMatch.Update(record);
                if (record.OwnDisplayName is string name && _settings.PlayerNames.TryAdd(_settings.Player, name))
                {
                    var nameInput = _settings.Player == "spieler2" ? PlayerTwoName : PlayerOneName;
                    if (string.IsNullOrWhiteSpace(nameInput.Text)) nameInput.Text = name;
                    RefreshPlayerNames();
                    Analytics.RefreshNames(_settings);
                }
                if (!_ownMatch.Completed && _activeMatch != record.MatchGuid)
                {
                    _activeMatch = record.MatchGuid;
                    _manualNavigation = false;
                    if (IsVisible && _settings.AutomaticViews) Select(LiveTab);
                }
                break;
            case "MatchDestroyed":
            case "MatchEnded":
                if (_activeMatch != record.MatchGuid) break;
                if(record.Event=="MatchEnded" && record.MatchType is not ("training" or "freeplay"))NotifyResult(record);
                _ownMatch.End(record.MatchGuid, record.Event == "MatchEnded");
                _activeMatch = null;
                _lastTouch=null;
                if (IsVisible && _settings.AutomaticViews && !_manualNavigation) {Select(AnalysisTab);Reports.Open(record.MatchGuid);}
                break;
            case "SessionEnded":
                _ownMatch.SessionEnded();
                _activeMatch = null;
                _manualNavigation=false;
                if (IsVisible && _settings.AutomaticViews) {Select(AnalysisTab);Reports.Open(session:record.SessionId);}
                break;
            case "BallHit":
                _lastTouch=record;
                break;
            case "RoundStarted":
                _lastTouch=null;
                break;
            case "GoalScored" when _settings.GoalNotice:
                ShowGoal(record);
                break;
        }
        DrawLive();
    }

    private JsonObject? Baseline(string slot)=>_performance.OfType<JsonObject>().FirstOrDefault(p=>GameCapture.Str(p,"player")==slot);
    private void NotifyResult(CaptureRecord record)
    {
        if(_simulation)return;
        var player=FindPlayer(_own?.Data,_settings.Player);
        var baseline=Baseline(_settings.Player);
        var messages=new List<string>();
        if(GameCapture.Integer(player,"Goals") is int goals){
            if(_settings.PerformanceNotice && goals>=3)messages.Add($"Hattrick · {goals} Tore");
            if(_settings.RecordNotice && GameCapture.Integer(baseline,"best_goals") is int best && goals>best &&
                GameCapture.Str(baseline,"latest")!=record.MatchGuid)messages.Add($"Neuer Torrekord · {goals}");
        }
        if(_settings.StreakNotice && GameCapture.Integer(player,"TeamNum") is 0 or 1 &&
            GameCapture.Integer(player,"TeamNum")==GameCapture.Integer(record.Data,"WinnerTeamNum") &&
            GameCapture.Integer(baseline,"streak") is int run && run>=2 && GameCapture.Str(baseline,"latest")!=record.MatchGuid)
            messages.Add($"{run+1} Siege in Folge");
        if(messages.Count!=0)_tray.ShowBalloonTip(5000,"Rocket Viewer",string.Join(Environment.NewLine,messages),Forms.ToolTipIcon.Info);
    }
    private CaptureRecord? _lastTouch;
    private readonly HashSet<string> _seenGoals=new();
    private bool _remoteGoal;
    private void ShowGoal(CaptureRecord record,bool remote=false)
    {
        var scorer = record.Data["Scorer"] as JsonObject;
        int? own=GameCapture.Integer(FindPlayer(_own?.Data,_settings.Player),"TeamNum");
        int? team=GameCapture.Integer(scorer,"TeamNum");
        bool mine=GameCapture.Str(scorer,"PlayerSlot")==_settings.Player;
        if(!remote && !(mine?_settings.OwnGoals:team!=null&&own!=null?(team==own?_settings.TeamGoals:_settings.AgainstGoals):_settings.TeamGoals&&_settings.AgainstGoals))return;
        _remoteGoal=remote;
        var state=remote?_other?["state"] as JsonObject:_own?.Data;
        string player = (remote?"Anderes Match · ":"")+GoalPlayer(scorer);
        DrawGoalMap(record,remote,scorer);
        string speed = record.Data["GoalSpeed"] is JsonValue value && value.TryGetValue<double>(out double raw)
            ? $" · {raw * 0.036:0} km/h" : "";
        var game = state?["Game"] as JsonObject;
        int? time = GameCapture.Integer(game, "TimeSeconds");
        string clock = time is >= 0 ? $" · {time.Value / 60}:{time.Value % 60:00}" : "";
        string assist = (record.Data["Assister"] as JsonObject) is { } assister &&
            (GameCapture.Str(assister, "PlayerSlot") is not null || GameCapture.Integer(assister, "Participant") is not null)
            ? $" · Vorlage: {GoalPlayer(assister)}" : "";
        GoalText.Text = player + assist + clock + speed;
        GoalCard.Visibility = Visibility.Visible;
        if (SystemParameters.ClientAreaAnimation)
            GoalCard.BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 1, TimeSpan.FromMilliseconds(220))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            });
        _goalTimer.Stop();
        _goalTimer.Start();
    }

    private void DrawGoalMap(CaptureRecord goal,bool remote,JsonObject? scorer)
    {
        GoalMap.Children.Clear();GoalMap.Visibility=Visibility.Collapsed;
        static Point? Location(JsonNode? n){
            if(n?["X"] is not JsonValue x||n["Y"] is not JsonValue y||
                !x.TryGetValue<double>(out var a)||!y.TryGetValue<double>(out var b))return null;
            return new Point(90+Math.Clamp(b/5120,-1,1)*84,49-Math.Clamp(a/4096,-1,1)*43);
        }
        if(Location(goal.Data["ImpactLocation"]) is not Point end)return;
        GoalMap.Visibility=Visibility.Visible;
        GoalMap.ToolTip="Schematische Feldansicht · keine Flugbahn";
        void Dot(Point p,string brush){
            var circle=new System.Windows.Shapes.Ellipse{Width=9,Height=9};
            circle.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,brush);
            Canvas.SetLeft(circle,p.X-4.5);Canvas.SetTop(circle,p.Y-4.5);GoalMap.Children.Add(circle);
        }
        if(!remote && _lastTouch is {} hit && hit.MatchGuid==goal.MatchGuid &&
           hit.Data["Players"] is JsonArray {Count:1} players &&
           GameCapture.Integer(scorer,"Participant") is int id && id==GameCapture.Integer(players[0] as JsonObject,"Participant") &&
           id==GameCapture.Integer(goal.Data["BallLastTouch"]?["Player"] as JsonObject,"Participant") &&
           Location(hit.Data["Ball"]?["Location"]) is Point start)
        {
            var line=new System.Windows.Shapes.Line{X1=start.X,Y1=start.Y,X2=end.X,Y2=end.Y,StrokeDashArray=new System.Windows.Media.DoubleCollection{3,3}};
            line.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,"Muted");
            GoalMap.Children.Add(line);Dot(start,"Accent");
        }
        Dot(end,"SecondaryAccent");
    }

    private string GoalPlayer(JsonObject? player) => GameCapture.Str(player, "PlayerSlot") switch
    {
        "spieler1" => _settings.NameFor("spieler1"), "spieler2" => _settings.NameFor("spieler2"),
        _ => GameCapture.Integer(player, "Participant") is int number ? $"Teilnehmer {number}" : "Spieler im Match"
    };

    private void DrawStatus(ClientStatus status)
    {
        _serverStatus = status.Server;
        HeaderStatus.Text = $"{(_simulation ? "Simulation" : "Rocket League")}   ·   {status.Local}   ·   Server: {status.Server}";
        Diagnostics.Text = $"{status.Local}\nServer: {status.Server}\n{status.Packets:N0} Pakete pro Sekunde\n" +
            $"{status.Pending:N0} ausstehende Upload-Pakete · {status.Bytes/1048576d:N2} MiB · {status.Sent:N0} bestätigt\n{status.CaptureDecision}\n{status.Error}".TrimEnd();
        DrawLive();
    }

    private void UpdateFeed(CaptureRecord record)
    {
        if (record.MatchGuid is not string match) return;
        if (record.Event == "UpdateState")
        {
            if (_feedMatch != match)
            {
                _feedMatch = match;
                _localFeed.Clear();
                _pendingCounters.Clear();
                RefreshFeed();
            }
            var own = FindPlayer(record.Data, _settings.Player);
            if (_counterMatch == match && own is not null && _previousCounters is not null)
            {
                foreach (string field in new[] { "Shots", "Saves" })
                {
                    if (GameCapture.Integer(own, field) is not int now ||
                        GameCapture.Integer(_previousCounters, field) is not int before || now <= before) continue;
                    var item = LiveEventFeed.OwnCounter("counter-" + ++_eventSequence, record.At, field, now - before);
                    if (_localFeed.Any(entry => entry.Personal && entry.Kind == item.Kind &&
                        entry.Id.StartsWith("local-") && Math.Abs((item.Time - entry.Time).TotalMilliseconds) < 750))
                        continue;
                    _pendingCounters.Add((item, Environment.TickCount64 + 750));
                    _feedTimer.Start();
                }
            }
            _counterMatch = match;
            _previousCounters = own;
            return;
        }
        if (_feedMatch != match) return;
        var parsed = LiveEventFeed.From("local-" + ++_eventSequence, record.At, record.Event, record.Data,
            _settings.Player, "Mein Match", record.LocalDemolisherName, _settings);
        if (parsed is null) return;
        if (parsed.Personal && parsed.Kind is "shot" or "save")
        {
            int pending = _pendingCounters.FindIndex(entry => entry.Item.Kind == parsed.Kind &&
                Math.Abs((entry.Item.Time - parsed.Time).TotalMilliseconds) < 750);
            if (pending >= 0) _pendingCounters.RemoveAt(pending);
        }
        AddLocalFeed(parsed);
    }

    private void FlushCounters()
    {
        long now = Environment.TickCount64;
        foreach (var pending in _pendingCounters.Where(entry => entry.Ready <= now).ToArray())
        {
            AddLocalFeed(pending.Item, refresh: false);
            _pendingCounters.Remove(pending);
        }
        if (_pendingCounters.Count == 0) _feedTimer.Stop();
        RefreshFeed();
    }

    private void AddLocalFeed(DisplayEvent entry, bool refresh = true)
    {
        _localFeed.Add(entry);
        if (_localFeed.Count > 24) _localFeed.RemoveAt(0);
        if (refresh) RefreshFeed();
    }

    private void RefreshFeed()
    {
        bool shared = _feedMatch != null && _feedMatch == GameCapture.Str(_other, "matchGuid");
        var items = _localFeed.Concat(shared ? Array.Empty<DisplayEvent>() : _remoteFeed)
            .OrderByDescending(entry => entry.Time).ThenByDescending(entry => entry.Id, StringComparer.Ordinal).Take(18).ToArray();
        string version = string.Join('|', items.Select(entry => entry.Id));
        if (_feedVersion != version)
        {
            _feedVersion = version;
            LiveFeed.ItemsSource = items;
        }
        EmptyFeed.Visibility = items.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        FeedStatus.Text = items.Length == 0 ? "" : items.Length + " angezeigt";
    }

    private void DrawRemote(JsonArray data)
    {
        _serverOwn = data.OfType<JsonObject>().FirstOrDefault(p => GameCapture.Str(p, "player") == _settings.Player);
        _other = data.OfType<JsonObject>().FirstOrDefault(p => GameCapture.Str(p, "player") != _settings.Player);
        if(_settings.GoalNotice && _settings.OtherGoals && GameCapture.Flag(_other,"inMatch") &&
            GameCapture.Str(_other,"matchGuid") is string guid && guid!=_own?.MatchGuid && _other?["events"] is JsonArray events)
        {
            foreach(var goal in events.OfType<JsonObject>().Where(o=>GameCapture.Str(o,"event")=="GoalScored").Reverse())
            {
                if(GameCapture.Str(goal,"id") is not string key || !_seenGoals.Add(key) ||
                    !DateTimeOffset.TryParse(GameCapture.Str(goal,"at"),out var when) || Math.Abs((DateTimeOffset.UtcNow-when).TotalSeconds)>5 ||
                    goal["data"] is not JsonObject payload)continue;
                ShowGoal(new CaptureRecord(when.ToString("O"),"","GoalScored",payload,guid),true);
            }
        }
        _remoteFeed = (_other?["events"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
            .Select(row => LiveEventFeed.From("remote-" + GameCapture.Str(row, "id"), GameCapture.Str(row, "at"),
                GameCapture.Str(row, "event"), row["data"] as JsonObject, _settings.Player, "Anderes Match", settings:_settings))
            .OfType<DisplayEvent>().ToArray();
        RefreshFeed();
        DrawLive();
    }

    private void DrawLive()
    {
        string otherSlot = _settings.Player == "spieler1" ? "spieler2" : "spieler1";
        bool online = GameCapture.Flag(_other, "online") && _serverStatus == "Verbunden";
        bool active = GameCapture.Flag(_other, "inMatch") && online;
        JsonObject? otherState = _other?["state"] as JsonObject;
        bool useServer = !_ownMatch.IsFresh && GameCapture.Flag(_serverOwn, "inMatch") &&
            (!_ownMatch.Completed || GameCapture.Str(_serverOwn, "matchGuid") != _own?.MatchGuid);
        bool ownLive = _ownMatch.IsFresh || (useServer && _serverStatus == "Verbunden");
        JsonObject? ownState = (useServer ? _serverOwn?["state"] as JsonObject : _own?.Data)
            ?? _serverOwn?["state"] as JsonObject;
        string? ownMatch = useServer ? GameCapture.Str(_serverOwn, "matchGuid") : _own?.MatchGuid;
        bool sameMatch = LiveMatchState.SameMatch(ownMatch, GameCapture.Str(_other, "matchGuid"));
        bool shared = sameMatch && (ownLive || active);
        int? ownTeam = GameCapture.Integer(FindPlayer(ownState, _settings.Player), "TeamNum");
        int? otherTeam = GameCapture.Integer(FindPlayer(otherState, otherSlot), "TeamNum");
        LiveRelation.Text = shared
            ? ownTeam is not null && otherTeam is not null ? (ownTeam == otherTeam ? "Gemeinsames Teamspiel" : "Direktes Duell") : "Gemeinsames Match"
            : sameMatch ? "Gemeinsames Match · letzter Stand"
            : ownLive && active ? "Getrennte Matches" : ownLive || active ? "Ein Spieler im Match" : "Kein laufendes Match";
        var widgets=new Dictionary<string,string>();
        void ValuesFor(string slot, JsonObject? state)
        {
            string key=slot=="spieler1"?"1 · ":"2 · ";
            var p=FindPlayer(state,slot);
            foreach(var (field,title) in new[]{("Goals","Tore"),("Shots","Schüsse"),("Score","Punkte"),("Assists","Vorlagen"),("Saves","Paraden"),("Demos","Demos"),("Touches","Kontakte")})
                widgets[key+title]=GameCapture.Integer(p,field)?.ToString()??"–";
            var baseline=Baseline(slot);
            widgets[key+"Siegesserie"]=GameCapture.Integer(baseline,"streak")?.ToString()??"–";
            widgets[key+"Tore vs. Ø"]=GameCapture.Integer(p,"Goals") is int goals &&
                GameCapture.Integer(baseline,"goals_samples") is int count && count>0 && baseline?["goals"] is JsonValue g && g.TryGetValue<double>(out var sum)
                ?(goals-sum/count).ToString("+0.00;-0.00;0.00"):"–";
            widgets[key+"Spielstand"]=state==null?"–":Score(state);
            var game=state?["Game"] as JsonObject;
            widgets[key+"Zeit"]=GameCapture.Integer(game,"TimeSeconds") is int time?(GameCapture.Flag(game,"bOvertime")?"+":"")+$"{time/60}:{time%60:00}":"–";
            widgets[key+"Balltempo"]=game?["Ball"]?["Speed"] is JsonValue v && v.TryGetValue<double>(out var speed)?$"{speed*.036:0} km/h":"–";
        }
        ValuesFor(_settings.Player,ownState);
        ValuesFor(otherSlot,active?otherState:null);
        LiveBoard.Update(LiveRelation.Text,widgets,"1 · Punkte","1 · Kontakte","1 · Balltempo","2 · Punkte","2 · Kontakte","2 · Balltempo");
        DrawScoreboardLayout(sameMatch, ownLive, active, ownState, otherState);
        OpponentRun.Visibility = ownLive && _own?.OpponentRun is > 1 ? Visibility.Visible : Visibility.Collapsed;
        OpponentRun.Text = _own?.OpponentRun is int number ? $"Spiel {number} in Folge gegen dieselbe Gegnergruppe" : "";
        var goalState=_remoteGoal?otherState:ownState;
        GoalLiveScore.Text = goalState is not null ? $"Spielstand: {Score(goalState)}" : "";
        OwnPlayerTitle.Text = _settings.NameFor(_settings.Player);
        OtherPlayerTitle.Text = _settings.NameFor(otherSlot);
        OwnMatchStatus.Text = ownLive ? "Live" : ownState is null ? "Warte auf Matchdaten" : _ownMatch.Completed ? "Abgeschlossen" : "Letzter Stand";
        OtherMatchStatus.Text = active ? "Live" : otherState is null ? (online ? "Online" : "Offline") : "Letzter Stand";
        HomePlayers.Text = $"{OwnPlayerTitle.Text}: {(ownLive ? "Im Match" : _serverStatus)}\n" +
            $"{OtherPlayerTitle.Text}: {(active ? "Im Match" : online ? "Online" : "Offline oder unbekannt")}";
        DrawCard(ownState, _settings.Player, OwnScore, OwnClock, OwnStats, OwnMatchStatus.Text);
        DrawCard(otherState, otherSlot, OtherScore, OtherClock, OtherStats, OtherMatchStatus.Text);
    }

    private void DrawScoreboardLayout(bool sameMatch, bool ownLive, bool otherLive, JsonObject? own, JsonObject? other)
    {
        SharedScoreboard.Visibility = sameMatch ? Visibility.Visible : Visibility.Collapsed;
        var individual = sameMatch ? Visibility.Collapsed : Visibility.Visible;
        OwnScore.Visibility = OtherScore.Visibility = OwnClock.Visibility = OtherClock.Visibility = individual;
        GoalLiveScore.Visibility = individual;
        if (!sameMatch) return;

        JsonObject? preferred = ownLive || !otherLive ? own : other;
        JsonObject? alternate = ownLive || !otherLive ? other : own;
        var score = LiveMatchState.PreferCompleteScore(preferred, alternate);
        BlueScore.Text = LiveMatchState.TeamScore(score, 0)?.ToString("N0") ?? "–";
        OrangeScore.Text = LiveMatchState.TeamScore(score, 1)?.ToString("N0") ?? "–";
        SharedClock.Text = !ownLive && !otherLive ? "Letzter Stand"
            : Clock(preferred) ?? Clock(alternate) ?? "Spielzeit unbekannt";
    }

    private static JsonObject? FindPlayer(JsonObject? state, string slot) =>
        (state?["Players"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(p => GameCapture.Str(p, "PlayerSlot") == slot);

    private static void DrawCard(JsonObject? state, string slot, TextBlock score, TextBlock clock, TextBlock stats, string empty)
    {
        score.Text = Score(state);
        clock.Text = Clock(state) ?? "Spielzeit unbekannt";
        var player = FindPlayer(state, slot);
        stats.Text = player is null ? empty :
            $"Tore {Value(player, "Goals")}   ·   Schüsse {Value(player, "Shots")}   ·   Paraden {Value(player, "Saves")}\n" +
            $"Vorlagen {Value(player, "Assists")}   ·   Punkte {Value(player, "Score")}   ·   Ballkontakte {Value(player, "Touches")}";
    }

    private static string? Clock(JsonObject? state)
    {
        var game = state?["Game"] as JsonObject;
        return GameCapture.Integer(game, "TimeSeconds") is int seconds
            ? $"{seconds / 60}:{Math.Abs(seconds % 60):00}{(GameCapture.Flag(game, "bOvertime") ? " · Verlängerung" : "")}"
            : null;
    }

    private static string Value(JsonObject? obj, string key) => GameCapture.Integer(obj, key)?.ToString("N0") ?? "–";
    private static string Score(JsonObject? data)
    {
        return $"{LiveMatchState.TeamScore(data, 0)?.ToString("N0") ?? "–"} : {LiveMatchState.TeamScore(data, 1)?.ToString("N0") ?? "–"}";
    }

    private readonly WidgetBoard _homeTiles=new("start");
    private void AnalyzeMatch(object sender,System.Windows.Input.MouseButtonEventArgs e)
    {
        if(History.SelectedItem is not MatchRow match)return;
        Select(AnalysisTab);Reports.Open(match.Id);
    }

    private int _formCount;
    private void FormSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if(RecentForm.Capacity(e.NewSize.Width)!=_formCount) UpdateForm();
    }

    private void UpdateForm()
    {
        _formCount=RecentForm.Capacity(FormTable.ActualWidth);
        FormTitle.Text=$"Letzte {_formCount} · neuestes rechts";
        FormTable.ItemsSource=Settings.Slots.Select(slot=>
            RecentForm.Row(_recent,slot,_settings.NameFor(slot),_formCount)).ToArray();
    }

    private void ApplyHistory()
    {
        if (History is null || Analytics is null || HomeMatch is null) return;
        UpdateForm();
        var rows = _recent.OfType<JsonObject>().Select(MatchRow.From).ToArray();
        string category = (Category.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        History.ItemsSource = rows.Where(row => (category.Length == 0 || row.Category == category) &&
            (FinishedOnly.IsChecked != true || row.Completed)).ToArray();
        if(HomeTiles.Children.Count==0)HomeTiles.Children.Add(_homeTiles);
        var tiles=new Dictionary<string,string>();
        foreach(var slot in Settings.Slots){
            var latestRows=rows.Where(r=>r.Completed && r.Category is not ("training" or "freeplay")).Select(r=>r.For(slot)).OfType<Recording>().Take(5).ToArray();
            string key=slot=="spieler1"?"1 · ":"2 · ";
            tiles[key+"Tore Ø (letzte 5)"]=latestRows.Average(r=>r.Goals)?.ToString("0.#")??"–";
            tiles[key+"Schüsse Ø (letzte 5)"]=latestRows.Average(r=>r.Shots)?.ToString("0.#")??"–";
            tiles[key+"Paraden Ø (letzte 5)"]=latestRows.Average(r=>r.Saves)?.ToString("0.#")??"–";
        }
        _homeTiles.Update("Start",tiles,"1 · Tore Ø (letzte 5)","1 · Schüsse Ø (letzte 5)","2 · Tore Ø (letzte 5)","2 · Schüsse Ø (letzte 5)");
        HomeMatch.Text = rows.FirstOrDefault() is { } latest
            ? $"{latest.GermanCategory} · {latest.Score} · {latest.Status} · {latest.LocalTime:g}" : "Noch kein Match vorhanden.";
        Analytics.Update(_settings, _simulation ? "simulation" : "real", _recent);
    }

    private void MatchSelected(object sender, SelectionChangedEventArgs e)
    {
        if (MatchDetails is null) return;
        MatchDetails.Text = History.SelectedItem is MatchRow row
            ? string.Join("\n", row.Recordings.Select(r =>
                $"{_settings.NameFor(r.Player)} · Tore {r.Goals?.ToString() ?? "–"} · Schüsse {r.Shots?.ToString() ?? "–"} · Paraden {r.Saves?.ToString() ?? "–"}"))
            : "Wähle ein Match aus.";
    }

    private void Select(TabItem tab)
    {
        _navigationLock = true;
        Views.SelectedItem = tab;
        _navigationLock = false;
    }

    private void NavigationChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_navigationLock && e.Source == Views) { _manualNavigation = true; if(AnalysisTab?.IsSelected==true)Reports.Open(); }
    }

    private void HistoryFilterChanged(object sender, SelectionChangedEventArgs e) => ApplyHistory();
    private void HistoryChecked(object sender, RoutedEventArgs e) => ApplyHistory();

    private sealed record Recording(string Player, int? Team, int? Winner, int? Goals, int? Shots, int? Saves);
    private sealed record MatchRow(string Id,DateTimeOffset LocalTime, string Category, string Score, bool Completed,
        string Status, IReadOnlyList<Recording> Recordings)
    {
        public int Sources => Recordings.Count;
        public string GermanCategory => Category switch { "ranked" => "Ranked", "casual" => "Casual", "turnier" => "Turnier", "training"=>"Training", "freeplay"=>"Freies Spiel", _ => "Unbekannt" };
        internal Recording? For(string player) => Recordings.FirstOrDefault(row => row.Player == player);
        internal static MatchRow From(JsonObject raw)
        {
            var recordings = (raw["recordings"] as JsonArray ?? new()).OfType<JsonObject>().ToArray();
            bool completed = recordings.Any(r => GameCapture.Str(r, "ended") is not null);
            bool left = recordings.Any(r => GameCapture.Str(r, "left") is not null);
            var recent = recordings.FirstOrDefault(r => GameCapture.Str(r, "ended") is not null) ?? recordings.FirstOrDefault();
            var data = recordings.Select(row =>
            {
                string player = GameCapture.Str(row, "player") ?? "";
                var personal = FindPlayer(row["state"] as JsonObject, player);
                return new Recording(player, GameCapture.Integer(personal, "TeamNum"), GameCapture.Integer(row, "winner"),
                    GameCapture.Integer(personal, "Goals"), GameCapture.Integer(personal, "Shots"), GameCapture.Integer(personal, "Saves"));
            }).ToArray();
            string status = completed ? "Abgeschlossen" : left ? "Verlassen · Ergebnis unbekannt" : "Ergebnis offen";
            DateTimeOffset.TryParse(GameCapture.Str(raw, "latest_at"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var time);
            return new MatchRow(GameCapture.Str(raw,"match_guid")??"",time.ToLocalTime(), GameCapture.Str(recent, "type") ?? "", MainWindow.Score(recent?["state"] as JsonObject),
                completed, status, data);
        }
    }
}
