using static RatingTests;

internal static class LogTests
{
    internal static void Run(string folder)
    {
        string deck1 = string.Join(",", Enumerable.Range(0, 30)), deck2 = string.Join(",", Enumerable.Range(100, 30));
        string Row(int game, int result, string players) => string.Join("\t", game, result, 12, "MAGE", "ROGUE", "0,1", "100,101", deck1, deck2, "3:1", "104:2") + players;
        const string Named = "\tstrong\tplain";
        string file = Path.Combine(folder, "read.tsv");
        File.WriteAllLines(file, new[] { "#ArenaRatings log 1\tseed=1", Row(0, 1, Named), Row(1, 0, Named), Row(2, -1, Named), Row(3, 1, Named).Substring(0, 60) });
        var log = Read(file, 1);
        Check(log.Count == 2 && log[0].Id == 0 && log[1].Id == 2, "Draws, cut rows and the header should be left out, and nothing else.");
        Check(log[0].FirstWon && !log[1].FirstWon && RatingFile.Classes[log[0].Class(0)] == "MAGE" && RatingFile.Classes[log[0].Class(1)] == "ROGUE"
            && log.Players[log[0].Player(1)] == "plain" && log.Deck(1, 1)[29] == 129, "A row was read wrong.");

        // An older log: no header and no players.
        File.WriteAllLines(file, Enumerable.Range(0, 32).Select(game => Row(game, 1, "")));
        Check(Read("old=" + file, 1) is var old && old.Count == 32 && old.Players.Single() == "old", "An older log should be read with PLAYER=LOG.");
        Check(Read("old=" + file, 2).Count == 16, "--every 2 should read half of the games.");
        try { Read(file, 1); throw new Exception("A log without players was read."); } catch (ArgumentException) { }
        Console.WriteLine("PASS reading logs: header, draws, cut rows, older logs");
    }
    private static GameLog Read(string source, int every)
    {
        var log = new GameLog();
        log.Read(source, RatingFile.Classes, RatingPool.Cards.Length, every);
        return log;
    }
}
