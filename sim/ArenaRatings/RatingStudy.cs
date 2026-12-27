using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

// From games to ratings: measure every part on one half of the games, test it on the other half, both ways round; then measure the parts that passed on all games.
internal sealed class RatingStudy
{
    // A part must be at least half its size on games it was not measured on, and that must not be chance: more than three errors above zero.
    private const double SmallestSlope = .5, SmallestErrors = 3;
    private static readonly HashSet<Part> Cards = new HashSet<Part> { Part.Seat, Part.Class, Part.Player, Part.Card, Part.CardByClass, Part.CardByPlayer };
    private static readonly HashSet<Part> Sides = new HashSet<Part> { Part.Seat, Part.Class, Part.Player };
    private static readonly Part[] CardParts = { Part.Card, Part.CardByClass, Part.CardByPlayer };
    private static readonly Part[] PairParts = { Part.Curve, Part.CurveByClass, Part.Kind, Part.SecondCopy, Part.OwnCopy, Part.Link };

    internal readonly GameLog Log;
    internal RatingFit Fit { get; private set; }
    internal SinglePairs Pairs { get; private set; }
    private readonly CardText[] cards;
    private readonly int classes, threads;
    private readonly double[][] mixes;
    private readonly RatingFit.Workshop shop;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly Action<string> say;

    // One direction of the test.
    private sealed class Direction { internal RatingFit Fit; internal SinglePairs Pairs; internal int Half; }

    internal RatingStudy(GameLog log, CardText[] cards, int classes, int threads, Action<string> say)
    {
        Log = log; this.cards = cards; this.classes = classes; this.threads = threads; this.say = say;
        mixes = new double[classes][];
        shop = new RatingFit.Workshop(threads);
    }

    internal void Run()
    {
        var all = Enum.GetValues<Part>().ToHashSet();
        var ways = new Direction[2];
        var columns = new RatingColumns(cards, classes, Log);
        var halves = Sums(columns);
        say($"{Time} sums made: {columns.Count} columns");
        for (int half = 0; half < 2; half++)
        {
            var way = ways[half] = new Direction { Half = half };
            way.Fit = new RatingFit(columns, new[] { halves[half] }, all, half == 0 ? null : ways[0].Fit, shop);
            say($"{Time} half {half + 1} fitted in {way.Fit.Rounds} rounds; it explains {100 * way.Fit.Explained(halves[1 - half]):0.000}% of the results of the other half");
            Test(way, halves[1 - half]);
        }
        CompareHalves(ways[0].Fit, ways[1].Fit);
        var parts = all.Where(part => !failed.Contains(part)).ToHashSet();
        bool single = TestPairs(ways, halves);
        Fit = new RatingFit(columns, halves, parts, ways[0].Fit, shop);
        if (single) Pairs = SinglePairs.Measure(Log, Fit, _ => true, threads);
        say($"{Time} all {Log.Count} games fitted in {Fit.Rounds} rounds; chance decides {Fit.Noise:0.0000} per game" + (single ? $"; {Pairs.Kept.Count()} single pairs" : ""));
        for (int g = 0; g < Fit.Spread.Length; g++) say($"  spread of {Fit.Columns.Groups[g].Name}: {100 * Math.Sqrt(Fit.Spread[g]):0.00} points");
    }

    private string Time => $"[{clock.Elapsed.TotalSeconds:0} s]";
    private RatingSums[] Sums(RatingColumns columns)
    {
        // Two squares of 160 MB: what the last ones used must be free before the next.
        GC.Collect();
        return RatingSums.Of(Log, columns, 2, game => game.Half, threads);
    }

    private readonly List<(string Name, Part? Part, double Slope, double Error)> tests = new List<(string, Part?, double, double)>();
    private readonly HashSet<Part> failed = new HashSet<Part>();

    private void Test(Direction way, RatingSums other)
    {
        var fit = way.Fit;
        // The values of the cards themselves, beside everything else; then the parts for pairs of cards, with the card values fitted again.
        var values = fit.Test(other, Sides, CardParts.Select(part => fit.Only(part)).Append(fit.Only(PairParts)).ToArray());
        var pairs = fit.Test(other, Cards, PairParts.Select(part => fit.Only(part)).ToArray());
        for (int i = 0; i < CardParts.Length; i++) tests.Add((CardParts[i].ToString(), CardParts[i], values[i].Slope, values[i].Error));
        for (int i = 0; i < PairParts.Length; i++) tests.Add((PairParts[i].ToString(), PairParts[i], pairs[i].Slope, pairs[i].Error));
        if (way.Half == 0) return;
        foreach (var part in tests.GroupBy(test => test.Name).ToArray()) if (!Judge(part.Key)) failed.Add(part.First().Part.Value);
        if (failed.Contains(Part.Card)) throw new InvalidOperationException("The card values do not hold on other games: too few games.");
    }

    // The mean of both directions. Both rest on the same two halves, so they are one test and the error is not made smaller.
    private bool Judge(string name)
    {
        var both = tests.Where(test => test.Name == name).ToArray();
        double slope = both.Average(test => test.Slope), error = both.Average(test => test.Error);
        bool pass = slope >= SmallestSlope && slope > SmallestErrors * error;
        say($"  {name,-13} slope on the other half {slope:0.00} +- {error:0.00} ({string.Join(" and ", both.Select(test => test.Slope.ToString("0.00")))}): {(pass ? "passes" : "FAILS, left out")}");
        return pass;
    }

    // Two halves measure the same cards, so what differs is chance.
    private void CompareHalves(RatingFit first, RatingFit second)
    {
        double squares = 0, products = 0, a2 = 0, b2 = 0;
        int count = 0;
        for (int c = 0; c < classes; c++)
        {
            double[] a = CardValues(first, c), b = CardValues(second, c);
            for (int i = 0; i < cards.Length; i++)
            {
                if (double.IsNaN(a[i])) continue;
                squares += (a[i] - b[i]) * (a[i] - b[i]); products += a[i] * b[i]; a2 += a[i] * a[i]; b2 += b[i] * b[i]; count++;
            }
        }
        say($"  card values of the two halves: correlation {products / Math.Sqrt(a2 * b2):0.0000}, "
            + $"typical difference {100 * Math.Sqrt(squares / count):0.000} of a spread of {100 * Math.Sqrt(a2 / count):0.000} points");
    }

    // How often each card lies in the decks of one class, as shares.
    internal double[] Mix(int c)
    {
        var mix = new double[cards.Length];
        for (int game = 0; game < Log.Count; game++)
            for (int seat = 0; seat < 2; seat++)
                if (Log[game].Class(seat) == c) foreach (short card in Log.Deck(game, seat)) mix[card]++;
        double all = mix.Sum();
        return mix.Select(x => x / all).ToArray();
    }

    // The value of a card beside average partners, as a sum of columns. Its own column alone would not do: what cards do for each other and what they do alone share one zero point.
    internal static (int Column, double Times)[] CardValue(RatingColumns columns, int c, int card, double[] mix)
    {
        var sum = new Dictionary<int, double> { [columns.Card(card)] = 1 };
        if (columns.CardByClass(c, card) is int own && own >= 0) sum[own] = 1;
        for (int other = 0; other < mix.Length; other++)
            if (mix[other] > 0) foreach (int column in columns.Pair(c, card, other)) sum[column] = sum.GetValueOrDefault(column) + (GameLog.Seen - 1) * mix[other];
        return sum.Select(x => (x.Key, x.Value)).ToArray();
    }

    // Per card its value in decks of this class, in shares of a game, with the mean of the pool at 0; NaN for a card of another class.
    private double[] CardValues(RatingFit fit, int c)
    {
        var mix = mixes[c] ??= Mix(c);
        var value = cards.Select((card, i) => InPool(card, c) ? CardValue(fit.Columns, c, i, mix).Sum(x => x.Times * fit.Effect[x.Column]) : double.NaN).ToArray();
        double mean = value.Where(x => !double.IsNaN(x)).Average();
        return value.Select(x => x - mean).ToArray();
    }

    internal static bool InPool(CardText card, int c) => card.Class == SabberStoneCore.Enums.CardClass.NEUTRAL || card.Class.ToString() == RatingFile.Classes[c];

    private bool TestPairs(Direction[] ways, RatingSums[] halves)
    {
        foreach (var way in ways) way.Pairs = SinglePairs.Measure(Log, way.Fit, game => game.Half == way.Half, threads);
        foreach (var way in ways)
        {
            var extra = way.Pairs.Predict(Log, game => game.Half != way.Half, threads);
            var (slope, error) = way.Fit.Test(halves[1 - way.Half], Enum.GetValues<Part>().ToHashSet(), Array.Empty<double[]>(), extra)[0];
            tests.Add(("SinglePairs", null, slope, error));
        }
        return Judge("SinglePairs");
    }
}
