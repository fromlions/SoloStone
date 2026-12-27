using SabberStoneCore.Enums;
using static RatingTests;

// Games made up from values that are known here: the model must find them again, and must not find what is not there.
internal static class ModelTests
{
    private const int Games = 60000, Threads = 4;
    // Shares of a game: a spread of card values as in real games, and effects of pairs that are easy to see in so few games.
    private const double CardSpread = .025, Expensive = -.012, Partners = .025, PartnerSpread = .025;

    internal static void Run(string folder)
    {
        PrivateMembers.Check();
        var cards = SmallPool(out var link);
        var truth = new Truth(cards, link);

        var said = new List<string>();
        var plain = Study(folder, cards, truth, false, said);
        var values = cards.Select((_, i) => plain.Fit.Effect[plain.Fit.Columns.Card(i)]).ToArray();
        double same = Correlation(values, truth.Value);
        Check(same > .94, $"The card values were not found again: correlation {same:0.000}.");
        // The errors the model states must be the errors it makes: the difference of two cards is wrong by about one of them.
        double off = Math.Sqrt(Enumerable.Range(1, cards.Length - 1).Average(i => Math.Pow((values[i] - values[i - 1] - truth.Value[i] + truth.Value[i - 1])
            / plain.Fit.Error(new[] { (plain.Fit.Columns.Card(i), 1.0), (plain.Fit.Columns.Card(i - 1), -1.0) }), 2)));
        Check(off > .8 && off < 1.2, $"The card values are wrong by {off:0.00} times the error the model states.");
        foreach (var part in new[] { Part.Curve, Part.CurveByClass, Part.Kind, Part.SecondCopy, Part.OwnCopy, Part.Link })
        {
            Check(said.Any(line => line.TrimStart().StartsWith(part + " ") && line.EndsWith("FAILS, left out")), part + " should not pass the test on the other half: there is nothing to find.");
            Check(plain.Fit.Only(part).All(x => x == 0), part + " did not pass and is still in the model.");
        }
        Check(plain.Pairs == null, "Single pairs were kept where there are none.");
        Console.WriteLine($"PASS known card values found again (correlation {same:0.000}, {off:0.00} times the stated error), and every effect of pairs left out where there is none");

        said.Clear();
        var full = Study(folder, cards, truth, true, said);
        foreach (string part in new[] { "Card", "Curve", "Link", "SinglePairs" })
            Check(said.Any(line => line.TrimStart().StartsWith(part + " ") && line.EndsWith("passes")), part + " should pass the test on the other half:\n" + string.Join("\n", said));
        // What two cards do for each other and what each does alone share one zero point, so only a difference of differences can be compared.
        double Pair(int a, int b) => full.Fit.Columns.Pair(0, a, b).Sum(column => full.Fit.Effect[column]);
        int[] Minions(int least, int most) => Enumerable.Range(0, cards.Length).Where(i => cards[i].Minion && cards[i].Class == CardClass.NEUTRAL
            && cards[i].Cost >= least && cards[i].Cost <= most).ToArray();
        int[] dear = Minions(7, 20), cheap = Minions(2, 4);
        double bend = (from a in dear from b in dear where a < b from x in cheap from y in cheap where x < y
            where !truth.Joined(a, b) && !truth.Joined(a, y) && !truth.Joined(b, x) && !truth.Joined(x, y) select Pair(a, b) - Pair(a, y) - Pair(b, x) + Pair(x, y)).Average();
        Check(bend < .6 * Expensive && bend > 1.4 * Expensive, $"Two expensive cards cost {bend:0.0000} together, not about {Expensive}.");
        double partners = full.Fit.Effect[full.Fit.Columns.LinkMean] + full.Fit.Effect[full.Fit.Columns.Link(link)];
        Check(partners > .5 * Partners && partners < 1.5 * Partners, $"Linked cards gain {partners:0.0000} together, not about {Partners}.");
        var kept = full.Pairs.Kept.Where(pair => truth.Joined(pair.A, pair.B)).ToArray();
        double pairs = Correlation(kept.Select(pair => pair.Value).ToArray(), kept.Select(pair => truth.Pair(pair.A, pair.B)).ToArray());
        Check(kept.Length >= 20 && pairs > .7, $"Of the single pairs {kept.Length} were found, with correlation {pairs:0.00}.");
        Console.WriteLine($"PASS a curve effect ({100 * bend:0.0} points), a link ({100 * partners:0.0}) and {kept.Length} single pairs (correlation {pairs:0.00}) found again");

        Files(folder, cards, full, null);
        Files(folder, cards, plain, truth);
        Console.WriteLine("PASS nine data files, with and without effects of pairs");
        Chance(folder, cards);
    }

    // Some cards of every class and rarity, so that a draft always has an offer; first the beasts and the cards whose text asks for them.
    private static CardText[] SmallPool(out int link)
    {
        var pool = CardText.Pool();
        var beasts = CardText.Links(pool).Single(x => x.Name == "beast");
        var small = pool.Select((card, i) => (Card: card, Linked: beasts.Group[i] != 0)).GroupBy(x => (x.Card.Class, x.Card.Rarity))
            .SelectMany(g => g.OrderByDescending(x => x.Linked).ThenBy(x => x.Card.Id, StringComparer.Ordinal).Take(g.Key.Class == CardClass.NEUTRAL ? 9 : 2)).Select(x => x.Card).ToArray();
        link = Array.FindIndex(CardText.Links(small), x => x.Name == beasts.Name);
        return small;
    }

    private sealed class Truth
    {
        internal readonly double[] Value;
        private readonly CardText[] cards;
        private readonly CardText.Link link;
        private readonly double[,] pair;
        internal Truth(CardText[] cards, int link)
        {
            this.cards = cards; this.link = CardText.Links(cards)[link];
            var random = new Random(7);
            Value = cards.Select(_ => CardSpread * Normal(random)).ToArray();
            pair = new double[cards.Length, cards.Length];
            for (int a = 0; a < cards.Length; a++) for (int b = 0; b < a; b++) pair[a, b] = pair[b, a] = PartnerSpread * Normal(random);
        }
        internal bool Joined(int a, int b) => a != b && CardText.Link.Joined(link.Group[a], link.Group[b]);
        internal double Pair(int a, int b) => pair[a, b];
        internal double Worth(int[] deck, bool pairs)
        {
            double worth = 0;
            for (int i = 0; i < GameLog.Seen; i++)
            {
                worth += Value[deck[i]];
                for (int j = 0; pairs && j < i; j++)
                    worth += (cards[deck[i]].Cost >= 7 && cards[deck[j]].Cost >= 7 ? Expensive : 0) + (Joined(deck[i], deck[j]) ? Partners + pair[deck[i], deck[j]] : 0);
            }
            return worth;
        }
    }

    private static RatingStudy Study(string folder, CardText[] cards, Truth truth, bool pairs, List<string> said)
    {
        var study = new RatingStudy(MadeUp(folder, cards, deck => truth.Worth(deck, pairs)), cards, RatingFile.Classes.Length, Threads, said.Add);
        study.Run();
        return study;
    }
    private static GameLog MadeUp(string folder, CardText[] cards, Func<int[], double> worth)
    {
        var random = new Random(11); string file = Path.Combine(folder, "made-up.tsv");
        var pools = RatingFile.Classes.Select((_, c) => Enumerable.Range(0, cards.Length).Where(i => RatingStudy.InPool(cards[i], c)).ToArray()).ToArray();
        using (var log = new StreamWriter(file))
            for (int game = 0; game < Games; game++)
            {
                var classes = new[] { random.Next(pools.Length), random.Next(pools.Length) };
                var decks = classes.Select(c => Enumerable.Range(0, GameLog.DeckSize).Select(_ => pools[c][random.Next(pools[c].Length)]).ToArray()).ToArray();
                bool won = random.NextDouble() < .5 + worth(decks[0]) - worth(decks[1]);
                log.WriteLine(string.Join("\t", game, won ? 1 : -1, 12, RatingFile.Classes[classes[0]], RatingFile.Classes[classes[1]], "", "",
                    string.Join(",", decks[0]), string.Join(",", decks[1]), "", "", game % 3 == 0 ? "strong" : "plain", game % 5 == 0 ? "strong" : "plain"));
            }
        var read = new GameLog();
        read.Read(file, RatingFile.Classes, cards.Length, 1);
        return read;
    }

    // truth: null for values that are more than those of single cards.
    private static void Files(string folder, CardText[] cards, RatingStudy study, Truth truth)
    {
        string output = Path.Combine(folder, "values");
        string rules = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "arena", "arena-rules-v1.json"));
        new RatingFile(study, cards, rules).Write(output, Threads);
        for (int c = 0; c < RatingFile.Classes.Length; c++)
        {
            string text = File.ReadAllText(Path.Combine(output, "classic-" + RatingFile.Classes[c] + ".json"));
            var pool = Enumerable.Range(0, cards.Length).Where(i => RatingStudy.InPool(cards[i], c)).ToArray();
            var rows = System.Text.Json.Nodes.JsonNode.Parse(text)!;
            Check((string)rows["class"]! == RatingFile.Classes[c] && rows["cards"]!.AsArray().Select(row => (string)row![0]!).SequenceEqual(pool.Select(i => cards[i].Id)),
                RatingFile.Classes[c] + ": the data file has other cards.");
            if (truth == null) continue;
            var order = pool.OrderByDescending(i => truth.Value[i]).Select(i => cards[i].Id).ToArray();
            var value = rows["cards"]!.AsArray().ToDictionary(row => (string)row![0]!, row => (int)row![1]!);
            Check(order.Take(5).Average(id => value[id]) > order.TakeLast(5).Average(id => value[id]), RatingFile.Classes[c] + ": the best cards are not rated above the worst.");
#if DRAFT_RATINGS
            var file = DraftValues.Read(EmbeddedJson.Parse(text));
            // Against the average drafted deck, which already holds more of the good cards.
            double Rating(IEnumerable<string> few) => file.Review(Enumerable.Repeat(few, 6).SelectMany(x => x).ToArray()).Strength;
            double good = Rating(order.Take(5)), bad = Rating(order.TakeLast(5));
            Check(good > 0 && bad < 0, $"{file.Class}: a deck of the best cards rates {good:0.0} and one of the worst {bad:0.0}.");
#endif
        }
        Check(Directory.GetFiles(output, "*.json").Length == 9 && File.ReadAllLines(Path.Combine(output, "values.tsv")).Length > cards.Length,
            "The model should write nine data files and the list of values.");
    }

    private static void Chance(string folder, CardText[] cards)
    {
        var said = new List<string>();
        try { new RatingStudy(MadeUp(folder, cards, _ => 0), cards, RatingFile.Classes.Length, Threads, said.Add).Run(); }
        catch (InvalidOperationException e) when (e.Message.Contains("too few games")) { Console.WriteLine("PASS no ratings from games that chance decides"); return; }
        throw new Exception("Ratings were made from games that chance decided:\n" + string.Join("\n", said));
    }

    private static double Normal(Random random) => Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
    private static double Correlation(double[] a, double[] b)
    {
        double x = a.Average(), y = b.Average();
        return a.Zip(b, (p, q) => (p - x) * (q - y)).Sum() / Math.Sqrt(a.Sum(p => (p - x) * (p - x)) * b.Sum(q => (q - y) * (q - y)));
    }
}
