using System.Globalization;
using System.Text.Json.Nodes;

namespace RocketViewer;

internal sealed record ReplayNames(string First = "", string Second = "");

internal static class ReplayStatistics
{
    private static string Key(string? id) => Guid.TryParse(id, out var guid) ? guid.ToString("N") : id ?? "";

    internal static Dictionary<int,string> Assign(Replay replay, Settings settings, ReplayNames aliases)
    {
        var names = Settings.Slots.ToDictionary(slot => slot, slot =>
            (slot == "spieler1" ? aliases.First : aliases.Second)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Append(settings.PlayerNames.GetValueOrDefault(slot)?.Trim() ?? "")
            .Where(name => name.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase));
        var result = new Dictionary<int,string>();
        foreach (var slot in Settings.Slots)
        {
            var matches = Enumerable.Range(0, replay.Players.Length).Where(i =>
                names[slot].Contains(replay.Players[i].Name) &&
                names.Values.Count(set => set.Contains(replay.Players[i].Name)) == 1).ToArray();
            if (matches.Length == 1) result[matches[0]] = slot;
        }
        return result;
    }

    internal static bool Date(Replay replay, out DateTime date) =>
        DateTime.TryParseExact(replay.Date, ["yyyy-MM-dd HH-mm-ss", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd:HH-mm"],
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal, out date);

    internal static int Merge(IEnumerable<Replay> library, Settings settings, ReplayNames aliases,
        JsonArray recent, JsonArray totals, JsonArray days, string period)
    {
        var cutoff = int.TryParse(period, out int n) ? DateTime.UtcNow.AddDays(-n) : DateTime.MinValue;
        var seen = Settings.Slots.ToDictionary(slot => slot, _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        foreach (var total in totals.OfType<JsonObject>())
            if (total["samples"] is JsonArray samples && seen.TryGetValue(total["player"]!.ToString(), out var ids))
                foreach (var row in samples) ids.Add(Key(row?["guid"]?.ToString()));
        foreach (var match in recent.OfType<JsonObject>())
            if (match["recordings"] is JsonArray recordings)
                foreach (var row in recordings.OfType<JsonObject>())
                    if (seen.TryGetValue(row["player"]?.ToString() ?? "", out var ids))
                        ids.Add(Key(match["match_guid"]?.ToString()));

        var added = new List<(string Slot, string Day, ReplayPlayer Player, int? Winner)>();
        foreach (var replay in library)
        {
            if (!Date(replay, out var date) || date < cutoff) continue;
            string id = Key(replay.MatchGuid);
            if (id.Length == 0) id = replay.Id.Length > 0 ? Key(replay.Id) : replay.Path;
            foreach (var (index,slot) in Assign(replay, settings, aliases))
            {
                if (!seen[slot].Add(id)) continue;
                added.Add((slot, date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), replay.Players[index],
                    replay.Blue == replay.Orange ? null : replay.Blue > replay.Orange ? 0 : 1));
            }
        }
        foreach (bool daily in new[] { false, true })
        foreach (var group in added.GroupBy(x => (x.Slot, Day: daily ? x.Day : null)))
        {
            var target = daily ? days : totals;
            var row = target.OfType<JsonObject>().FirstOrDefault(r => r["player"]?.ToString() == group.Key.Slot
                && r["day"]?.ToString() == group.Key.Day);
            if (row == null)
            {
                row = new JsonObject { ["player"] = group.Key.Slot, ["day"] = group.Key.Day };
                target.Add(row);
            }
            void Add(string key, int amount) => row[key] = (row[key]?.GetValue<int>() ?? 0) + amount;
            Add("matches", group.Count());
            Add("wins", group.Count(x => x.Winner == x.Player.Team));
            Add("losses", group.Count(x => x.Winner != null && x.Winner != x.Player.Team));
            Add("unknown", group.Count(x => x.Winner == null));
            void Metric(string key, Func<ReplayPlayer, int> value)
            {
                var values = group.Select(x => (double)value(x.Player)).ToList();
                int previous = row[key + "_samples"]?.GetValue<int>() ?? 0;
                row[key] = (row[key]?.GetValue<double>() ?? 0) + values.Sum();
                Add(key + "_samples", values.Count);
                if (daily) return;
                if (row["samples"] is JsonArray samples)
                    values.AddRange(samples.Where(x => x?[key] != null).Select(x => x![key]!.GetValue<double>()));
                values.Sort();
                row[key + "_median"] = values.Count == previous + group.Count()
                    ? (values[(values.Count - 1) / 2] + values[values.Count / 2]) / 2 : null;
            }
            Metric("goals", p => p.Goals);
            Metric("shots", p => p.Shots);
            Metric("assists", p => p.Assists);
            Metric("saves", p => p.Saves);
            Metric("points", p => p.Score);
        }
        return added.Count;
    }
}
