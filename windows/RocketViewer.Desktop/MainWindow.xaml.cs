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
    private readonly DispatcherTimer _goalTimer = new() { Interval = TimeSpan.FromSeconds(35) };
    private readonly GoalNoticeTiming _goalTiming = new();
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
        IsVisibleChanged += SpotifyVisibilityChanged;
        _kickoffTimer.Tick += (_, _) => RenderKickoff();
        Coach.RefreshRequested += () => RefreshInsights(force:true);
        CalendarPanel.RefreshRequested += () => RefreshInsights(force:true);
        Coach.ReviewRequested += (id,slot) => { Select(AnalysisTab); Reports.Open(match:id,player:slot); };
        Loaded += StartReplayImport;
        _goalTimer.Tick += (_, _) => HideGoalNotice();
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
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            SettingsResult.Text = "Die gespeicherten Einstellungen konnten nicht gelesen werden.";
        }
        DisplaySettings(_settings);
        ConfigurePixoo();
        Closed += (_, _) => _pixoo?.Dispose();
        ApplyAppearance();
        SettingsTab.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((_, _) => MarkDirty()));
        SettingsTab.AddHandler(PasswordBox.PasswordChangedEvent, new RoutedEventHandler((_, _) => MarkDirty()));
        SettingsTab.AddHandler(CheckBox.ClickEvent, new RoutedEventHandler((_, e) => { if (e.Source is CheckBox) MarkDirty(); }));
        Player.SelectionChanged += (_, _) => MarkDirty();
        ReadUpdatePlacement(background);
        UpdateTitle.Text = "Rocket Viewer · Version " + LocalVersion.ToString(3);
        _ = MonitorUpdates();
        _ = MonitorTournaments();
        if (_settings.Validate(requireAccount: true) is null) _ = StartClient(false);
        else Select(SettingsTab);
        if (!background) ShowDashboard();
    }

    private void ShowDashboard()
    {
        if (!IsVisible) Show();
        if (RestoreUpdatePlacement()) return;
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
        _insightRequest?.Cancel();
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

        Reports.RefreshNames(_settings);
        UpdateForm();
    }

    private Settings _draft = new();
    private void MarkDirty() => DirtyLabel.Visibility = Visibility.Visible;

    private void DisplaySettings(Settings draft)
    {
        _draft = draft;
        EnablePixoo.IsChecked = draft.PixooEnabled;
        PixooDevice.Text = draft.PixooName;
        PixooLevel.Text = draft.PixooBrightness.ToString();
        RefreshPlayerNames();
        Player.SelectedIndex = draft.Player == "spieler2" ? 1 : 0;
        PlayerOneName.Text = draft.PlayerNames.GetValueOrDefault("spieler1") ?? "";
        PlayerTwoName.Text = draft.PlayerNames.GetValueOrDefault("spieler2") ?? "";
        Server.Text = draft.Server;
        Token.Password = draft.Token;
        Account.Text = draft.OwnAccount ?? "";
        PartnerAccount.Text = draft.Accounts.GetValueOrDefault(draft.Player == "spieler1" ? "spieler2" : "spieler1") ?? "";
        InstallPath.Text = draft.Installation;
        Playlists.Text = string.Join(Environment.NewLine, draft.VerifiedPlaylists.OrderBy(p => p.Key)
            .Select(p => $"{p.Key}={p.Value}"));
        LightMode.IsChecked = draft.LightTheme;
        Fullscreen.IsChecked = draft.FullScreen;
        AutoStart.IsChecked = draft.AutoStart;
        AutoViews.IsChecked = draft.AutomaticViews;
        ResumeSpotify.IsChecked = draft.ResumeSpotifyAtKickoff;
        ShareSpotify.IsChecked = draft.ShareSpotifyTitle;
        OwnGoals.IsChecked=draft.OwnGoals;
        TeamGoals.IsChecked=draft.TeamGoals;
        AgainstGoals.IsChecked=draft.AgainstGoals;
        OtherGoals.IsChecked=draft.OtherGoals;
        StreakNotice.IsChecked=draft.StreakNotice;
        RecordNotice.IsChecked=draft.RecordNotice;
        PerformanceNotice.IsChecked=draft.PerformanceNotice;
        GoalAlerts.IsChecked = draft.GoalNotice;

    }

    private void ApplyAppearance(bool updateWindow = true)
    {
        string[] colors = _settings.LightTheme
            ? ["#F2F5FB", "#FFFFFF", "#19243A", "#415575", "#17458D", "#BBC9DE", "#9B4210", "#E1E9F7", "#D1E2FA"]
            : ["#10141C", "#1A2230", "#F1F5FC", "#B0BED1", "#88B5FF", "#3D4B63", "#FFC276", "#26334A", "#29436A"];
        string[] keys = ["Background", "Panel", "Foreground", "Muted", "Accent", "Line", "SecondaryAccent", "Hover", "Selection"];
        for (int i = 0; i < keys.Length; i++)
            Application.Current.Resources[keys[i]] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[i]));
        Analytics.ThemeChanged();
        if (!updateWindow) return;
        WindowStyle = _settings.FullScreen ? WindowStyle.None : WindowStyle.SingleBorderWindow;
        WindowState = _settings.FullScreen ? WindowState.Maximized : WindowState.Normal;
    }

    private Settings FromForm()
    {
        string selected = Player.SelectedIndex == 1 ? "spieler2" : "spieler1";
        var accounts = new Dictionary<string, string>(_draft.Accounts);
        if (string.IsNullOrWhiteSpace(Account.Text)) accounts.Remove(selected);
        else accounts[selected] = Account.Text.Trim();
        string partner = selected == "spieler1" ? "spieler2" : "spieler1";
        if (string.IsNullOrWhiteSpace(PartnerAccount.Text)) accounts.Remove(partner);
        else accounts[partner] = PartnerAccount.Text.Trim();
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
            PixooEnabled = EnablePixoo.IsChecked == true, PixooName = PixooDevice.Text.Trim(),
            PixooBrightness = ReadPixooLevel(),
            VerifiedPlaylists = playlists, GamePort = _draft.GamePort, Installation = InstallPath.Text.Trim(),
            LightTheme = LightMode.IsChecked == true, FullScreen = Fullscreen.IsChecked == true,
            AutoStart = AutoStart.IsChecked == true, AutomaticViews = AutoViews.IsChecked == true,
            ResumeSpotifyAtKickoff = ResumeSpotify.IsChecked == true,
            ShareSpotifyTitle = ShareSpotify.IsChecked == true,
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
            input.Save();
            var previous = _settings;
            bool restart = _client == null || previous.RequiresRestart(input);
            if (restart)
            {
                SettingsForm.IsEnabled = false;
                await StopClient();
            }
            _settings = _draft = input;
            if (previous.PixooEnabled != input.PixooEnabled || previous.PixooName != input.PixooName ||
                previous.PixooBrightness != input.PixooBrightness) ConfigurePixoo();
            DirtyLabel.Visibility = Visibility.Collapsed;
            if (!previous.PlayerNames.OrderBy(x => x.Key).SequenceEqual(input.PlayerNames.OrderBy(x => x.Key)))
            {
                RefreshPlayerNames();
                Analytics.RefreshNames(input);
                ApplyHistory();
            }
            bool fullscreenChanged = previous.FullScreen != input.FullScreen;
            if (fullscreenChanged || previous.LightTheme != input.LightTheme) ApplyAppearance(fullscreenChanged);
            SettingsResult.Text = "Gespeichert.";
            if (restart)
            {
                SettingsResult.Text = input.Validate(requireAccount: !_simulation) ?? "Gespeichert. Verbindung wird aufgebaut.";
                await StartClient(_simulation);
            }
            _settings.ApplyAutoStart();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            SettingsResult.Text = ex.Message;
        }
        finally { SettingsForm.IsEnabled = true; }
    }

    private void DiscardSettings(object sender, RoutedEventArgs e)
    {
        DisplaySettings(_settings);
        DirtyLabel.Visibility = Visibility.Collapsed;
        SettingsResult.Text = "Änderungen verworfen.";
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
            DisplaySettings(imported);
            MarkDirty();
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
            string path = GameSetup.Configure(InstallPath.Text.Trim(), _draft.GamePort);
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
            await socket.ConnectAsync(_draft.GameEndpoint, timeout.Token);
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
        if (DirtyLabel.Visibility == Visibility.Visible)
        {
            Diagnostics.Text = "Bitte zuerst die geänderten Einstellungen speichern oder verwerfen.";
            return;
        }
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
            DrawServerStatus("Verbinde …");
            _seenGoals.Clear(); _goalSamples.Clear(); _shots.Clear(); _lastGoal=_shownGoal=_peerGoal=_pendingGoal=null; _lastReportedImpact=_lastConfirmedImpact=null; _lastTouch=null; _remoteGoal=false; HideGoalNotice();
            SimulationButton.Content = simulation ? "Simulation beenden" : "Simulation starten";
            OfflineButton.IsEnabled = simulation;
            OfflineButton.Content = "Serverausfall simulieren";
            if (_settings.Validate(requireAccount: !simulation) is string invalid)
            {
                Diagnostics.Text = invalid;
                DrawServerStatus("Einrichtung erforderlich");
                return;
            }
            Reports.Configure(_settings,simulation);
            RefreshInsights(force:true);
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
            if (!simulation) _ = WatchPartnerTrackAsync(_settings, token);
            client.Recorded += record =>
            {
                long now = Environment.TickCount64;
                if (record.Event == "UpdateState" && record.KickoffAt == null && now - Interlocked.Read(ref _lastLiveRedraw) < 200) return;
                Interlocked.Exchange(ref _lastLiveRedraw, now);
                Dispatcher.BeginInvoke(() => { if (_client == client) RecordArrived(record); });
            };
            _performance=new();
            client.Performance+=rows=>Dispatcher.BeginInvoke(()=>{if(_client==client)_performance=rows;});
            client.Status += status => Dispatcher.BeginInvoke(() => { if (_client == client) DrawStatus(status); });
            client.Live += data => Dispatcher.BeginInvoke(() => { if (_client == client) DrawRemote(data); });
            client.Matches += matches => Dispatcher.BeginInvoke(() => { if (_client == client) { _recent = matches; ApplyHistory(); CheckHistory(matches); } });
            _running = Task.Run(() => client.Run(token), token);
        }
        finally { _switching = false; }
    }

    private async Task StopClient()
    {
        _kickoff = new();
        PartnerTrack.Visibility = Visibility.Collapsed;
        MusicSharingStatus.Text = "";
        RenderKickoff();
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

    private KickoffCountdown _kickoff = new();
    private readonly DispatcherTimer _kickoffTimer = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private int? _kickoffStep;

    private void RenderKickoff()
    {
        int? step = _kickoff.Step(Environment.TickCount64);
        if (step == _kickoffStep) return;
        if (_kickoffStep == null && step > 0 && !_simulation && _settings.ResumeSpotifyAtKickoff)
            _ = ResumeSpotifyAsync(_kickoff);
        _kickoffStep = step;
        if (step == null)
        {
            _kickoffTimer.Stop();
            KickoffCard.Visibility = Visibility.Collapsed;
            return;
        }
        _kickoffTimer.Start();
        KickoffCard.Visibility = Visibility.Visible;
        KickoffNumber.Text = step == 0 ? "LOS!" : step.ToString();
        KickoffNumber.FontSize = step == 0 ? 40 : 80;
        if (!SystemParameters.ClientAreaAnimation) return;
        var pulse = new DoubleAnimation(1.25, 1, TimeSpan.FromMilliseconds(280))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        KickoffScale.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
        KickoffScale.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
        KickoffRing.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty,
            step == 0 ? null : new DoubleAnimation(0, 71.21, TimeSpan.FromSeconds(1)));
    }

    private void RecordArrived(CaptureRecord record, bool peer=false, JsonObject? contact=null)
    {
        if (!peer) ObserveBreak(record);
        if (!peer)
        {
            _kickoff.Observe(record, Environment.TickCount64);
            RenderKickoff();
        }
        if (record.Event == "GoalScored")
        {
            if (!peer || !LiveEventFeed.IsGoal(record.Data) || !SharedGoals.Same(_lastGoal,record))
                _goalSamples.Add(record);
            if (_goalSamples.Count > 128) _goalSamples.RemoveAt(0);
            if (!LiveEventFeed.IsGoal(record.Data))
            {
                if (!_remoteGoal) ConfirmGoalPosition(record.MatchGuid, record.At, record.Data);
                return;
            }
            if(ShotOrigin.Create(record,peer?contact:GoalHeatmapData.ShotContact(record,_lastTouch)) is {} origin)
            {
                _shots.Add(origin);
                if(_shots.Count>256)_shots.RemoveAt(0);
            }
            if (peer) _peerGoal=record;
            if (SharedGoals.Same(_pendingGoal,record)) _pendingGoal=null;
            if (SharedGoals.Same(_lastGoal,record))
            {
                if (_settings.GoalNotice && !SharedGoals.Same(_shownGoal,record))
                    ShowGoal(record,peerSource:peer,contact:contact);
                if (!_remoteGoal && SharedGoals.Same(_shownGoal,record) && GoalCard.Visibility==Visibility.Visible)
                {
                    _shownContact ??= peer ? contact : GoalHeatmapData.ShotContact(record,_lastTouch);
                    if (!_confirmedGoalPosition)
                    {
                        var point=GoalHeatmapData.ProvisionalImpact(record.Data,_lastReportedImpact,_lastConfirmedImpact);
                        if (_shownImpact==null && point!=null) _shownImpact=point;
                    }
                    DrawGoalMap(_shownImpact,_shownContact,!_confirmedGoalPosition && _shownImpact!=null);
                    if (LiveEventFeed.GoalSpeedKmh(_shownGoal!.Data)==null && LiveEventFeed.GoalSpeedKmh(record.Data) != null)
                    {
                        AnimateGoalStats(record, _shownContact);
                        _shownGoal=record;
                    }
                }
                return;
            }
            _lastGoal = record;
        }
        if (!_remoteGoal && record.Event != "GoalScored")
            FollowGoalReplay(record.MatchGuid, record.Event, record.At,
                record.Event == "UpdateState" ? record.Data["Game"] as JsonObject : record.Data);
        UpdateFeed(record);
        switch (record.Event)
        {
            case "UpdateState":
                _ownMatch.Update(record);
                if (_pixoo != null && LiveMatchState.TeamScore(_own?.Data, 0) is int blue &&
                    LiveMatchState.TeamScore(_own?.Data, 1) is int orange)
                    _pixoo.Show(record.MatchGuid, blue, orange, _ownMatch.Completed);
                if (record.OwnDisplayName is string name && _settings.PlayerNames.TryAdd(_settings.Player, name))
                {
                    var nameInput = _settings.Player == "spieler2" ? PlayerTwoName : PlayerOneName;
                    if (DirtyLabel.Visibility != Visibility.Visible && string.IsNullOrWhiteSpace(nameInput.Text))
                    {
                        nameInput.Text = name;
                        DirtyLabel.Visibility = Visibility.Collapsed;
                    }
                    RefreshPlayerNames();
                    Analytics.RefreshNames(_settings);
                }
                if (!_ownMatch.Completed && _activeMatch != record.MatchGuid)
                {
                    if (!LiveMatchState.SameMatch(_lastGoal?.MatchGuid,record.MatchGuid))
                    {
                        _peerGoal=null;
                        _lastConfirmedImpact=_lastReportedImpact=null;
                    }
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
                if (record.Event == "MatchEnded") _pixoo?.Finish();
                _activeMatch = null;
                _lastTouch=null;
                if (record.MatchGuid is string completedMatch)
                {
                    var personal = FindPlayer(_own?.Data, _settings.Player);
                    int? team = GameCapture.Integer(personal, "TeamNum");
                    int? winner = GameCapture.Integer(record.Data, "WinnerTeamNum");
                    string result = winner is 0 or 1 && team is 0 or 1 ? winner == team ? "Sieg" : "Niederlage" :
                        record.Event == "MatchDestroyed" ? "Match verlassen" : "Ergebnis offen";
                    Analytics.FinishMatch(completedMatch, $"{result} · Blau {Score(_own?.Data)} Orange · {LiveMatchState.TeamLabel(team) ?? "Team unbekannt"}",
                        personal, _goalSamples, _shots);
                }
                if (IsVisible && _settings.AutomaticViews && !_manualNavigation) Select(StatisticsTab);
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
                ShowGoal(record,peerSource:peer,contact:contact);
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
    private CaptureRecord? _lastTouch, _lastGoal, _shownGoal;
    private JsonObject? _shownContact, _lastReportedImpact, _lastConfirmedImpact;
    private bool _confirmedGoalPosition;
    private readonly List<ShotOrigin> _shots=new();
    private readonly List<CaptureRecord> _goalSamples = new();
    private readonly HashSet<string> _seenGoals=new();
    private bool _remoteGoal;
    private CaptureRecord? _peerGoal, _pendingGoal;
    private long _pendingGoalDue;
    private JsonObject? _shownImpact;
    private void ShowGoal(CaptureRecord record,bool remote=false,bool peerSource=false,JsonObject? contact=null)
    {
        var scorer = record.Data["Scorer"] as JsonObject;
        int? own=GameCapture.Integer(FindPlayer(_own?.Data,_settings.Player),"TeamNum");
        int? team=GameCapture.Integer(scorer,"TeamNum");
        bool mine=GameCapture.Str(scorer,"PlayerSlot")==_settings.Player;
        if(!remote && !(mine?_settings.OwnGoals:team!=null&&own!=null?(team==own?_settings.TeamGoals:_settings.AgainstGoals):_settings.TeamGoals&&_settings.AgainstGoals))return;
        _remoteGoal=remote;
        var state=remote?_other?["state"] as JsonObject:_own?.Data;
        string player = (remote?"Anderes Match · ":"")+(record.LocalActorName ?? GoalPlayer(scorer));
        _shownGoal = record;
        _shownContact = remote ? null : peerSource ? contact : GoalHeatmapData.ShotContact(record, _lastTouch);
        _confirmedGoalPosition = false;
        var provisional = GoalHeatmapData.ProvisionalImpact(record.Data, _lastReportedImpact, _lastConfirmedImpact);
        _shownImpact=provisional;
        _lastReportedImpact = record.Data["ImpactLocation"] as JsonObject;
        DrawGoalMap(provisional, _shownContact, provisional: provisional is not null);
        var game = state?["Game"] as JsonObject;
        int? time = GameCapture.Integer(game, "TimeSeconds");
        string clock = time is >= 0 ? $" · {time.Value / 60}:{time.Value % 60:00}" : "";
        string assist = (record.Data["Assister"] as JsonObject) is { } assister &&
            (GameCapture.Str(assister, "PlayerSlot") is not null || GameCapture.Integer(assister, "Participant") is not null)
            ? $" · Vorlage: {record.LocalAssistName ?? GoalPlayer(assister)}" : "";
        GoalText.Text = player + assist + clock;
        Grid.SetRow(EventCard,3);
        Grid.SetRowSpan(EventCard,1);
        GoalCard.Visibility = Visibility.Visible;
        AnimateGoalStats(record, _shownContact);

        if (SystemParameters.ClientAreaAnimation)
            GoalCard.BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 1, TimeSpan.FromMilliseconds(220))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            });
        _goalTiming.Start(record.MatchGuid,
            DateTimeOffset.TryParse(record.At, out var scoredAt) ? scoredAt : DateTimeOffset.UtcNow,
            time, GameCapture.Flag(game, "bReplay"));
        _goalTimer.Stop();
        _goalTimer.Interval = TimeSpan.FromSeconds(_simulation ? 10 : 35);
        _goalTimer.Start();
    }

    private void FollowGoalReplay(string? match, string kind, string? time, JsonObject? game)
    {
        if (GoalCard.Visibility != Visibility.Visible || !DateTimeOffset.TryParse(time, out var at)) return;
        bool? replay = game?["bReplay"] is JsonValue flag && flag.TryGetValue<bool>(out var value) ? value : null;
        if (_goalTiming.ShouldHide(match, kind, at, replay, GameCapture.Integer(game, "TimeSeconds")))
            HideGoalNotice();
    }

    private void HideGoalNotice()
    {
        GoalCard.Visibility = Visibility.Collapsed;
        Grid.SetRow(EventCard,2);
        Grid.SetRowSpan(EventCard,2);
        _goalTimer.Stop();
    }

    private void ConfirmGoalPosition(string? match, string? time, JsonObject update)
    {
        if (_confirmedGoalPosition || GoalCard.Visibility != Visibility.Visible || _shownGoal is not { } shown ||
            !LiveMatchState.SameMatch(shown.MatchGuid, match) || !DateTimeOffset.TryParse(shown.At, out var scored) ||
            !DateTimeOffset.TryParse(time, out var arrived)) return;
        var impact=GoalHeatmapData.ConfirmedImpact(shown.Data,update,arrived-scored);
        if(impact==null && _peerGoal is {} other && SharedGoals.Same(shown,other) &&
            DateTimeOffset.TryParse(other.At,out var otherTime))
            impact=GoalHeatmapData.ConfirmedImpact(other.Data,update,arrived-otherTime);
        if(impact==null)return;
        _shownImpact=impact;
        _confirmedGoalPosition = true;
        _lastConfirmedImpact = impact;
        DrawGoalMap(impact, _shownContact);
    }

    private void DrawGoalMap(JsonObject? impact, JsonObject? contact, bool provisional = false)
    {
        GoalMap.Children.Clear();GoalMap.Visibility=GoalMapCaption.Visibility=GoalFront.Visibility=Visibility.Collapsed;
        static Point? Location(JsonNode? n){
            if(n?["X"] is not JsonValue x||n["Y"] is not JsonValue y||
                !x.TryGetValue<double>(out var a)||!y.TryGetValue<double>(out var b))return null;
            return new Point(130+Math.Clamp(b/5120,-1,1)*110,75-Math.Clamp(a/4096,-1,1)*61);
        }
        var end = Location(impact);
        var start = Location(contact);
        GoalMapCaption.Visibility = Visibility.Visible;
        GoalMapCaption.Text = end is null ? "Warte auf Eintrittspunkt" : provisional ? "Orange: vorläufiger Eintrittspunkt" : "Orange: bestätigter Eintrittspunkt im Tor";
        if (start is not null) GoalMapCaption.Text += " · Blau: bestätigter Ballkontakt";
        if (end is null && start is null) return;
        GoalMap.Visibility = Visibility.Visible;
        void FieldShape(System.Windows.Shapes.Shape shape, double x, double y)
        {
            shape.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Line");
            Canvas.SetLeft(shape, x);
            Canvas.SetTop(shape, y);
            GoalMap.Children.Add(shape);
        }
        FieldShape(new System.Windows.Shapes.Rectangle { Width = 220, Height = 122, RadiusX = 12, RadiusY = 12 }, 20, 14);
        FieldShape(new System.Windows.Shapes.Line { X1 = 130, X2 = 130, Y1 = 14, Y2 = 136 }, 0, 0);
        FieldShape(new System.Windows.Shapes.Ellipse { Width = 27, Height = 27 }, 116.5, 61.5);
        FieldShape(new System.Windows.Shapes.Rectangle { Width = 12, Height = 48 }, 8, 51);
        FieldShape(new System.Windows.Shapes.Rectangle { Width = 12, Height = 48 }, 240, 51);
        GoalMap.ToolTip="Schematische Feldansicht · keine Flugbahn";
        void Dot(Point p,string brush){
            var circle=new System.Windows.Shapes.Ellipse{Width=9,Height=9};
            circle.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,brush);
            Canvas.SetLeft(circle,p.X-4.5);Canvas.SetTop(circle,p.Y-4.5);GoalMap.Children.Add(circle);
        }
        if (start is Point hit) Dot(hit, "Accent");
        if (end is Point entry) Dot(entry, "SecondaryAccent");
        if (impact?["Y"] is JsonValue y && y.TryGetValue<double>(out double goalY) &&
            impact["X"] is JsonValue frontX && frontX.TryGetValue<double>(out double x) &&
            impact["Z"] is JsonValue frontZ && frontZ.TryGetValue<double>(out double z) &&
            GoalFrontProjection.Position(x, goalY, z) is { } front)
        {
            Canvas.SetLeft(GoalFrontMarker, front.X - GoalFrontMarker.Width / 2);
            Canvas.SetTop(GoalFrontMarker, front.Y - GoalFrontMarker.Height / 2);
            GoalFront.Visibility = Visibility.Visible;
        }
    }

    private string GoalPlayer(JsonObject? player) => GameCapture.Str(player, "PlayerSlot") switch
    {
        "spieler1" => _settings.NameFor("spieler1"), "spieler2" => _settings.NameFor("spieler2"),
        _ => GameCapture.Str(player, "DisplayName") ?? (GameCapture.Integer(player, "Participant") is int number ? $"Teilnehmer {number}" : "Spieler im Match")
    };

    private void DrawServerStatus(string status)
    {
        ServerIndicator.Text = $"● Server · {status}";
        ServerIndicator.Foreground = status switch
        {
            "Verbunden" => _settings.LightTheme ? Brushes.DarkGreen : Brushes.LightGreen,
            "Verbinde …" or "Einrichtung erforderlich" => (Brush)FindResource("SecondaryAccent"),
            _ => _settings.LightTheme ? Brushes.Firebrick : Brushes.Salmon
        };
    }

    private void DrawStatus(ClientStatus status)
    {
        _serverStatus = status.Server;
        HeaderStatus.Text = $"{(_simulation ? "Simulation" : "Rocket League")}   ·   {status.Local}";
        DrawServerStatus(status.Server);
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
                _pendingGoal=null;
                _feedMatch = match;
                _localFeed.Clear();
                _pendingCounters.Clear();
                RefreshFeed();
            }
            var own = FindPlayer(record.Data, _settings.Player);
            if (_counterMatch == match && own is not null && _previousCounters is not null)
            {
                if (SharedGoals.Counter(record,_previousCounters,own,_settings.Player) is {} goal &&
                    !SharedGoals.Same(_lastGoal,goal))
                {
                    _pendingGoal=goal;
                    _pendingGoalDue=Environment.TickCount64+1000;
                    _feedTimer.Start();
                }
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
            _settings.Player, "Mein Match", record.LocalDemolisherName, _settings, record.LocalActorName);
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
        if (_pendingGoal is {} goal && now>=_pendingGoalDue)
        {
            _pendingGoal=null;
            // Presentation only. Never upload an inferred goal or invent its position.
            if (LiveMatchState.SameMatch(_activeMatch,goal.MatchGuid) && !SharedGoals.Same(_lastGoal,goal))
            {
                _lastGoal=goal;
                UpdateFeed(goal);
                if (_settings.GoalNotice) ShowGoal(goal);
            }
        }
        if (_pendingGoal==null && _pendingCounters.Count == 0) _feedTimer.Stop();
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
        foreach(var (goal,contact) in SharedGoals.Read(_other,_own,_activeMatch,DateTimeOffset.UtcNow))
        {
            string key=$"shared-{goal.MatchGuid}-{goal.At}-{LiveEventFeed.IsGoal(goal.Data)}";
            if(_seenGoals.Add(key)) RecordArrived(goal,true,contact);
        }
        if(_settings.GoalNotice && _settings.OtherGoals && GameCapture.Flag(_other,"inMatch") &&
            GameCapture.Str(_other,"matchGuid") is string guid && guid!=_own?.MatchGuid && _other?["events"] is JsonArray events)
        {
            foreach(var goal in events.OfType<JsonObject>().Where(o=>GameCapture.Str(o,"event")=="GoalScored").Reverse())
            {
                if(GameCapture.Str(goal,"id") is not string key || !_seenGoals.Add(key) ||
                    !DateTimeOffset.TryParse(GameCapture.Str(goal,"at"),out var when) || Math.Abs((DateTimeOffset.UtcNow-when).TotalSeconds)>5 ||
                    goal["data"] is not JsonObject payload || !LiveEventFeed.IsGoal(payload))continue;
                ShowGoal(new CaptureRecord(when.ToString("O"),"","GoalScored",payload,guid),true);
            }
        }
        if ((_remoteGoal || LiveMatchState.SameMatch(_activeMatch,GameCapture.Str(_other,"matchGuid"))) && _other?["events"] is JsonArray details)
            foreach (var row in details.OfType<JsonObject>().Where(item => GameCapture.Str(item, "event") == "GoalScored"))
                if (row["data"] is JsonObject detail) ConfirmGoalPosition(GameCapture.Str(_other, "matchGuid"), GameCapture.Str(row, "at"), detail);
        if (!_remoteGoal && !_ownMatch.IsFresh && LiveMatchState.SameMatch(_activeMatch,GameCapture.Str(_other,"matchGuid")))
            FollowGoalReplay(_activeMatch,"UpdateState",GameCapture.Str(_other,"at"),_other?["state"]?["Game"] as JsonObject);
        if (_remoteGoal && _other is not null)
            FollowGoalReplay(GameCapture.Str(_other, "matchGuid"), "UpdateState", GameCapture.Str(_other, "at"),
                (_other["state"] as JsonObject)?["Game"] as JsonObject);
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
        if (sameMatch && active && _ownMatch.Active)
        {
            var original=ownState;
            ownState=SharedGoals.Supplement(original,otherState,_settings.Player);
            otherState=SharedGoals.Supplement(otherState,original,otherSlot);
        }
        int? ownTeam = GameCapture.Integer(FindPlayer(ownState, _settings.Player), "TeamNum");
        int? otherTeam = GameCapture.Integer(FindPlayer(otherState, otherSlot), "TeamNum");
        LiveRelation.Text = shared
            ? ownTeam is not null && otherTeam is not null ? (ownTeam == otherTeam ? "Gemeinsames Teamspiel" : "Direktes Duell") : "Gemeinsames Match"
            : sameMatch ? "Gemeinsames Match · letzter Stand"
            : ownLive && active ? "Getrennte Matches" : ownLive || active ? "Ein Spieler im Match" : "Kein laufendes Match";
        DrawScoreboardLayout(sameMatch, ownLive, active, ownState, otherState);
        var encounters = _ownMatch.Active ? _own?.Encounters : null;
        Opponents.ItemsSource = encounters;
        Opponents.Visibility = encounters is {Length:>0} ? Visibility.Visible : Visibility.Collapsed;
        var goalState=_remoteGoal?otherState:ownState;
        GoalLiveScore.Text = goalState is not null ? $"Spielstand: {Score(goalState)}" : "";
        OwnPlayerTitle.Text = _settings.NameFor(_settings.Player);
        OtherPlayerTitle.Text = _settings.NameFor(otherSlot);
        ShowTeam(OwnTeamLabel, ownTeam, true);
        ShowTeam(OtherTeamLabel, otherTeam, false);
        string Members(int team)
        {
            var names = new List<string>();
            if (ownTeam == team) names.Add("Du");
            if (otherTeam == team) names.Add(OtherPlayerTitle.Text);
            return string.Join(" · ", names);
        }
        BlueMembers.Text = sameMatch ? Members(0) : "";
        OrangeMembers.Text = sameMatch ? Members(1) : "";
        BlueMembers.Visibility = BlueMembers.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        OrangeMembers.Visibility = OrangeMembers.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        OwnMatchStatus.Text = ownLive ? "Live" : ownState is null ? "Warte auf Matchdaten" : _ownMatch.Completed ? "Abgeschlossen" : "Letzter Stand";
        OtherMatchStatus.Text = active ? "Live" : otherState is null ? (online ? "Online" : "Offline") : "Letzter Stand";
        HomePlayers.Text = $"{OwnPlayerTitle.Text}: {(ownLive ? "Im Match" : _serverStatus)}\n" +
            $"{OtherPlayerTitle.Text}: {(active ? "Im Match" : online ? "Online" : "Offline oder unbekannt")}";
        DrawCard(ownState, _settings.Player, OwnScore, OwnClock, OwnStats, OwnMatchStatus.Text);
        DrawCard(otherState, otherSlot, OtherScore, OtherClock, OtherStats, OtherMatchStatus.Text);
        DrawLiveComparison(ownLive, ownState, ownMatch, active, otherState, otherSlot);
    }

    private static void ShowTeam(TextBlock label, int? team, bool own)
    {
        string? text = LiveMatchState.TeamLabel(team);
        label.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        label.Text = text is null ? "" : own ? text + " · Du" : text;
        label.SetResourceReference(TextBlock.ForegroundProperty, team == 0 ? "Accent" : "SecondaryAccent");
    }

    private void ScrollLiveEvents(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (LivePage.ScrollableHeight <= 0 ||
            (e.Delta > 0 ? EventScroll.VerticalOffset > 0 : EventScroll.VerticalOffset < EventScroll.ScrollableHeight)) return;
        e.Handled = true;
        LivePage.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
            { RoutedEvent = System.Windows.Input.Mouse.MouseWheelEvent });
    }

    private void FitLive(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource != LivePage || e.ViewportWidth <= 0 || e.ViewportHeight <= 0) return;
        // Use the outer width so showing the scrollbar cannot change the height threshold.
        double scale = Math.Max(1, 900 / Math.Max(e.ViewportWidth, LivePage.ActualWidth));
        LiveSurface.Width = e.ViewportWidth * scale;
        LiveSurface.Height = Math.Max(560, Math.Floor(e.ViewportHeight * scale));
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

    private void DrawCard(JsonObject? state, string slot, TextBlock score, TextBlock clock, TextBlock stats, string empty)
    {
        score.Text = Score(state);
        clock.Text = Clock(state) ?? "Spielzeit unbekannt";
        var player = FindPlayer(state, slot);
        // The live feed already reports ball speed in km/h.
        string speed = state?["Game"]?["Ball"]?["Speed"] is JsonValue v && v.TryGetValue<double>(out var kmh)
            ? $"{kmh:0} km/h" : "–";
        var baseline=Baseline(slot);
        string streak=GameCapture.Integer(baseline,"streak")?.ToString()??"–";
        stats.Text = player is null ? empty :
            $"Tore {Value(player, "Goals")}   ·   Schüsse {Value(player, "Shots")}   ·   Paraden {Value(player, "Saves")}\n" +
            $"Vorlagen {Value(player, "Assists")}   ·   Punkte {Value(player, "Score")}   ·   Kontakte {Value(player, "Touches")}\n" +
            $"Demos {Value(player,"Demos")}   ·   Ball {speed}   ·   Siegesserie {streak}";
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

    private readonly WidgetBoard _homeTiles=new();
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
        if (Analytics is null || HomeMatch is null) return;
        UpdateForm();
        var form = RecentForm.Summary(RecentForm.For(_recent, _settings.Player, 20));
        OverviewTitle.Text = $"{_settings.NameFor(_settings.Player)} · letzte 10 Matches";
        Wins.Text = form.Wins.ToString();
        Losses.Text = form.Losses.ToString();
        WinRate.Text = form.Rate;
        WinRun.Text = form.Run.ToString();
        Trend.Text = form.Delta is int delta ? $"{(delta > 0 ? "↑" : delta < 0 ? "↓" : "→")} {Math.Abs(delta)} Pp." : "–";
        Trend.Foreground = form.Delta is > 0 ? Brushes.SeaGreen : form.Delta is < 0 ? Brushes.IndianRed : (Brush)FindResource("Muted");
        var rows = _recent.OfType<JsonObject>().Select(MatchRow.From).ToArray();
        if(HomeTiles.Children.Count==0)HomeTiles.Children.Add(_homeTiles);
        var tiles=new Dictionary<string,string>();
        foreach(var slot in Settings.Slots){
            var latestRows=rows.Where(r=>r.Completed && r.Category is not ("training" or "freeplay")).Select(r=>r.For(slot)).OfType<Recording>().Take(5).ToArray();
            string key=slot=="spieler1"?"1 · ":"2 · ";
            tiles[key+"Tore Ø (letzte 5)"]=latestRows.Average(r=>r.Goals)?.ToString("0.#")??"–";
            tiles[key+"Schüsse Ø (letzte 5)"]=latestRows.Average(r=>r.Shots)?.ToString("0.#")??"–";
            tiles[key+"Paraden Ø (letzte 5)"]=latestRows.Average(r=>r.Saves)?.ToString("0.#")??"–";
        }
        _homeTiles.Update(tiles,"1 · Tore Ø (letzte 5)","1 · Schüsse Ø (letzte 5)","2 · Tore Ø (letzte 5)","2 · Schüsse Ø (letzte 5)");
        HomeMatch.Text = rows.FirstOrDefault() is { } latest
            ? $"{latest.GermanCategory} · {latest.Score} · {latest.Status} · {latest.LocalTime:g}" : "Noch kein Match vorhanden.";
        Analytics.Update(_settings, _simulation ? "simulation" : "real", _recent);
        Reports.UpdateTrends(_settings, _simulation, _recent);
    }

    private void Select(TabItem tab)
    {
        _navigationLock = true;
        Views.SelectedItem = tab;
        _navigationLock = false;
    }

    private void NavigationChanged(object sender, SelectionChangedEventArgs e)
    {
        if(e.Source==Views && IsLoaded && (CoachTab.IsSelected || PerformanceTab.IsSelected || HomeTab.IsSelected || StatisticsTab.IsSelected))
            RefreshInsights();
        if (!_navigationLock && e.Source == Views) { _manualNavigation = true; if(AnalysisTab?.IsSelected==true)Reports.Open(); }
    }

    private sealed record Recording(string Player, int? Team, int? Winner, int? Goals, int? Shots, int? Saves);
    private sealed record MatchRow(string Id,DateTimeOffset LocalTime, string Category, string Score, bool Completed,
        string Status, IReadOnlyList<Recording> Recordings)
    {
        public int Sources => Recordings.Count;
        public string GermanCategory => Category switch { "ranked" => "Ranked", "casual" => "Casual", "turnier" => "Turnier", "training"=>"Training", "freeplay"=>"Freies Spiel", "replay"=>"Replay", _ => "Unbekannt" };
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
