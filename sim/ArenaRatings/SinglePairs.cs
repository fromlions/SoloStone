using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

// What two particular cards do for each other on top of the tables. Only pairs that a card text links are looked at: over all pairs chance would win.
// A pair is measured on what the model leaves unexplained in the decks that hold both cards, and pulled towards zero by how much such pairs of one table really differ.
internal sealed class SinglePairs
{
    // Below this many decks nothing is said about a pair; below this many pairs nothing about how much they differ; smaller effects, in points of win rate, are not worth a line.
    private const int FewestDecks = 30, FewestPairs = 8;
    private const double SmallestPoints = .3;
    // Sums of broken numbers depend on the order of adding, so the games are always cut into the same parts, whatever the number of threads.
    private const int Slices = 32;

    internal struct Effect { internal int A, B; internal double Value, Error; }

    private readonly RatingColumns columns;
    // Per pair of cards: its place in value and error, or -1. A pair that several tables link belongs to the first.
    private readonly int[] place;
    private readonly List<(int A, int B, int Table)> pairs = new List<(int, int, int)>();
    private double[] value, error;

    private SinglePairs(RatingColumns columns)
    {
        this.columns = columns;
        int n = columns.Cards.Length;
        place = Enumerable.Repeat(-1, n * n).ToArray();
        for (int table = 0; table < columns.Links.Length; table++)
            for (int a = 0; a < n; a++)
                for (int b = a + 1; b < n; b++)
                    if (place[a * n + b] < 0 && CardText.Link.Joined(columns.Links[table].Group[a], columns.Links[table].Group[b]))
                    {
                        place[a * n + b] = place[b * n + a] = pairs.Count;
                        pairs.Add((a, b, table));
                    }
    }

    internal IEnumerable<Effect> Kept => pairs.Select((pair, i) => new Effect { A = pair.A, B = pair.B, Value = value[i], Error = error[i] }).Where(pair => pair.Value != 0);

    internal static SinglePairs Measure(GameLog log, RatingFit fit, Func<GameLog.Game, bool> use, int threads)
    {
        var found = new SinglePairs(fit.Columns);
        int count = found.pairs.Count;
        var sums = found.Slice(log, use, threads, 2 * count, (row, game, sum) => {
            double rest = row.Result - row.Times(fit.Effect);
            found.Visit(log, game, (pair, sign) => { sum[pair] += sign * rest; sum[count + pair]++; });
        });
        found.value = new double[count]; found.error = new double[count];
        foreach (var table in Enumerable.Range(0, count).Where(i => sums[count + i] >= FewestDecks).GroupBy(i => found.pairs[i].Table).Where(table => table.Count() >= FewestPairs))
        {
            double Weight(int i) => sums[count + i] / fit.Noise;
            double Raw(int i) => sums[i] / sums[count + i];
            double all = table.Sum(Weight), mean = table.Sum(i => Weight(i) * Raw(i)) / all;
            double beyondChance = table.Sum(i => Weight(i) * (Raw(i) - mean) * (Raw(i) - mean)) - (table.Count() - 1);
            double spread = Math.Max(0, beyondChance / (all - table.Sum(i => Weight(i) * Weight(i)) / all));
            foreach (int i in table)
            {
                double kept = Raw(i) * spread / (spread + 1 / Weight(i));
                if (Math.Abs(kept) * 100 < SmallestPoints) continue;
                found.value[i] = kept; found.error[i] = Math.Sqrt(spread / (spread * Weight(i) + 1));
            }
        }
        return found;
    }

    // What these pairs predict for a set of games, ready for RatingFit.Test.
    internal RatingFit.Extra Predict(GameLog log, Func<GameLog.Game, bool> use, int threads)
    {
        int square = columns.Count + 1;
        var sums = Slice(log, use, threads, columns.Count + 2, (row, game, sum) => {
            double points = 0;
            Visit(log, game, (pair, sign) => points += sign * value[pair]);
            if (points == 0) return;
            for (int i = 0; i < row.Length; i++) sum[row.Column[i]] += points * row.Value[i];
            sum[square] += points * points;
        });
        return new RatingFit.Extra { Products = sums.Take(square).ToArray(), Square = sums[square] };
    }

    private void Visit(GameLog log, int game, Action<int, int> found)
    {
        int n = columns.Cards.Length;
        for (int seat = 0; seat < 2; seat++)
        {
            var deck = log.Deck(game, seat);
            for (int i = 1; i < GameLog.Seen; i++)
                for (int j = 0; j < i; j++)
                    if (place[deck[i] * n + deck[j]] is int pair && pair >= 0)
                        found(pair, seat == 0 ? 1 : -1);
        }
    }

    private double[] Slice(GameLog log, Func<GameLog.Game, bool> use, int threads, int count, Action<RatingColumns.Row, int, double[]> add)
    {
        var parts = new double[Slices][];
        Parallel.For(0, Slices, new ParallelOptions { MaxDegreeOfParallelism = threads }, slice => {
            var row = columns.NewRow();
            var sum = parts[slice] = new double[count];
            for (int game = (int)((long)log.Count * slice / Slices); game < (long)log.Count * (slice + 1) / Slices; game++)
            {
                if (!use(log[game])) continue;
                columns.Fill(log, game, row);
                add(row, game, sum);
            }
        });
        var total = new double[count];
        foreach (var part in parts) for (int i = 0; i < count; i++) total[i] += part[i];
        return total;
    }
}
