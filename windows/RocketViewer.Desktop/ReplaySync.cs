using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RocketViewer;

internal static class ReplaySync
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(12) };

    internal static JsonObject? Packet(Replay replay, Settings settings, ReplayNames aliases)
    {
        if (!ReplayStatistics.Date(replay, out var date)) return null;
        string id = string.IsNullOrEmpty(replay.MatchGuid) || replay.MatchGuid.Trim('0','-').Length == 0
            ? replay.Id : replay.MatchGuid;
        if (string.IsNullOrEmpty(id)) return null;
        var assignments = ReplayStatistics.Assign(replay, settings, aliases);
        int Seconds(int frames) => replay.Fps >= 1 ? (int)(frames / replay.Fps) : 0;
        int? Scorer(ReplayGoal goal)
        {
            var indices = Enumerable.Range(0, replay.Players.Length)
                .Where(i => replay.Players[i].Name == goal.Player && replay.Players[i].Team == goal.Team).ToArray();
            return indices.Length == 1 ? indices[0] : null;
        }
        var packet = JsonSerializer.SerializeToNode(new {
            version = 1, id = id.ToLowerInvariant().Replace("-", ""), at = date, arena = replay.Map,
            blue = replay.Blue, orange = replay.Orange, seconds = Seconds(replay.Frames),
            players = replay.Players.Select((p,i) => new {
                PlayerSlot = assignments.GetValueOrDefault(i), TeamNum = p.Team,
                p.Goals, p.Shots, p.Saves, p.Assists, p.Score
            }),
            goals = replay.Goals.Select(g => new { team = g.Team, second = Seconds(g.Frame), scorer = Scorer(g) })
        })!.AsObject();
        packet["revision"] = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(packet)));
        return packet;
    }

    internal static async Task<(string Status, bool Changed)> Run(Replay[] library, Settings settings, ReplayNames aliases)
    {
        string endpoint = settings.Server.TrimEnd('/') + "/api/replays";
        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        request.Headers.Authorization = new("Bearer", settings.Token);
        using var response = await Client.SendAsync(request);
        if (response.StatusCode == HttpStatusCode.NotFound) return ("Serverupdate für Replay-Sync erforderlich.", false);
        response.EnsureSuccessStatusCode();
        var manifest = JsonNode.Parse(await response.Content.ReadAsStringAsync())?["replays"] as JsonArray ?? throw new JsonException();
        var revisions = manifest.ToDictionary(r => r!["id"]!.ToString(), r => r!["revision"]!.ToString());
        int synced = 0, missing = 0, changed = 0, invalid = 0;
        var seen=new HashSet<string>(StringComparer.Ordinal);
        // Different local copies can have different revisions but share one server key.
        foreach (var replay in library.OrderByDescending(r=>r.Modified).ThenBy(r=>r.Path,StringComparer.OrdinalIgnoreCase))
        {
            if (Packet(replay, settings, aliases) is not { } packet) { invalid++; continue; }
            string id = packet["id"]!.ToString(), revision = packet["revision"]!.ToString();
            if(!seen.Add(id))continue;
            if (!packet["players"]!.AsArray().Any(p => p!["PlayerSlot"] != null)) missing++;
            if (revisions.GetValueOrDefault(id) != revision)
            {
                using var buffer = new MemoryStream();
                using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, true))
                    JsonSerializer.Serialize(gzip, packet);
                using var post = new HttpRequestMessage(HttpMethod.Post, endpoint);
                post.Headers.Authorization = request.Headers.Authorization;
                post.Content = new ByteArrayContent(buffer.ToArray());
                post.Content.Headers.ContentType = new("application/json");
                post.Content.Headers.ContentEncoding.Add("gzip");
                using var result = await Client.SendAsync(post);
                if (result.StatusCode == HttpStatusCode.UnprocessableEntity) continue;
                result.EnsureSuccessStatusCode();
                var ack = JsonNode.Parse(await result.Content.ReadAsStringAsync());
                if (ack?["id"]?.ToString() != id || ack["committed"]?.GetValue<bool>() != true) throw new JsonException();
                revisions[id] = revision;
                changed++;
            }
            synced++;
        }
        return ($"Server · {synced}/{seen.Count+invalid} Spiele synchronisiert · {missing} ohne Spielerzuordnung", changed > 0);
    }
}
