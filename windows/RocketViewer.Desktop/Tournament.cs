using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace RocketViewer;

internal sealed record Tournament(DateTimeOffset Start, string Mode)
{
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
