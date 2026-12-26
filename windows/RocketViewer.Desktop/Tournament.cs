using System.Globalization;
using System.Diagnostics;
using System.Text;
using System.Net;
using System.Text.RegularExpressions;

namespace RocketViewer;

internal sealed record Tournament(DateTimeOffset Start, string Mode)
{
    internal static async Task<Tournament[]> Download()
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"curl.exe")) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8,
            ArgumentList = { "-q", "--fail", "--silent", "--location", "--proto", "=https",
                "--max-time", "12", "--max-filesize", "1000000", "--user-agent", "RocketViewer/1.0",
                "https://rocket-league.com/tournaments" }
        };
        using var request = Process.Start(start) ?? throw new IOException();
        string html = await request.StandardOutput.ReadToEndAsync().ConfigureAwait(false);
        await request.WaitForExitAsync().ConfigureAwait(false);
        return request.ExitCode == 0 ? Parse(html) : [];
    }

    internal (string Text, int MinutesThreshold) Countdown(DateTimeOffset now)
    {
        var remaining = Start - now;
        if (remaining <= TimeSpan.Zero) return ("", 0);
        var seconds = (long)Math.Ceiling(remaining.TotalSeconds);
        return ($"{seconds / 3600:00}:{seconds / 60 % 60:00}:{seconds % 60:00}",
            seconds <= 300 ? 5 : seconds <= 900 ? 15 : 0);
    }

    internal static Tournament[] Parse(string html)
    {
        var schedule = new List<Tournament>();
        foreach (var block in html.Split("<li class=\"rlg-tournament__item\">").Skip(1))
        {
            var item = block.Split("</li>", 2)[0];
            if (!item.Contains("data-region=\"EU\"")) continue;
            var mode = Regex.Match(item, @"<h2>([^<]{1,100})</h2>");
            var time = Regex.Match(item, "data-time=\"([^\"]{19})\"");
            if (mode.Success && DateTimeOffset.TryParseExact(time.Groups[1].Value,
                "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var start))
                schedule.Add(new(start, WebUtility.HtmlDecode(mode.Groups[1].Value).Trim()));
        }
        return schedule.OrderBy(t => t.Start).ToArray();
    }

    internal static Tournament? Next(Tournament[] schedule, DateTimeOffset now) =>
        schedule.FirstOrDefault(t => t.Start > now);
}
