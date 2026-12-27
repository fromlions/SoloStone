using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

// Solves A x = b for a symmetric positive matrix A by Cholesky (A = L L') and gives any entry of the inverse. Works in place on one square of numbers.
// All heavy work is one operation, sums of products along two rows, done in tiles that fit the processor's cache. Each tile is computed the same way
// whatever the number of threads, so the result does not depend on it.
internal sealed class SymmetricSolver
{
    private const int Tile = 96, Depth = 256;
    private readonly ParallelOptions threads;
    private readonly double[] cells;
    private readonly int size, stride;

    // room: an array of an earlier solver to use again, or null.
    internal SymmetricSolver(int size, int threads, double[] room = null)
    {
        this.size = size;
        // An odd number of cache lines per row keeps rows from fighting for the same place in the cache.
        stride = ((size + 7) / 8 | 1) * 8;
        long need = (long)size * stride;
        cells = room != null && room.Length >= need ? room : GC.AllocateUninitializedArray<double>(checked((int)need));
        this.threads = new ParallelOptions { MaxDegreeOfParallelism = threads };
    }

    internal double[] Room => cells;

    // To be filled up to and including the diagonal, all of it, before Factor.
    internal Span<double> Row(int row) => cells.AsSpan(row * stride, size);

    internal void Factor()
    {
        for (int from = 0; from < size; from += Tile)
        {
            int start = from, end = Math.Min(size, from + Tile), tiles = (size - start + Tile - 1) / Tile;
            Parallel.For(0, tiles, threads, t => {
                int top = start + t * Tile;
                Subtract(top, Math.Min(size, top + Tile), start, end, 0, start, top, start);
            });
            for (int row = start; row < end; row++)
            {
                SolveRow(row, start, row);
                double left = cells[row * stride + row] - Dot(row, row, start, row);
                if (!(left > 0)) throw new InvalidOperationException("The equations have no single solution (column " + row + ").");
                cells[row * stride + row] = Math.Sqrt(left);
            }
            Parallel.For(1, Math.Max(1, tiles), threads, t => {
                for (int row = start + t * Tile; row < Math.Min(size, start + (t + 1) * Tile); row++) SolveRow(row, start, end);
            });
        }
    }

    // Row of L between two columns, once everything left of them has been taken off.
    private void SolveRow(int row, int from, int to)
    {
        for (int column = from; column < to; column++)
            cells[row * stride + column] = (cells[row * stride + column] - Dot(row, column, from, column)) / cells[column * stride + column];
    }

    // After Factor, before Invert: solves L z = b in place. The sum of squares of z is b' (inverse of A) b.
    internal double[] Forward(double[] b)
    {
        for (int row = 0; row < size; row++) b[row] = (b[row] - Dot(cells.AsSpan(row * stride, row), b.AsSpan(0, row))) / cells[row * stride + row];
        return b;
    }

    // Solves L' x = z in place.
    internal double[] Backward(double[] z)
    {
        for (int row = size - 1; row >= 0; row--)
        {
            double x = z[row] /= cells[row * stride + row];
            Add(z.AsSpan(0, row), cells.AsSpan(row * stride, row), -x);
        }
        return z;
    }

    // Replaces L by Y = the transposed inverse of L, on and above the diagonal: the inverse of A is Y Y'.
    internal void Invert()
    {
        var corner = new double[Tile, Tile];
        for (int from = 0; from < size; from += Tile)
        {
            int start = from, end = Math.Min(size, from + Tile), n = end - start;
            for (int c = 0; c < n; c++)
                for (int r = c; r < n; r++)
                {
                    double sum = r == c ? 1 : 0;
                    for (int k = c; k < r; k++) sum -= cells[(start + r) * stride + start + k] * corner[k, c];
                    corner[r, c] = sum / cells[(start + r) * stride + start + r];
                }
            Parallel.For(0, start / Tile, threads, t => {
                int top = t * Tile, bottom = top + Tile;
                for (int row = top; row < bottom; row++) cells.AsSpan(row * stride + start, n).Clear();
                Subtract(top, bottom, start, end, top, start, top, start);
                for (int row = top; row < bottom; row++)
                {
                    var part = cells.AsSpan(row * stride + start, n);
                    for (int c = n - 1; c >= 0; c--)
                    {
                        double sum = 0;
                        for (int k = 0; k <= c; k++) sum += part[k] * corner[c, k];
                        part[c] = sum;
                    }
                }
            });
            for (int r = 0; r < n; r++)
                for (int c = 0; c < n; c++) cells[(start + r) * stride + start + c] = c < r ? 0 : corner[c, r];
        }
    }

    // After Invert: one entry of the inverse of A.
    internal double Inverse(int row, int column) => Dot(row, column, Math.Max(row, column), size);

    // After Invert: adds times * (row of Y) to a sum. The square of such a sum is the variance of the same sum of unknowns.
    internal void AddRoot(double[] sum, int row, double times) => Add(sum.AsSpan(row, size - row), cells.AsSpan(row * stride + row, size - row), times);

    private double Dot(int row, int other, int from, int to) =>
        Dot(cells.AsSpan(row * stride + from, to - from), cells.AsSpan(other * stride + from, to - from));

    internal static double Dot(ReadOnlySpan<double> a, ReadOnlySpan<double> b)
    {
        var sum = Vector<double>.Zero;
        int i = 0, wide = Vector<double>.Count;
        for (; i <= a.Length - wide; i += wide) sum = Vector.FusedMultiplyAdd(new Vector<double>(a.Slice(i)), new Vector<double>(b.Slice(i)), sum);
        double rest = Vector.Sum(sum);
        for (; i < a.Length; i++) rest += a[i] * b[i];
        return rest;
    }

    private static void Add(Span<double> to, ReadOnlySpan<double> what, double times)
    {
        var factor = new Vector<double>(times);
        int i = 0, wide = Vector<double>.Count;
        for (; i <= to.Length - wide; i += wide) Vector.FusedMultiplyAdd(new Vector<double>(what.Slice(i)), factor, new Vector<double>(to.Slice(i))).CopyTo(to.Slice(i));
        for (; i < to.Length; i++) to[i] += what[i] * times;
    }

    // cell(row, column) -= sum over k in [from, to) of cell(row, k) * cell(column, k), for a tile. The rows of the tile start at rowBase and its columns
    // at columnBase: both name rows whose cells in [from, to) are final.
    private void Subtract(int top, int bottom, int left, int right, int from, int to, int rowBase, int columnBase)
    {
        for (int k = from; k < to; k += Depth)
        {
            int depth = Math.Min(Depth, to - k);
            for (int c = left; c < right; c += 4)
                for (int r = top; r < bottom; r += 3)
                {
                    if (c + 4 <= right && r + 3 <= bottom) Block(rowBase + r - top, columnBase + c - left, k, depth, r, c);
                    else
                        for (int row = r; row < Math.Min(bottom, r + 3); row++)
                            for (int column = c; column < Math.Min(right, c + 4); column++) cells[row * stride + column] -= Dot(row, column, k, k + depth);
                }
        }
    }

    // Three rows against four: as many sums as the registers of a common processor hold.
    private void Block(int row, int other, int from, int depth, int toRow, int toColumn)
    {
        ref double start = ref MemoryMarshal.GetArrayDataReference(cells);
        ref double a0 = ref Unsafe.Add(ref start, row * stride + from), a1 = ref Unsafe.Add(ref a0, stride), a2 = ref Unsafe.Add(ref a1, stride);
        ref double b0 = ref Unsafe.Add(ref start, other * stride + from), b1 = ref Unsafe.Add(ref b0, stride), b2 = ref Unsafe.Add(ref b1, stride), b3 = ref Unsafe.Add(ref b2, stride);
        Vector<double> s00 = default, s01 = default, s02 = default, s03 = default;
        Vector<double> s10 = default, s11 = default, s12 = default, s13 = default;
        Vector<double> s20 = default, s21 = default, s22 = default, s23 = default;
        nuint k = 0, wide = (nuint)Vector<double>.Count, end = (nuint)depth;
        for (; k + wide <= end; k += wide)
        {
            Vector<double> x = Vector.LoadUnsafe(ref a0, k), y = Vector.LoadUnsafe(ref a1, k), z = Vector.LoadUnsafe(ref a2, k), b = Vector.LoadUnsafe(ref b0, k);
            s00 = Vector.FusedMultiplyAdd(x, b, s00); s10 = Vector.FusedMultiplyAdd(y, b, s10); s20 = Vector.FusedMultiplyAdd(z, b, s20);
            b = Vector.LoadUnsafe(ref b1, k);
            s01 = Vector.FusedMultiplyAdd(x, b, s01); s11 = Vector.FusedMultiplyAdd(y, b, s11); s21 = Vector.FusedMultiplyAdd(z, b, s21);
            b = Vector.LoadUnsafe(ref b2, k);
            s02 = Vector.FusedMultiplyAdd(x, b, s02); s12 = Vector.FusedMultiplyAdd(y, b, s12); s22 = Vector.FusedMultiplyAdd(z, b, s22);
            b = Vector.LoadUnsafe(ref b3, k);
            s03 = Vector.FusedMultiplyAdd(x, b, s03); s13 = Vector.FusedMultiplyAdd(y, b, s13); s23 = Vector.FusedMultiplyAdd(z, b, s23);
        }
        Span<double> sums = stackalloc double[12] { Vector.Sum(s00), Vector.Sum(s01), Vector.Sum(s02), Vector.Sum(s03), Vector.Sum(s10), Vector.Sum(s11),
            Vector.Sum(s12), Vector.Sum(s13), Vector.Sum(s20), Vector.Sum(s21), Vector.Sum(s22), Vector.Sum(s23) };
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 4; j++)
            {
                double sum = sums[i * 4 + j];
                for (nuint rest = k; rest < end; rest++) sum += Unsafe.Add(ref a0, (nuint)(i * stride) + rest) * Unsafe.Add(ref b0, (nuint)(j * stride) + rest);
                cells[(toRow + i) * stride + toColumn + j] -= sum;
            }
    }
}
