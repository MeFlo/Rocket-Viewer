using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;

namespace RocketViewer;

public partial class MainWindow
{
    private sealed record SharedTrack(string title, string artist);
    private sealed record TrackResponse(SharedTrack? track);

    // Independent of the upload queue: never persist music or retry stale titles.
    private async Task WatchPartnerTrackAsync(Settings settings, CancellationToken token)
    {
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(5),
            MaxResponseContentBufferSize = 16384
        };
        http.DefaultRequestHeaders.Authorization = new("Bearer", settings.Token);
        string url = settings.Server.TrimEnd('/') + "/api/now-playing";
        while (!token.IsCancellationRequested)
        {
            int delay = 5;
            SharedTrack? other = null;
            string status;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (_settings.ShareSpotifyTitle)
                {
                    var current = await PlayingSpotifyAsync().WaitAsync(TimeSpan.FromSeconds(3), token);
                    var track = current is { } song ? new SharedTrack(song.Title, song.Artist) : null;
                    using var bytes = new MemoryStream();
                    using (var gzip = new GZipStream(bytes, CompressionLevel.Fastest))
                        JsonSerializer.Serialize(gzip, new { version = 1, track });
                    request.Method = HttpMethod.Post;
                    request.Content = new ByteArrayContent(bytes.ToArray());
                    request.Content.Headers.ContentType = new("application/json");
                    request.Content.Headers.ContentEncoding.Add("gzip");
                }
                using var response = await http.SendAsync(request, token);
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    status = "Zum Teilen von Titeln den Rocket-Viewer-Server aktualisieren.";
                    delay = 60;
                }
                else
                {
                    response.EnsureSuccessStatusCode();
                    other = JsonSerializer.Deserialize<TrackResponse>(await response.Content.ReadAsStringAsync(token))?.track;
                    status = _settings.ShareSpotifyTitle
                        ? "Freigabe aktiv · Nur während der Wiedergabe, auch im Infobereich."
                        : "Dein Titel bleibt lokal.";
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException
                                        or TimeoutException or IOException)
            {
                status = "Musikfreigabe momentan nicht erreichbar.";
                delay = 15;
            }
            if (token.IsCancellationRequested) return;
            MusicSharingStatus.Text = status;
            string partner = _settings.NameFor(_settings.Player == "spieler1" ? "spieler2" : "spieler1");
            PartnerTrack.Text = other == null ? "" : $"♫  {partner} · {other.title}" +
                (string.IsNullOrWhiteSpace(other.artist) ? "" : $" – {other.artist}");
            PartnerTrack.Visibility = other == null ? Visibility.Collapsed : Visibility.Visible;
            try { await Task.Delay(TimeSpan.FromSeconds(delay), token); }
            catch (OperationCanceledException) { return; }
        }
    }
}
