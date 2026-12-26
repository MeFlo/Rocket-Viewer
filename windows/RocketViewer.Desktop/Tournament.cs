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

    // Kept for compatibility with earlier clients and regression checks. Never use as a live schedule.
    // Epic Games, EU schedule in UTC. Special events can differ from this weekly plan.
    // https://www.epicgames.com/help/c-37599050/c-32343914/a16700419
    internal static Tournament WeeklyEstimate(DateTimeOffset now)
    {
        var day = new DateTimeOffset(now.UtcDateTime.Date);
        bool weekend = day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
        foreach (int hour in new[] {13,14,15,17,18,19,21})
        {
            if ((hour == 14 && !weekend) || (hour == 18 && weekend)) continue;
            var start = day.AddHours(hour);
            if (start > now) return new(start, hour switch {
                13 => "Extra-Modus", 15 or 19 => "2v2 Soccar", 17 or 21 => "3v3 Soccar",
                _ => "Soccar oder Heatseeker"
            });
        }
        return new(day.AddDays(1).AddHours(13),"Extra-Modus");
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
