using System.Globalization;
using System.Text.Json.Nodes;

namespace RocketViewer;

internal sealed record DisplayEvent(string Id, DateTimeOffset Time, string Kind, string Text, string Source, bool Personal)
{
    public string Clock => Time.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture);
    public string Badge => Kind switch
    {
        "goal" => "TOR", "save" => "PARADE", "shot" => "SCHUSS", "demo" => "DEMOLIERUNG",
        "assist" => "VORLAGE", "bar" => "LATTE", "end" => "MATCHENDE", _ => "MATCH"
    };
}

internal static class LiveEventFeed
{
    internal static DisplayEvent? From(string id, string? time, string? packet, JsonObject? data, string ownSlot, string source,
        string? localDemolisherName = null, Settings? settings = null, string? localActorName = null)
    {
        string Label(JsonObject? person, string slot) => PlayerLabel(person,slot,settings);
        if (!DateTimeOffset.TryParse(time, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
            return null;
        if (packet == "GoalScored")
        {
            if (!IsGoal(data)) return null;
            var scorer = data?["Scorer"] as JsonObject;
            bool self = Own(scorer, ownSlot);
            return new(id, at, "goal", self ? "Du hast ein Tor erzielt." : $"{localActorName ?? Label(scorer, ownSlot)} erzielt ein Tor.", source, self);
        }
        if (packet == "MatchEnded") return new(id, at, "end", "Das Match ist beendet.", source, false);
        if (packet == "CrossbarHit") return new(id, at, "bar", "Der Ball trifft die Latte.", source, false);
        if (packet is "PlayerJoined" or "PlayerLeft")
            return new(id, at, "match", $"{Label(data, ownSlot)} {(packet == "PlayerJoined" ? "tritt bei" : "verlässt das Match")}.", source, false);
        if (packet != "StatfeedEvent") return null;

        string? kind = GameCapture.Str(data, "EventName");
        var actor = data?["MainTarget"] as JsonObject;
        var target = data?["SecondaryTarget"] as JsonObject;
        string player = localActorName ?? Label(actor, ownSlot);
        bool own = Own(actor, ownSlot);
        if (GameCapture.IsDemolition(kind))
        {
            bool destroyed = Own(target, ownSlot);
            string attacker = localDemolisherName ?? (player == "Ein Spieler" ? "einem anderen Spieler" : player);
            return new(id, at, "demo",
                destroyed ? $"Du wurdest von {attacker} zerstört."
                    : own ? $"Du hast {Label(target, ownSlot)} zerstört."
                    : target is null ? $"{player} erzielt eine Demolierung."
                    : $"{player} zerstört {Label(target, ownSlot)}.", source, own || destroyed);
        }
        return kind?.ToLowerInvariant() switch
        {
            "save" or "epicsave" or "epic_save" => new(id, at, "save",
                own ? "Du hast gehalten." : $"{player} hält den Ball.", source, own),
            "shot" or "shotongoal" or "shotontarget" or "shot_on_goal" => new(id, at, "shot",
                own ? "Du hast geschossen." : $"{player} schießt.", source, own),
            "assist" => new(id, at, "assist", own ? "Du hast das Tor vorbereitet." : $"{player} gibt die Vorlage.", source, own),
            _ => null
        };
    }

    internal static double? GoalSpeedKmh(JsonObject? data) =>
        data?["GoalSpeed"] is JsonValue value && value.TryGetValue<double>(out double speed) &&
        double.IsFinite(speed) && speed > 0 ? speed : null;

    internal static bool IsGoal(JsonObject? data) =>
        data?["GoalSpeed"] is not JsonValue speed || !speed.TryGetValue<double>(out double raw) ||
        raw != 0 || GameCapture.Integer(data, "GoalTime") is not 0;

    internal static DisplayEvent OwnCounter(string id, string at, string metric, int amount)
    {
        var time = DateTimeOffset.Parse(at, CultureInfo.InvariantCulture);
        bool shot = metric == "Shots";
        string label = shot ? (amount == 1 ? "Schuss" : "Schüsse") : (amount == 1 ? "Parade" : "Paraden");
        return new(id, time, shot ? "shot" : "save", $"Du · {amount} {label}", "Mein Match", true);
    }

    private static bool Own(JsonObject? player, string slot) => GameCapture.Str(player, "PlayerSlot") == slot;

    private static string PlayerLabel(JsonObject? player, string ownSlot, Settings? settings) => GameCapture.Str(player, "PlayerSlot") switch
    {
        var slot when slot == ownSlot => "Du",
        "spieler1" => settings?.NameFor("spieler1") ?? "Spieler 1",
        "spieler2" => settings?.NameFor("spieler2") ?? "Spieler 2",
        _ => GameCapture.Str(player, "DisplayName") ?? (GameCapture.Integer(player, "Participant") is int number ? $"Teilnehmer {number}" : "Ein Spieler")
    };
}
