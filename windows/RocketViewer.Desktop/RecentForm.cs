using System.Text.Json.Nodes;

namespace RocketViewer;

internal sealed record FormCell(string Code, string Description, bool Latest, int? Goals=null);

internal static class RecentForm
{
    internal static int Capacity(double width) => Math.Clamp((int)((width-345)/38), 5, 30);

    internal static object Row(JsonArray history,string slot,string name,int count)
    {
        var all=For(history,slot,30);
        var cells=all.TakeLast(count).ToArray();
        var known=cells.Where(c=>c.Code is "S" or "N").ToArray();
        var rate=known.Length==0?"–":(100d*known.Count(c=>c.Code=="S")/known.Length).ToString("0.#")+" %";
        var goals=cells.Average(c=>c.Goals)?.ToString("0.00")??"–";
        var code=all[^1].Code;
        int run=all.Reverse().TakeWhile(c=>c.Code==code).Count();
        string streak=code is "S" or "N" ? $"{run}{(run==all.Count(c=>c.Code!="–")?"+":"")} {code}" : "–";
        return new { Name=name, Cells=cells, Rate=rate, Goals=goals, Streak=streak, Code=code };
    }

    internal static FormCell[] For(JsonArray history, string slot,int count=5)
    {
        var cells = new List<FormCell>();
        foreach (var match in history.OfType<JsonObject>())
        {
            if (match["recordings"] is not JsonArray sources) continue;
            var rows = sources.OfType<JsonObject>().ToArray();
            var own = rows.FirstOrDefault(r => GameCapture.Str(r,"player") == slot);
            if (own is null || GameCapture.Str(own,"type") is not ("ranked" or "casual" or "turnier")) continue;
            if (!rows.Any(r => r["ended"] != null) && own["left"] == null) continue;
            var winners = rows.Select(r => GameCapture.Integer(r,"winner")).Where(n => n is 0 or 1).Distinct().ToArray();
            var players = own["state"]?["Players"] as JsonArray;
            var player = players?.OfType<JsonObject>().FirstOrDefault(p => GameCapture.Str(p,"PlayerSlot") == slot);
            var team = GameCapture.Integer(player,"TeamNum");
            var code = winners.Length != 1 || team is not (0 or 1) ? "?" : winners[0] == team ? "S" : "N";
            string result = code switch { "S" => "Sieg", "N" => "Niederlage", _ => "Ergebnis unbekannt" };
            if (DateTimeOffset.TryParse(GameCapture.Str(match,"latest_at"),out var time))
                result += $" · {time.LocalDateTime:g}";
            cells.Add(new(code,result,cells.Count == 0,GameCapture.Integer(player,"Goals")));
            if (cells.Count == count) break;
        }
        while (cells.Count < count) cells.Add(new("–","Kein weiteres Match geladen",false));
        cells.Reverse();
        return cells.ToArray();
    }
}
