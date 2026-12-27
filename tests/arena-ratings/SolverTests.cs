using static RatingTests;

internal static class SolverTests
{
    internal static void Run()
    {
        // By hand: [[4, 2], [2, 3]] x = [10, 9] gives [1.5, 2], and the inverse is [[3, -2], [-2, 4]] / 8.
        var small = Filled(2, 1, (row, column) => row == 0 ? 4 : column == 0 ? 2 : 3);
        small.Factor();
        var x = small.Backward(small.Forward(new double[] { 10, 9 }));
        small.Invert();
        Check(Near(x[0], 1.5) && Near(x[1], 2), "The solver misses the answer of two equations.");
        Check(Near(small.Inverse(0, 0), .375) && Near(small.Inverse(1, 0), -.25) && Near(small.Inverse(1, 1), .5), "The solver has a wrong inverse of two equations.");

        // Around the size of a tile, and more than one.
        foreach (int size in new[] { 1, 95, 96, 97, 260 }) Large(size);

        try { Filled(2, 1, (row, column) => 1).Factor(); throw new Exception("The solver accepted equations without a single solution."); }
        catch (InvalidOperationException) { }
        Console.WriteLine("PASS solver: known answers, inverse, threads");
    }

    private static void Large(int size)
    {
        var random = new Random(size);
        var root = Enumerable.Range(0, size).Select(_ => Enumerable.Range(0, size).Select(_ => random.NextDouble() - .5).ToArray()).ToArray();
        double A(int a, int b) => root[a].Zip(root[b], (p, q) => p * q).Sum() + (a == b ? 1 : 0);
        var truth = Enumerable.Range(0, size).Select(_ => random.NextDouble() * 10 - 5).ToArray();
        var right = Enumerable.Range(0, size).Select(a => Enumerable.Range(0, size).Sum(b => A(a, b) * truth[b])).ToArray();
        var answers = new[] { 1, 4 }.Select(threads => {
            var solver = Filled(size, threads, A);
            solver.Factor();
            var x = solver.Backward(solver.Forward(right.ToArray()));
            solver.Invert();
            return (X: x, Solver: solver);
        }).ToArray();
        Check(answers[0].X.Zip(truth, (a, b) => Math.Abs(a - b)).Max() < 1e-8, $"The solver misses the known answer of {size} equations.");
        Check(answers[0].X.SequenceEqual(answers[1].X), $"The answer of {size} equations depends on the number of threads.");
        int column = size / 2;
        for (int row = 0; row < size; row++)
        {
            double one = Enumerable.Range(0, size).Sum(k => A(row, k) * answers[0].Solver.Inverse(k, column));
            Check(Math.Abs(one - (row == column ? 1 : 0)) < 1e-8, $"The inverse of {size} equations is wrong.");
        }
    }

    private static SymmetricSolver Filled(int size, int threads, Func<int, int, double> cell)
    {
        var solver = new SymmetricSolver(size, threads);
        for (int row = 0; row < size; row++) for (int column = 0; column <= row; column++) solver.Row(row)[column] = cell(row, column);
        return solver;
    }
    private static bool Near(double a, double b) => Math.Abs(a - b) < 1e-12;
}
