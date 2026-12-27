using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

internal static class Program
{
    private const string Usage = @"ArenaRatings games --classic FILE --out FILE [--lists FOLDER] [--seed N] [--first N] [--count N] [--threads N] [--check N]
  Plays Arena games between drafted decks and adds a row for each to the log. Started again with the same settings, it goes on where the log ends.
  --lists    pick_CLASS.tsv and open_CLASS.tsv: card name and value, for the draft picks and the opening hand. Without them picks are random.
  --check    decide one in N moves also without the shortcuts, and stop if that gives another move (200; 1 for every move, 0 for none)
ArenaRatings model --classic FILE --out FOLDER [--every N] [--threads N] LOG ...
  Makes the nine data files, a list of all card values and a report from played games.
  LOG        a log of the games command, or PLAYER=LOG for an older log that is all by one player
  --every    only one in N games, for a trial
--classic: the Classic card file made from your own client (tools/classic_match_cache.py)";

    internal static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            string command = args.FirstOrDefault();
            if (command == "games") return Games(new Options(args.Skip(1), "classic", "out", "lists", "seed", "first", "count", "threads", "check"));
            if (command == "model") return Model(new Options(args.Skip(1), "classic", "out", "every", "threads"));
            throw new ArgumentException("Unknown command.");
        }
        catch (Exception e) when (e is SpeedCheck.Failure || e is InvalidOperationException) { Console.Error.WriteLine(e.Message); return 3; }
        catch (Exception e) when (e is ArgumentException || e is FormatException || e is IOException || e is InvalidDataException || e is System.Xml.XmlException)
        { Console.Error.WriteLine(e.Message); Console.Error.WriteLine(Usage); return 2; }
    }

    private static int Games(Options options)
    {
        if (options.Rest.Count > 0) throw new ArgumentException("Bad option: " + options.Rest[0]);
        var settings = new RatingGames.Settings { Classic = options.Needed("classic"), Output = options.Needed("out"),
            Lists = options.Text("lists") };
        settings.Seed = options.Number("seed", settings.Seed, 0); settings.First = options.Number("first", settings.First, 0);
        settings.Count = options.Number("count", settings.Count, 1); settings.Threads = options.Number("threads", settings.Threads, 1);
        settings.CheckEvery = options.Number("check", settings.CheckEvery, 0);
        RatingPool.Load(settings.Classic);
        return new RatingGames(settings).Run() == 0 ? 0 : 1;
    }

    private static int Model(Options options)
    {
        if (options.Rest.Count == 0) throw new ArgumentException("No log to read.");
        string classic = options.Needed("classic"), folder = options.Needed("out"); int threads = options.Number("threads", Environment.ProcessorCount, 1), every = options.Number("every", 1, 1);
        RatingPool.Load(classic);
        var cards = CardText.Pool(); var report = new List<string>();
        void Say(string line) { Console.WriteLine(line); report.Add(line); }
        var log = new GameLog();
        foreach (string source in options.Rest) log.Read(source, RatingFile.Classes, cards.Length, every);
        var study = new RatingStudy(log, cards, RatingFile.Classes.Length, threads, Say);
        study.Run();
        new RatingFile(study, cards, File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "arena", "arena-rules-v1.json"))).Write(folder, threads);
        File.WriteAllLines(Path.Combine(folder, "report.txt"), report);
        return 0;
    }

    // --name value, and what is left over.
    private sealed class Options
    {
        private readonly Dictionary<string, string> named = new Dictionary<string, string>();
        internal readonly List<string> Rest = new List<string>();
        internal Options(IEnumerable<string> args, params string[] known)
        {
            string name = null;
            foreach (string arg in args)
                if (name != null) { if (!named.TryAdd(name, arg)) throw new ArgumentException("Given twice: --" + name); name = null; }
                else if (!arg.StartsWith("--", StringComparison.Ordinal)) Rest.Add(arg);
                else if (!known.Contains(name = arg.Substring(2))) throw new ArgumentException("Bad option: " + arg);
            if (name != null) throw new ArgumentException("--" + name + " needs a value.");
        }
        internal string Text(string name) => named.GetValueOrDefault(name);
        internal string Needed(string name) => Text(name) ?? throw new ArgumentException("--" + name + " is missing.");
        internal int Number(string name, int otherwise, int least)
        {
            if (!(Text(name) is string text)) return otherwise;
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number) && number >= least ? number
                : throw new ArgumentException($"--{name} needs a whole number of at least {least}, not {text}.");
        }
    }
}
