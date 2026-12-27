using System.Diagnostics;
using static RatingTests;

// The program as a contributor starts it. Every start loads the cards, so there are few.
internal static class CommandTests
{
    private const string Continued = "a log is only continued by what started it: ";

    internal static void Run(string folder, string cards)
    {
        Options(folder, cards);
        string log = Path.Combine(folder, "games.tsv"), whole = Path.Combine(folder, "whole.tsv"), list = Path.Combine(folder, "lists");

        // Every decision is also made without the shortcuts, and the run stops if one differs.
        string said = Games(0, cards, whole, "--count", "4", "--threads", "3", "--check", "1");
        Check(said.Contains("4 games") && said.Contains("failed 0, moves without a search 0 of"), "The games did not run clean: " + said);
        var rows = File.ReadAllLines(whole);
        Check(rows.Length == 5 && rows[0].StartsWith("#ArenaRatings log 1\tseed=180000000\tlists=none\t"), "The log has no header: " + rows[0]);
        var players = rows.Skip(1).SelectMany(row => row.Split('\t')[11..13]).ToHashSet();
        Check(players.SetEquals(new[] { "strong", "plain", "simple" }), "These games should show every kind of player, not only: " + string.Join(", ", players));
        Console.WriteLine("PASS four complete games, every decision checked: " + said.Split('\n')[0].Trim());

        // Stopped after one game and in the middle of a row, then continued.
        Games(0, cards, log, "--count", "1", "--threads", "1", "--check", "0");
        File.AppendAllText(log, "1\t1\t14\tMAG");
        said = Games(0, cards, log, "--count", "4", "--threads", "2", "--check", "0");
        Check(said.Contains("3 games"), "A continued log should play the missing games only: " + said);
        Check(File.ReadAllLines(log).Order().SequenceEqual(rows.Order()), "A continued log differs from one that was not interrupted.");
        Console.WriteLine("PASS a continued log equals an uninterrupted one, with other threads and checks");

        string before = File.ReadAllText(log);
        Check(Games(3, cards, log, "--count", "5", "--seed", "5").Contains("seed 180000000, now 5"), Continued + "seed");
        Directory.CreateDirectory(list);
        foreach (var c in RatingPool.Classes) { File.WriteAllText(Path.Combine(list, "pick_" + c + ".tsv"), ""); File.WriteAllText(Path.Combine(list, "open_" + c + ".tsv"), ""); }
        Check(Games(3, cards, log, "--count", "5", "--lists", list).Contains("lists none, now "), Continued + "lists");
        File.WriteAllText(log, before.Replace("program=", "program=0"));
        Check(Games(3, cards, log, "--count", "5").Contains("(program 0"), Continued + "program");
        File.WriteAllLines(log, rows.Skip(1));
        Check(Games(3, cards, log, "--count", "5").Contains("does not say what its games were played with"), Continued + "a log without a header");
        Check(File.ReadAllLines(log).SequenceEqual(rows.Skip(1)), "A refused log was changed.");
        Console.WriteLine("PASS a log is not continued with another seed, other lists or another program");
    }

    private static void Options(string folder, string cards)
    {
        string log = Path.Combine(folder, "none.tsv");
        void Refuses(string message, params string[] args)
        {
            string said = Start(2, args);
            Check(said.Contains(message) && said.Contains("ArenaRatings games --classic FILE"), $"'{string.Join(" ", args)}' should say '{message}' and how to use the program, not: {said}");
        }
        Refuses("Unknown command.", "play");
        Refuses("Bad option: --game", "games", "--game", "5");
        Refuses("Bad option: rest", "games", "--out", log, "rest");
        Refuses("--count needs a value.", "games", "--count");
        Refuses("Given twice: --out", "games", "--out", log, "--out", log);
        Refuses("--classic is missing.", "games", "--out", log);
        Refuses("--count needs a whole number of at least 1, not many.", "games", "--classic", cards, "--out", log, "--count", "many");
        Refuses("No log to read.", "model", "--classic", cards, "--out", folder);
        Check(!File.Exists(log), "A refused command left a log.");
        Console.WriteLine("PASS option errors");
    }

    private static string Games(int exit, string cards, string log, params string[] more) => Start(exit, new[] { "games", "--classic", cards, "--out", log }.Concat(more).ToArray());
    private static string Start(int exit, params string[] args)
    {
        // tests/run.py starts this program with the dotnet it was given; the program under test gets the same one.
        string host = Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet" ? Environment.ProcessPath : "dotnet";
        var start = new ProcessStartInfo(host) { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "ArenaRatings.dll"));
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start);
        var errors = process.StandardError.ReadToEndAsync();
        string said = process.StandardOutput.ReadToEnd() + errors.Result;
        process.WaitForExit();
        Check(process.ExitCode == exit, $"'{string.Join(" ", args)}' ended with {process.ExitCode}, not {exit}: {said}");
        return said;
    }
}
