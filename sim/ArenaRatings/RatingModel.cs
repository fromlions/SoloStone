using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

// The sums of products of all columns over a set of games: all that a fit needs to know about them.
internal sealed class RatingSums
{
    private readonly double[] cells;
    private readonly int size;
    internal int Games { get; private set; }

    private RatingSums(int size) { this.size = size; cells = new double[checked(size * size)]; }

    // Row by row up to the diagonal; the last row belongs to the result.
    internal ReadOnlySpan<double> Row(int row) => cells.AsSpan(row * size, row + 1);
    internal double this[int a, int b] => a >= b ? cells[a * size + b] : cells[b * size + a];

    // Reads every game once and adds it to the sums its number points at (-1: none). Threads share the rows of the sums and not the games: that needs no copies of the sums.
    internal static RatingSums[] Of(GameLog log, RatingColumns columns, int sets, Func<GameLog.Game, int> setOf, int threads)
    {
        var sums = Enumerable.Range(0, sets).Select(_ => new RatingSums(columns.Count + 1)).ToArray();
        for (int i = 0; i < log.Count; i++) if (setOf(log[i]) is int set && set >= 0) sums[set].Games++;
        Parallel.For(0, threads, new ParallelOptions { MaxDegreeOfParallelism = threads }, part => {
            var row = columns.NewRow();
            for (int i = 0; i < log.Count; i++)
            {
                int set = setOf(log[i]);
                if (set < 0) continue;
                columns.Fill(log, i, row);
                sums[set].Add(row, part, threads);
            }
        });
        return sums;
    }

    private void Add(RatingColumns.Row row, int part, int parts)
    {
        for (int i = 0; i < row.Length; i++)
        {
            if (row.Column[i] % parts != part) continue;
            double value = row.Value[i];
            var to = cells.AsSpan(row.Column[i] * size, row.Column[i] + 1);
            for (int j = 0; j <= i; j++) to[row.Column[j]] += value * row.Value[j];
        }
    }

    // All sums times a list of effects per column.
    internal double[] Times(double[] effect)
    {
        var product = new double[size];
        for (int row = 0; row < size; row++)
        {
            var own = Row(row);
            double x = row < effect.Length ? effect[row] : 0, sum = own[row] * x;
            for (int column = 0; column < row; column++) { sum += own[column] * effect[column]; if (x != 0) product[column] += own[column] * x; }
            product[row] += sum;
        }
        return product;
    }
}

// The fitted model: what each column adds to the chance to win, and how sure that is.
internal sealed class RatingFit
{
    // Nothing: a spread of 0.02 points of win rate, which no list can show.
    private const double SmallPenalty = 1e-3, Nothing = 4e-8;
    internal readonly RatingColumns Columns;
    // Per column, as a share of a game; 0 for a column that is left out.
    internal readonly double[] Effect;
    // Per group of Columns.Groups: the variance of the true sizes.
    internal readonly double[] Spread;
    // The part of a result that chance decides.
    internal double Noise { get; private set; } = .24;
    internal int Rounds { get; private set; }
    private readonly Workshop shop;
    private int[] active, place;
    private SymmetricSolver solver;

    // The large working square is shared by all fits: a new fit takes it over, and only the last one can still answer questions about errors.
    internal sealed class Workshop
    {
        private double[] room;
        private readonly int threads;
        internal Workshop(int threads) => this.threads = threads;
        internal SymmetricSolver Solver(int size) { var solver = new SymmetricSolver(size, threads, room); room = solver.Room; return solver; }
    }

    // sums: one or more sets of games, taken together. start: a fit whose spreads are close, which saves rounds and does not change the outcome.
    // Card values are free. Every other effect is pulled towards zero as far as the measured spread of its group asks for: the spreads that make the results most likely are found step by step
    // (restricted likelihood).
    internal RatingFit(RatingColumns columns, RatingSums[] sums, IReadOnlySet<Part> parts, RatingFit start, Workshop shop)
    {
        Columns = columns; this.shop = shop;
        Effect = new double[columns.Count];
        Spread = start?.Spread.ToArray() ?? columns.Groups.Select(group => group.Start).ToArray();
        if (start != null) Noise = start.Noise;
        active = Enumerable.Range(0, columns.Count).Where(i => parts.Contains(columns.PartOf[i]) && sums.Sum(set => set[i, i]) > 0).ToArray();
        place = Places(active);
        double total = sums.Sum(set => set[columns.Result, columns.Result]);
        int games = sums.Sum(set => set.Games);
        for (bool settled = false; !settled && Rounds < 40; Rounds++)
        {
            var penalty = Penalty();
            Load(sums, penalty);
            var right = active.Select(i => sums.Sum(set => set[columns.Result, i])).ToArray();
            solver.Factor();
            var effect = solver.Backward(solver.Forward(right.ToArray()));
            for (int i = 0; i < active.Length; i++) Effect[active[i]] = effect[i];
            var information = Information(sums);
            solver.Invert();
            Noise = (total - SymmetricSolver.Dot(effect, right)) / (games - active.Count(i => penalty[i] == SmallPenalty));
            settled = MoveSpreads(penalty, information);
        }
    }

    // How strongly the results speak about each spread, and about two spreads at once: the average information matrix of restricted likelihood. Between Factor and Invert.
    private double[,] Information(RatingSums[] sums)
    {
        int count = Spread.Length;
        var part = Columns.Groups.Select((group, g) => Effect.Select((x, i) => i >= group.From && i < group.From + group.Count ? x / Spread[g] : 0).ToArray()).ToArray();
        var product = part.Select(x => sums.Select(set => set.Times(x)).Aggregate((a, b) => a.Zip(b, (p, q) => p + q).ToArray())).ToArray();
        var left = product.Select(x => solver.Forward(active.Select(i => x[i]).ToArray())).ToArray();
        var information = new double[count, count];
        for (int g = 0; g < count; g++)
            for (int h = 0; h <= g; h++) information[g, h] = (SymmetricSolver.Dot(product[g].AsSpan(0, Columns.Count), part[h]) - SymmetricSolver.Dot(left[g], left[h])) / Noise / 2;
        return information;
    }

    // One Newton step of all spreads together towards the most likely ones. Returns whether they were there already.
    private bool MoveSpreads(double[] penalty, double[,] information)
    {
        var slope = new double[Spread.Length];
        for (int g = 0; g < Spread.Length; g++)
        {
            double squares = 0, learned = 0;
            for (int i = Columns.Groups[g].From; i < Columns.Groups[g].From + Columns.Groups[g].Count; i++)
                // A column has learned a share of its own size from the games; the rest is the pull towards zero.
                if (place[i] >= 0) { squares += Effect[i] * Effect[i]; learned += 1 - penalty[i] * solver.Inverse(place[i], place[i]); }
            slope[g] = (squares / Spread[g] - learned) / Spread[g] / 2;
        }
        // A spread at the bottom that wants to go lower stays there and must not steer the others.
        var free = Enumerable.Range(0, Spread.Length).Where(g => Spread[g] > Nothing || slope[g] > 0).ToArray();
        var small = new SymmetricSolver(free.Length, 1);
        for (int a = 0; a < free.Length; a++)
        {
            // Steps are measured in the size of the spread itself.
            for (int b = 0; b <= a; b++) small.Row(a)[b] = information[free[a], free[b]] * Spread[free[a]] * Spread[free[b]];
            small.Row(a)[a] += 1e-6;
        }
        small.Factor();
        var step = small.Backward(small.Forward(free.Select(g => slope[g] * Spread[g]).ToArray()));
        bool settled = true;
        for (int a = 0; a < free.Length; a++)
        {
            double next = Math.Max(Nothing, Spread[free[a]] * Math.Clamp(1 + step[a], .1, 10));
            settled &= Math.Abs(next - Spread[free[a]]) <= .02 * Spread[free[a]] || Math.Max(next, Spread[free[a]]) < 4 * Nothing;
            Spread[free[a]] = next;
        }
        return settled;
    }

    private int[] Places(int[] chosen)
    {
        var places = Enumerable.Repeat(-1, Columns.Count).ToArray();
        for (int i = 0; i < chosen.Length; i++) places[chosen[i]] = i;
        return places;
    }

    private double[] Penalty()
    {
        var penalty = Enumerable.Repeat(SmallPenalty, Columns.Count).ToArray();
        for (int g = 0; g < Spread.Length; g++) Array.Fill(penalty, Noise / Spread[g], Columns.Groups[g].From, Columns.Groups[g].Count);
        return penalty;
    }

    private void Load(RatingSums[] sums, double[] penalty)
    {
        solver = shop.Solver(active.Length);
        for (int i = 0; i < active.Length; i++)
        {
            var row = solver.Row(i);
            for (int j = 0; j <= i; j++) row[j] = 0;
            foreach (var set in sums) { var from = set.Row(active[i]); for (int j = 0; j <= i; j++) row[j] += from[active[j]]; }
            row[i] += penalty[active[i]];
        }
    }

    // The error of a sum of effects, given as column and factor. Only for the last fit made.
    internal double Error(IEnumerable<(int Column, double Times)> sum) => Math.Sqrt(Noise * Root(sum).Sum(x => x * x));

    // A list of numbers whose sum of squares, times Noise, is the variance of the sum; lists of two sums can be subtracted.
    internal double[] Root(IEnumerable<(int Column, double Times)> sum)
    {
        var root = new double[active.Length];
        foreach (var (column, times) in sum) if (place[column] >= 0) solver.AddRoot(root, place[column], times);
        return root;
    }

    // Games this fit has not seen. The free parts are fitted to them again, with the spreads found here; each prediction then gets one factor, its slope.
    // Slope 1: the effects are exactly the right size there; 0: they were chance. All predictions are tested together, so none can borrow from another.
    // predictions: per prediction the effect per column; extra: one more that is not made of columns.
    internal (double Slope, double Error)[] Test(RatingSums games, IReadOnlySet<Part> free, IReadOnlyList<double[]> predictions, Extra extra = null)
    {
        var kept = (active, place, solver);
        active = active.Where(i => free.Contains(Columns.PartOf[i]) && games[i, i] > 0).ToArray(); place = Places(active);
        Load(new[] { games }, Penalty());
        solver.Factor();
        double[] Left(double[] products) => solver.Forward(active.Select(i => products[i]).ToArray());
        var product = predictions.Select(games.Times).Concat(extra == null ? Array.Empty<double[]>() : new[] { extra.Products }).ToArray();
        int count = product.Length;
        var left = product.Select(Left).ToArray();
        var result = Left(Enumerable.Range(0, Columns.Count).Select(i => games[Columns.Result, i]).ToArray());
        (active, place, solver) = (kept.active, kept.place, null);
        // b is never after a, so only a pair of two extras has no list of effects to use.
        double Together(int a, int b) => (b < predictions.Count ? SymmetricSolver.Dot(product[a].AsSpan(0, Columns.Count), predictions[b]) : extra.Square) - SymmetricSolver.Dot(left[a], left[b]);
        var used = Enumerable.Range(0, count).Where(a => Together(a, a) > 1e-9 * games.Games).ToArray();
        var small = new SymmetricSolver(used.Length, 1);
        for (int a = 0; a < used.Length; a++) for (int b = 0; b <= a; b++) small.Row(a)[b] = Together(used[a], used[b]);
        small.Factor();
        var slope = small.Backward(small.Forward(used.Select(a => product[a][Columns.Result] - SymmetricSolver.Dot(left[a], result)).ToArray()));
        small.Invert();
        var answer = Enumerable.Repeat((0.0, 1.0), count).ToArray();
        for (int a = 0; a < used.Length; a++) answer[used[a]] = (slope[a], Math.Sqrt(Noise * small.Inverse(a, a)));
        return answer;
    }

    // A prediction per game that is not made of columns: its products with every column and the result, and its own square, summed over the games.
    internal sealed class Extra { internal double[] Products; internal double Square; }

    // The effects of some parts only.
    internal double[] Only(params Part[] parts) => Effect.Select((x, i) => parts.Contains(Columns.PartOf[i]) ? x : 0).ToArray();

    // The share of the results of other games that this fit predicts.
    internal double Explained(RatingSums games)
    {
        var product = games.Times(Effect);
        double total = games[Columns.Result, Columns.Result];
        return (2 * product[Columns.Result] - SymmetricSolver.Dot(product.AsSpan(0, Columns.Count), Effect)) / total;
    }
}
