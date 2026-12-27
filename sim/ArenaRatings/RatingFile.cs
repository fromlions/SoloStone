using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using MiniJSON;

// Writes what plugin/arena/DraftValues.cs reads: one file per class. The comment at its Read method explains every field.
internal sealed class RatingFile
{
    internal static readonly string[] Classes = RatingPool.Classes.Select(c => c.ToString()).ToArray();
    private const int DeckSize = GameLog.DeckSize, Seen = GameLog.Seen;
    // One given other card is among the first cards too in this share of the games.
    private const double Beside = (Seen - 1) / (double)(DeckSize - 1);
    private const int Drafts = 10000;

    private readonly RatingStudy study;
    private readonly RatingFit fit;
    private readonly CardText[] cards;
    private readonly int[] classWins;
    private readonly DraftOdds odds;

    internal RatingFile(RatingStudy study, CardText[] cards, string arenaRules)
    {
        this.study = study; fit = study.Fit; this.cards = cards;
        classWins = study.Log.ClassWins(Classes.Length);
        odds = new DraftOdds(arenaRules);
    }

    // Also writes values.tsv: per class and card the value and its error, in points of win rate against the mean of the pool, beside the average
    // partners in the games.
    internal void Write(string folder, int threads)
    {
        Directory.CreateDirectory(folder);
        var rows = new string[Classes.Length][];
        Parallel.For(0, Classes.Length, new ParallelOptions { MaxDegreeOfParallelism = threads }, c => {
            var pool = Enumerable.Range(0, cards.Length).Where(card => RatingStudy.InPool(cards[card], c)).ToArray();
            rows[c] = Values(c, pool);
            File.WriteAllText(Path.Combine(folder, RatingPool.Mode + "-" + Classes[c] + ".json"), Json(c, pool));
        });
        File.WriteAllLines(Path.Combine(folder, "values.tsv"), rows.SelectMany(x => x));
    }

    private static int Mil(double share) => (int)Math.Round(100000 * share);
    private static string Text(FormattableString text) => FormattableString.Invariant(text);
    private static string List(IEnumerable<int> numbers) => "[" + string.Join(",", numbers) + "]";
    private static string Pairs(IEnumerable<(double Mean, double Spread)> rows) =>
        "[" + string.Join(",", rows.Select(x => List(new[] { Mil(x.Mean), Mil(x.Spread) }))) + "]";

    private double CardValue(int c, int card) => fit.Effect[fit.Columns.Card(card)] + (fit.Columns.CardByClass(c, card) is int own && own >= 0 ? fit.Effect[own] : 0);

    // What two cards of the pool do for each other, in shares of a game.
    private double[,] Together(int c, int[] pool, out double[] repeat, out List<(int A, int B, double Value, double Error)> links)
    {
        var together = new double[pool.Length, pool.Length];
        repeat = pool.Select(card => fit.Effect[fit.Columns.SecondCopy(card)] + fit.Effect[fit.Columns.OwnCopy(card)]).ToArray();
        for (int a = 0; a < pool.Length; a++) for (int b = 0; b < pool.Length; b++) together[a, b] = fit.Columns.Pair(c, pool[a], pool[b]).Sum(column => fit.Effect[column]);
        links = new List<(int, int, double, double)>();
        foreach (var pair in study.Pairs?.Kept ?? Enumerable.Empty<SinglePairs.Effect>())
        {
            int a = Array.IndexOf(pool, pair.A), b = Array.IndexOf(pool, pair.B);
            if (a < 0 || b < 0) continue;
            links.Add((a, b, pair.Value, pair.Error));
            together[a, b] += pair.Value; together[b, a] += pair.Value;
        }
        return together;
    }

    private string Json(int c, int[] pool)
    {
        var together = Together(c, pool, out var repeat, out var links);
        var draft = new DraftModel(pool.Select(card => cards[card]).ToArray(), odds, pool.Select(card => CardValue(c, card)).ToArray(), together, Beside);
        var costs = new double[8];
        for (int i = 0; i < pool.Length; i++) costs[Math.Min(7, cards[pool[i]].Cost)] += DeckSize * draft.Share[i];
        var text = new StringBuilder();
        text.Append(Text($"{{\"_doc\":\"Ratings for a Classic Arena draft, measured with the engine in this repository by sim/ArenaRatings: {study.Log.Count} complete games "))
            .Append("between bots with drafted decks. ")
            .Append("Every part was kept only because it also held on games it was not measured on. No card value was typed in by hand and nothing comes from a Hearthstone client. ")
            .Append("Numbers are thousandths of a percentage point of win rate per copy unless DraftValues.cs says otherwise.\",");
        text.Append(Text($"\"schema\":1,\"mode\":\"{RatingPool.Mode}\",\"deck\":{DeckSize},\"seen\":{Seen},"));
        text.Append("\"deckSpread\":").Append(Pairs(draft.DeckSpread(Drafts / 4, Seen / (double)DeckSize)));
        text.Append(",\"curveSpread\":").Append(Pairs(CurveSpread(c, pool, draft.Share)));
        if (classWins[c] > 0) text.Append(Text($",\"classWins\":{classWins[c]}"));
        text.Append(Text($",\"class\":\"{Classes[c]}\",\"usualCosts\":")).Append(List(WholeCards(costs)));
        text.Append(",\n\"cards\":[").Append(string.Join(",\n", pool.Select((card, i) =>
            Text($"[\"{cards[card].Id}\",{Mil(draft.Strength[i])},{Math.Round(1e6 * draft.Share[i])},{Math.Round(1e6 * draft.Offered[i])},{Mil(repeat[i])}]"))));
        text.Append("],\n\"tables\":[").Append(string.Join(",\n", Tables(c, pool)));
        text.Append("],\n\"links\":[").Append(string.Join(",\n", links.OrderBy(link => link.A).ThenBy(link => link.B)
            .Select(link => List(new[] { link.A, link.B, Mil(link.Value), Mil(link.Error) }))));
        text.Append("]}\n");
        Check(text.ToString(), draft);
        return text.ToString();
    }

    private IEnumerable<string> Tables(int c, int[] pool)
    {
        var columns = fit.Columns;
        string Table(string code, int groups, IEnumerable<int> group, Func<int, int[]> cell)
        {
            var cells = Enumerable.Range(0, RatingColumns.Pairs(groups)).Select(cell).ToArray();
            return Text($"{{\"code\":\"{code}\",\"groups\":{groups},\"group\":{List(group)},\"value\":{List(cells.Select(x => Mil(x.Sum(i => fit.Effect[i]))))},")
                + Text($"\"error\":{List(cells.Select(x => Mil(fit.Error(x.Select(i => (i, 1.0))))))}}}");
        }
        yield return Table("curve", CardText.CostGroups, pool.Select(card => cards[card].CostGroup), cell => new[] { columns.Curve(cell), columns.CurveByClass(c, cell) });
        yield return Table("kind", CardText.KindGroups, pool.Select(card => cards[card].Kind), cell => new[] { columns.Kind(cell) });
        for (int k = 0; k < columns.Links.Length; k++)
        {
            var link = columns.Links[k];
            int table = k;
            // Nothing to say in a class that has only one side of it.
            if (fit.Effect[columns.Link(k)] == 0 || !pool.Any(card => (link.Group[card] & 1) != 0) || !pool.Any(card => (link.Group[card] & 2) != 0)) continue;
            var effect = link.Reward ? new[] { columns.LinkMean, columns.Link(table) } : new[] { columns.Link(table) };
            var joined = new HashSet<int>();
            for (int a = 0; a < 4; a++) for (int b = 0; b <= a; b++) if (CardText.Link.Joined(a, b)) joined.Add(RatingColumns.Cell(a, b));
            yield return Table(link.Name, 4, pool.Select(card => link.Group[card]), cell => joined.Contains(cell) ? effect : Array.Empty<int>());
        }
    }

    // How the points of the mana curve differ between decks of n average picks. The points are half the sum of h(x, y) over all pairs of picks, itself included, where h is the
    // effect of two costs against that of an average pick. Seen from one pick another one is worth 0 on average, which leaves only two terms in the variance.
    private IEnumerable<(double, double)> CurveSpread(int c, int[] pool, double[] share)
    {
        const int Groups = CardText.CostGroups;
        var part = new double[Groups];
        for (int i = 0; i < pool.Length; i++) part[cards[pool[i]].CostGroup] += share[i];
        double Cell(int a, int b) { int cell = RatingColumns.Cell(a, b); return fit.Effect[fit.Columns.Curve(cell)] + fit.Effect[fit.Columns.CurveByClass(c, cell)]; }
        var all = Enumerable.Range(0, Groups);
        var beside = all.Select(a => all.Sum(b => part[b] * Cell(a, b))).ToArray();
        double mean = all.Sum(a => part[a] * beside[a]);
        double H(int a, int b) => Cell(a, b) - beside[a] - beside[b] + mean;
        double self = all.Sum(a => part[a] * H(a, a)), selfSquare = all.Sum(a => part[a] * H(a, a) * H(a, a)) - self * self;
        double pairSquare = all.Sum(a => all.Sum(b => part[a] * part[b] * H(a, b) * H(a, b)));
        double points = Beside * Seen / DeckSize / 2;
        return Enumerable.Range(1, DeckSize).Select(n => (points * n * self, points * Math.Sqrt(n * selfSquare + 2.0 * n * (n - 1) * pairSquare)));
    }

    // Rounds to whole cards that still add up to a deck.
    private static int[] WholeCards(double[] usual)
    {
        var whole = usual.Select(x => (int)x).ToArray();
        foreach (int i in Enumerable.Range(0, usual.Length).OrderBy(i => whole[i] - usual[i]).Take(DeckSize - whole.Sum()).ToArray()) whole[i]++;
        return whole;
    }

    // The reader of the plugin must accept the file and rate whole decks as they were rated here.
    [System.Diagnostics.Conditional("DRAFT_RATINGS")]
    private static void Check(string text, DraftModel draft)
    {
#if DRAFT_RATINGS
        var reader = DraftValues.Read(EmbeddedJson.Parse(text));
        foreach (var (deck, rating) in draft.Samples)
        {
            var review = reader.Review(deck);
            if (Math.Abs(review.Strength + review.Together - 100 * rating) > .05)
                throw new InvalidOperationException(Text($"{reader.Class}: the reader rates a deck {review.Strength + review.Together:0.000} and the model {100 * rating:0.000}."));
        }
#endif
    }

    private string[] Values(int c, int[] pool)
    {
        var mix = study.Mix(c);
        var sums = pool.Select(card => RatingStudy.CardValue(fit.Columns, c, card, mix)).ToArray();
        var partners = new double[cards.Length];
        foreach (var pair in study.Pairs?.Kept ?? Enumerable.Empty<SinglePairs.Effect>())
        {
            partners[pair.A] += (Seen - 1) * mix[pair.B] * pair.Value;
            partners[pair.B] += (Seen - 1) * mix[pair.A] * pair.Value;
        }
        var value = pool.Select((card, i) => sums[i].Sum(x => x.Times * fit.Effect[x.Column]) + partners[card]).ToArray();
        var root = sums.Select(sum => fit.Root(sum)).ToArray();
        var middle = Enumerable.Range(0, root[0].Length).Select(k => root.Average(x => x[k])).ToArray();
        double mean = value.Average();
        return pool.Select((card, i) => (Value: value[i] - mean, Row: i, Card: card)).OrderByDescending(x => x.Value).Select(x =>
            Text($"{Classes[c]}\t{cards[x.Card].Id}\t{100 * x.Value:0.000}\t{100 * Math.Sqrt(fit.Noise * root[x.Row].Select((y, k) => (y - middle[k]) * (y - middle[k])).Sum()):0.000}")).ToArray();
    }
}
