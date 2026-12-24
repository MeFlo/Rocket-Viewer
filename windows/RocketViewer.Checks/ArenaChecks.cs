using RocketViewer;

internal static class ArenaChecks
{
    internal static void Run()
    {
        var now = DateTimeOffset.UtcNow;
        CoachingMatch Game(int id, string arena, bool won) =>
            new(id.ToString(), "spieler1", now, "casual", "Team", won ? "Sieg" : "Niederlage",
                0, 0, 0, 0, 0, 0, 0, 0, arena);
        var games = Enumerable.Range(1, 5).Select(i => Game(i, "Stadium_P", i <= 4))
            .Concat(Enumerable.Range(6, 5).Select(i => Game(i, "NeoTokyo_P", i == 6))).ToArray();
        var report = new ArenaInsights([..games, games[0], Game(11,"OneOff_P",true),
            Game(12,"NeoTokyo_P",true) with { Slot="spieler2" },
            Game(13,"Stadium_P",true) with { Result="Offen" }, Game(14,"",true)],"spieler1");
        if (report.Games != 11 || report.Best.Single().Name != "Stadium" || report.Worst.Single().WinRate != 20)
            throw new Exception("Arenen wurden doppelt, ohne Ergebnis oder bei zu kleiner Stichprobe gewertet.");
        if (new ArenaInsights(games.Take(9),"spieler1").Best.Length != 0 ||
            new ArenaInsights(games.Select(g => g with {Result="Sieg"}),"spieler1").Worst.Length != 0)
            throw new Exception("Arena ohne ausreichenden Vergleich hervorgehoben.");

        var breaks = new BreakAdvisor();
        bool Finish(int id, int? winner = 1, string session = "a") =>
            breaks.Finish(session, id.ToString(), now.AddMinutes(id * 6), 0, winner);
        if (Finish(1) || Finish(1) || Finish(2) || !Finish(3) || Finish(4) ||
            Finish(5,0) || Finish(6) || Finish(7) || Finish(8,null) || Finish(9) ||
            Finish(10) || Finish(17) || Finish(18) || Finish(19,1,"b") ||
            Finish(20,1,"b") || !Finish(21,1,"b"))
            throw new Exception("Pausenhinweis zählt Serien, Zeitlücken oder doppelte Meldungen falsch.");
    }
}
