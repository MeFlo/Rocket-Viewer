using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media.Control;
using Playback = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace RocketViewer;

public partial class MainWindow
{
    private readonly DispatcherTimer _spotifyTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private GlobalSystemMediaTransportControlsSessionManager? _media;
    private bool _readingSpotify;
    private bool _syncingVolume, _mixerBusy;
    private int? _pendingVolume;
    private long _nextVolumeRead;
    private (string Title, string Artist, string Album)? _coverKey;

    private void SpotifyVisibilityChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        _spotifyTimer.Stop();
        _spotifyTimer.Tick -= RefreshSpotify;
        SpotifyCard.Visibility = Visibility.Collapsed;
        SpotifyCover.Source = null;
        _coverKey = null;
        if (!IsVisible) return;
        _spotifyTimer.Tick += RefreshSpotify;
        _spotifyTimer.Start();
        RefreshSpotify(this, EventArgs.Empty);
    }

    private async Task<(string Title, string Artist)?> PlayingSpotifyAsync()
    {
        try
        {
            var session = await SpotifySessionAsync();
            if (session?.GetPlaybackInfo()?.PlaybackStatus != Playback.Playing) return null;
            var track = await session.TryGetMediaPropertiesAsync();
            if (track != null && !string.IsNullOrWhiteSpace(track.Title))
                return (track.Title, track.Artist ?? "");
        }
        catch (Exception) { _media = null; }
        return null;
    }

    private void SpotifyVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> args)
    {
        if (_syncingVolume || !SpotifyVolume.IsEnabled) return;
        int volume = (int)Math.Round(args.NewValue);
        SpotifyVolumeLabel.Text = $"{volume} %";
        _pendingVolume = volume;
        UpdateSpotifyMixer();
    }

    private async void UpdateSpotifyMixer()
    {
        if (_mixerBusy) return;
        _mixerBusy = true;
        try
        {
            // Coalesce drag updates and never overwrite a pending user change with a stale read.
            do
            {
                int? target = _pendingVolume;
                _pendingVolume = null;
                int? actual;
                try { actual = await Task.Run(() => SpotifyMixer.ReadOrSet(target)); }
                catch (Exception) { actual = null; }
                if (_pendingVolume != null) continue;
                _syncingVolume = true;
                SpotifyVolume.IsEnabled = actual.HasValue;
                SpotifyVolume.Value = actual ?? 0;
                SpotifyVolumeLabel.Text = actual.HasValue ? $"{actual} %" : "–";
                _syncingVolume = false;
            } while (_pendingVolume != null);
            _nextVolumeRead = Environment.TickCount64 + 3000;
        }
        finally { _mixerBusy = false; }
    }

    private void ShowSpotifyProgress(GlobalSystemMediaTransportControlsSession session, bool playing)
    {
        SpotifyRemaining.Text = "";
        SpotifyProgress.Visibility = Visibility.Hidden;
        try
        {
            var timeline = session.GetTimelineProperties();
            double duration = (timeline.EndTime - timeline.StartTime).TotalSeconds;
            if (duration <= 0) return;
            double position = (timeline.Position - timeline.StartTime).TotalSeconds;
            if (playing && timeline.LastUpdatedTime != default)
                position += Math.Max(0, (DateTimeOffset.UtcNow - timeline.LastUpdatedTime).TotalSeconds)
                    * (session.GetPlaybackInfo()?.PlaybackRate ?? 1);
            position = Math.Clamp(position, 0, duration);
            SpotifyProgress.Value = position / duration;
            SpotifyProgress.Visibility = Visibility.Visible;
            var left = TimeSpan.FromSeconds(Math.Ceiling(duration - position));
            SpotifyRemaining.Text = $"−{(int)left.TotalMinutes}:{left.Seconds:00}";
        }
        catch (Exception) { /* Windows provides no timeline for some streams. */ }
    }

    private async Task ShowSpotifyCoverAsync(GlobalSystemMediaTransportControlsSessionMediaProperties track)
    {
        var key = (track.Title, track.Artist, track.AlbumTitle);
        if (_coverKey == key) return;
        SpotifyCover.Source = null;
        try
        {
            if (track.Thumbnail == null) return;
            _coverKey = key;
            using var thumbnail = await track.Thumbnail.OpenReadAsync();
            if (thumbnail.Size is 0 or > 8 * 1024 * 1024) return;
            using var data = new MemoryStream();
            using var stream = thumbnail.AsStreamForRead();
            await stream.CopyToAsync(data);
            data.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 100;
            image.StreamSource = data;
            image.EndInit();
            image.Freeze();
            if (IsVisible && _coverKey == key) SpotifyCover.Source = image;
        }
        catch (Exception) { /* The locally supplied thumbnail is optional. */ }
    }

    private async Task<GlobalSystemMediaTransportControlsSession?> SpotifySessionAsync()
    {
        _media ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        return _media.GetSessions().Where(item =>
            Path.GetFileName(item.SourceAppUserModelId).Equals("Spotify.exe", StringComparison.OrdinalIgnoreCase) ||
            item.SourceAppUserModelId.Equals("Spotify", StringComparison.OrdinalIgnoreCase) ||
            item.SourceAppUserModelId.StartsWith("SpotifyAB.SpotifyMusic_", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(item => item.GetPlaybackInfo()?.PlaybackStatus == Playback.Playing)
            .FirstOrDefault();
    }

    private async Task ResumeSpotifyAsync(KickoffCountdown countdown)
    {
        try
        {
            var session = await SpotifySessionAsync();
            if (session == null || _shutdown || _simulation || !_settings.ResumeSpotifyAtKickoff ||
                countdown != _kickoff || countdown.Step(Environment.TickCount64) is not > 0) return;
            var info = session.GetPlaybackInfo();
            if (info?.PlaybackStatus != Playback.Paused || !info.Controls.IsPlayEnabled) return;
            // Play is idempotent even if the user resumed playback in the meantime.
            if (await session.TryPlayAsync()) RefreshSpotify(this, EventArgs.Empty);
        }
        catch (Exception)
        {
            // A closed session must not interrupt game capture.
            _media = null;
        }
    }

    private async void SpotifyCommand(object sender, RoutedEventArgs args)
    {
        if (!SpotifyControls.IsEnabled) return;
        SpotifyControls.IsEnabled = false;
        bool accepted = false;
        try
        {
            var session = await SpotifySessionAsync();
            if (session == null) return;
            var info = session.GetPlaybackInfo();
            var controls = info.Controls;
            if (sender == SpotifyPrevious && controls.IsPreviousEnabled)
                accepted = await session.TrySkipPreviousAsync();
            else if (sender == SpotifyNext && controls.IsNextEnabled)
                accepted = await session.TrySkipNextAsync();
            else if (sender == SpotifyToggle)
            {
                if (info.PlaybackStatus == Playback.Playing && controls.IsPauseEnabled)
                    accepted = await session.TryPauseAsync();
                else if (info.PlaybackStatus == Playback.Paused && controls.IsPlayEnabled)
                    accepted = await session.TryPlayAsync();
            }
            if (accepted) await Task.Delay(250);
        }
        catch (Exception) { _media = null; }
        finally
        {
            SpotifyControls.IsEnabled = true;
            RefreshSpotify(this, EventArgs.Empty);
            if (!accepted) SpotifyStatus.Text = "Spotify · Aktion nicht verfügbar";
        }
    }

    private async void RefreshSpotify(object? sender, EventArgs args)
    {
        if (_readingSpotify || !IsVisible) return;
        _readingSpotify = true;
        try
        {
            var session = await SpotifySessionAsync();
            var info = session?.GetPlaybackInfo();
            if (session != null && info != null && info.PlaybackStatus is Playback.Playing or Playback.Paused)
            {
                var track = await session.TryGetMediaPropertiesAsync();
                if (IsVisible && !string.IsNullOrWhiteSpace(track?.Title))
                {
                    bool playing = info.PlaybackStatus == Playback.Playing;
                    SpotifyStatus.Text = playing ? "Spotify" : "Spotify · pausiert";
                    SpotifyPrevious.IsEnabled = info.Controls.IsPreviousEnabled;
                    SpotifyNext.IsEnabled = info.Controls.IsNextEnabled;
                    SpotifyToggle.IsEnabled = playing ? info.Controls.IsPauseEnabled : info.Controls.IsPlayEnabled;
                    SpotifyToggle.Content = playing ? "\uE769" : "\uE768";
                    string label = playing ? "Pausieren" : "Fortsetzen";
                    SpotifyToggle.ToolTip = label;
                    System.Windows.Automation.AutomationProperties.SetName(SpotifyToggle, label);
                    SpotifyTrack.Text = string.IsNullOrWhiteSpace(track.Artist) ? track.Title : $"{track.Title} – {track.Artist}";
                    SpotifyCard.Visibility = Visibility.Visible;
                    ShowSpotifyProgress(session, playing);
                    if (Environment.TickCount64 >= _nextVolumeRead) UpdateSpotifyMixer();
                    await ShowSpotifyCoverAsync(track);
                    return;
                }
            }
        }
        catch (Exception)
        {
            // Windows can revoke a media session when the other app exits.
            _media = null;
        }
        finally { _readingSpotify = false; }
        SpotifyCard.Visibility = Visibility.Collapsed;
        SpotifyTrack.Text = "";
        _coverKey = null;
        SpotifyCover.Source = null;
    }
}
