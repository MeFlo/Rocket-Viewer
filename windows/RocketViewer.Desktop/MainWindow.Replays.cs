using System.Net.WebSockets;
using System.Windows.Documents;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace RocketViewer;

public partial class MainWindow
{
    private readonly DispatcherTimer _scanTimer = new() { Interval = TimeSpan.FromSeconds(20) };
    private readonly SemaphoreSlim _importLock = new(1);
    private Replay[] _library = [];
    private bool _playing;
    private bool _syncing;
    private DateTime _nextSync;
    private void RetryReplaySync(object sender, RoutedEventArgs e) => SyncReplays(true);

    private async void SyncReplays(bool force)
    {
        if (_syncing || _simulation || _library.Length == 0 || (!force && DateTime.UtcNow < _nextSync)) return;
        if (_settings.Validate(false) != null)
        {
            ReplayServer.Text = "Für den Replay-Sync Server und Zugangsdaten einrichten.";
            return;
        }
        RetrySync.Visibility = Visibility.Collapsed;
        _syncing = true;
        ReplayServer.Text = "Replays werden mit dem Server abgeglichen …";
        var (library, current, aliases) = (_library, _settings, _aliases);
        try
        {
            var result = await ReplaySync.Run(library, current, aliases);
            ReplayServer.Text = result.Status;
            _nextSync = DateTime.UtcNow.AddMinutes(2);
            if (result.Changed && !_simulation)
            {
                RefreshReplayStatistics();
                RefreshInsights(force:true);
                if (AnalysisTab.IsSelected) Reports.Open();
            }
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or JsonException or FormatException)
        {
            string reason = ex switch
            {
                TaskCanceledException => "Zeitüberschreitung",
                System.Net.Http.HttpRequestException { StatusCode: { } code } => $"HTTP {(int)code}",
                System.Net.Http.HttpRequestException => "Server nicht erreichbar",
                _ => "Ungültige Serverantwort"
            };
            ReplayServer.Text = $"{reason}. Neuer Versuch beim nächsten Scan.";
            RetrySync.Visibility = Visibility.Visible;
        }
        finally { _syncing = false; }
        if (library != _library || current != _settings || aliases != _aliases) SyncReplays(true);
    }
    private ReplayNames _aliases = new();
    private static readonly string AliasPath = Path.Combine(Settings.Root, "replay-names.json");

    private void RefreshReplayStatistics()
    {
        Analytics.UpdateReplays(_settings, _library, _aliases);
        Reports.Trends.UpdateReplays(_settings, _library, _aliases);
    }

    private void SaveReplayNames(object sender, RoutedEventArgs e)
    {
        try
        {
            var names = new ReplayNames(ReplayFirst.Text, ReplaySecond.Text);
            Directory.CreateDirectory(Settings.Root);
            File.WriteAllBytes(AliasPath, JsonSerializer.SerializeToUtf8Bytes(names));
            _aliases = names;
            RefreshReplayStatistics();
            PlaybackStatus.Text = "Namen gespeichert und Statistik aktualisiert.";
            SyncReplays(true);
        }
        catch (Exception ex) { PlaybackStatus.Text = ex.Message; }
    }

    private async void StartReplayImport(object sender, RoutedEventArgs e)
    {
        Loaded -= StartReplayImport;
        try
        {
            if (File.Exists(AliasPath))
                _aliases = JsonSerializer.Deserialize<ReplayNames>(File.ReadAllBytes(AliasPath)) ?? new();
            ReplayFirst.Text = _aliases.First;
            ReplaySecond.Text = _aliases.Second;
        }
        catch (Exception ex) { PlaybackStatus.Text = ex.Message; }
        _scanTimer.Tick += async (_, _) => await ScanReplays(null);
        _scanTimer.Start();
        await ScanReplays(null);
    }

    private async void ImportReplays(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Filter = "Rocket League (*.replay)|*.replay", Multiselect = true };
        if (picker.ShowDialog(this) == true) await ScanReplays(picker.FileNames);
    }

    private async Task ScanReplays(string[]? files)
    {
        if (files == null && _importLock.CurrentCount == 0) return;
        await _importLock.WaitAsync();
        try
        {
            var result = await Task.Run(() => UpdateLibrary(files));
            bool changed = !_library.SequenceEqual(result.Items);
            if (changed)
            {
                var previous = ReplayList.SelectedItem as Replay;
                _library = result.Items;
                RefreshReplayStatistics();
                ReplayList.ItemsSource = _library;
                ReplayList.SelectedItem = _library.FirstOrDefault(r => r.Path == previous?.Path) ?? _library.FirstOrDefault();
            }
            ReplayStatus.Text = $"{_library.Length} Replays lokal gespeichert · Automatischer Import aus TAGame\\Demos alle 20 Sekunden";
            if (result.Errors > 0) ReplayStatus.Text += $" · {result.Errors} unvollständig oder nicht lesbar";
            if (files != null) PlaybackStatus.Text = $"{files.Length - result.Errors} Dateien eingelesen, {result.Errors} übersprungen.";
            SyncReplays(changed || files != null);
        }
        catch (Exception ex) { ReplayStatus.Text = $"Replay-Import fehlgeschlagen: {ex.Message}"; }
        finally { _importLock.Release(); }
    }

    private (Replay[] Items, int Errors) UpdateLibrary(string[]? files)
    {
        string index = Path.Combine(Settings.Root, "replays.json");
        var items = _library;
        if (items.Length == 0 && File.Exists(index))
            items = JsonSerializer.Deserialize<Replay[]>(File.ReadAllBytes(index)) ?? [];
        string demos = ReplayPlayback.Demos;
        var byPath = items.ToDictionary(r => r.Path, StringComparer.OrdinalIgnoreCase);
        int errors = 0;
        bool changed = false;
        foreach (string path in files ?? (Directory.Exists(demos) ? Directory.GetFiles(demos, "*.replay") : []))
        {
            try
            {
                var info = new FileInfo(path);
                if (byPath.TryGetValue(path, out var old) && info.Length == old.Size &&
                    info.LastWriteTimeUtc.Ticks == old.Modified) continue;
                byPath[path] = Replay.Read(path);
                changed = true;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                errors++;
            }
        }
        if (!changed) return (items, errors);
        var sorted = byPath.Values.OrderByDescending(r => r.Date, StringComparer.Ordinal).ToArray();
        Directory.CreateDirectory(Settings.Root);
        File.WriteAllBytes(index + ".tmp", JsonSerializer.SerializeToUtf8Bytes(sorted));
        File.Move(index + ".tmp", index, true);
        return (sorted, errors);
    }

    private void SelectReplay(object sender, SelectionChangedEventArgs e)
    {
        PlayButton.IsEnabled = !_playing && ReplayList.SelectedItem is Replay;
        if (ReplayList.SelectedItem is not Replay r) return;
        var lines = new List<string> { $"{r.Map}   ·   {r.MatchType}   ·   {r.Date}", "" };
        foreach (int team in new[] { 0, 1 })
        {
            lines.Add(team == 0 ? $"Blau   ·   {r.Blue}" : $"Orange   ·   {r.Orange}");
            foreach (var p in r.Players.Where(p => p.Team == team).OrderByDescending(p => p.Score))
                lines.Add($"{p.Name}   ·   {p.Score} Pkt.   ·   {p.Goals} Tore   ·   {p.Assists} Vorlagen   ·   {p.Saves} Paraden   ·   {p.Shots} Schüsse");
            lines.Add("");
        }
        if (r.Goals.Length > 0) lines.Add("Torfolge · Wiedergabe ab 5 Sekunden vor dem Tor");
        ReplayDetails.Text = string.Join(Environment.NewLine, lines);
        foreach (var goal in r.Goals)
        {
            var time = r.Fps >= 1 && goal.Frame >= 0 ? TimeSpan.FromSeconds(goal.Frame / r.Fps).ToString(@"mm\:ss") : $"Frame {goal.Frame}";
            var goalText = new Run($"{time}   ·   {(goal.Team == 0 ? "Blau" : "Orange")}   ·   {goal.Player}");
            ReplayDetails.Inlines.Add(new LineBreak());
            if (r.Fps is >= 1 and <= 1000 && goal.Frame >= 0)
            {
                var link = new Hyperlink(goalText);
                link.SetResourceReference(Hyperlink.ForegroundProperty, "Accent");
                link.Click += async (_, _) => await LoadReplay(r, Math.Max(0, goal.Frame - (int)Math.Round(5 * r.Fps)));
                ReplayDetails.Inlines.Add(link);
            }
            else ReplayDetails.Inlines.Add(goalText);
        }
        ReplayDetails.Inlines.Add(new Run($"\n\n{r.Path}"));
    }

    private async void PlayReplay(object sender, RoutedEventArgs e)
    {
        if (ReplayList.SelectedItem is Replay replay) await LoadReplay(replay, null);
    }

    private async Task LoadReplay(Replay replay, int? startFrame)
    {
        if (_playing) return;
        if (!File.Exists(replay.Path))
        {
            PlaybackStatus.Text = "Originaldatei fehlt. Bitte am neuen Speicherort erneut importieren.";
            return;
        }
        _playing = true;
        PlayButton.IsEnabled = false;
        PlaybackStatus.Text = "Verbinde mit Rocket League …";
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            PlaybackStatus.Text = $"Warte auf Rocket League · {Path.GetFileName(replay.Path)}";
            var loaded = _client?.Playback is { } active
                ? await active.Load(replay.Path, timeout.Token, startFrame)
                : await ReplayPlayback.ConnectAndLoad(_settings.GamePort, replay.Path, timeout.Token, startFrame);
            PlaybackStatus.Text = "Replay geladen · " + (loaded.Length == 0 ? Path.GetFileName(replay.Path) : loaded);
        }
        catch (TimeoutException)
        {
            PlaybackStatus.Text = "Rocket League hat das Laden nicht bestätigt. Im Hauptmenü erneut versuchen und prüfen, ob das Spiel die Datei öffnen kann.";
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or UriFormatException or IOException or InvalidOperationException)
        {
            PlaybackStatus.Text = $"Stats API auf Port {_settings.GamePort} nicht erreichbar oder getrennt. Rocket League und WebPort prüfen. {ex.Message}";
        }
        finally { _playing = false; PlayButton.IsEnabled = true; }
    }
}
