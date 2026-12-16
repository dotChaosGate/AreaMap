using System.Numerics;

namespace AreaMap;

public readonly record struct CellRect(int X0, int Y0, int X1, int Y1, byte Value);

/// <summary>Cell grid reduced to merged rectangles and closed boundary outlines, rebuilt only when the cells change.</summary>
public sealed class GridMesh
{
    public readonly List<CellRect> Rects = new();
    // Room boundaries in cell units, one closed rectilinear loop per outline or hole.
    public readonly PolylineSet Outlines = new();
    private byte[] _out = Array.Empty<byte>();
    private readonly List<Vector2> _loop = new();
    public int Width { get; private set; }
    public int Height { get; private set; }
    private ulong _hash;

    public static ulong Hash(ReadOnlySpan<byte> cells)
    {
        var h = 1469598103934665603UL;
        foreach (var b in cells)
            h = (h ^ b) * 1099511628211UL;
        return h;
    }

    /// <summary>cells[y * width + x]; 0 is empty. False when nothing changed.</summary>
    public bool Rebuild(byte[] cells, int width, int height)
    {
        var hash = Hash(cells) ^ (ulong)(width * 7919 + height);
        if (hash == _hash && Width == width && Height == height)
            return false;
        _hash = hash;
        Width = width;
        Height = height;
        Rects.Clear();
        Outlines.Clear();

        var open = new Dictionary<(int x0, int x1, byte v), int>();
        var next = new Dictionary<(int x0, int x1, byte v), int>();
        for (var y = 0; y < height; y++)
        {
            next.Clear();
            var x = 0;
            while (x < width)
            {
                var v = cells[y * width + x];
                var start = x;
                while (x < width && cells[y * width + x] == v)
                    x++;
                if (v == 0)
                    continue;
                var key = (start, x, v);
                next[key] = open.TryGetValue(key, out var y0) ? y0 : y;
                open.Remove(key);
            }
            foreach (var (k, y0) in open)
                Rects.Add(new CellRect(k.x0, y0, k.x1, y, k.v));
            (open, next) = (next, open);
        }
        foreach (var (k, y0) in open)
            Rects.Add(new CellRect(k.x0, y0, k.x1, height, k.v));

        TraceOutlines(cells, width, height);
        return true;
    }

    // Boundary unit edges run clockwise around filled cells (y down). Where two loops touch at a corner the walk turns
    // towards the filled cell, so diagonal neighbours keep separate outlines.
    private void TraceOutlines(byte[] cells, int width, int height)
    {
        var vw = width + 1;
        var size = vw * (height + 1);
        if (_out.Length < size)
            _out = new byte[size];
        Array.Clear(_out, 0, size);
        bool Filled(int cx, int cy) => cx >= 0 && cy >= 0 && cx < width && cy < height && cells[cy * width + cx] != 0;
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                if (cells[y * width + x] == 0)
                    continue;
                if (!Filled(x, y - 1)) _out[y * vw + x] |= 1;
                if (!Filled(x + 1, y)) _out[y * vw + x + 1] |= 2;
                if (!Filled(x, y + 1)) _out[(y + 1) * vw + x + 1] |= 4;
                if (!Filled(x - 1, y)) _out[(y + 1) * vw + x] |= 8;
            }
        for (var v = 0; v < size; v++)
        {
            while (_out[v] != 0)
            {
                _loop.Clear();
                var dir = Lowest(_out[v]);
                var cur = v;
                var startDir = dir;
                while (true)
                {
                    _out[cur] &= (byte)~(1 << dir);
                    cur += dir switch { 0 => 1, 1 => vw, 2 => -1, _ => -vw };
                    var bits = cur == v ? _out[cur] | 1 << startDir : _out[cur];
                    var next = -1;
                    foreach (var turn in TurnOrder)
                    {
                        var nd = (dir + turn) & 3;
                        if ((bits & (1 << nd)) != 0) { next = nd; break; }
                    }
                    if (next < 0 || (cur == v && next == startDir))
                        break;
                    if (next != dir)
                        _loop.Add(new Vector2(cur % vw, cur / vw));
                    dir = next;
                }
                if (dir != startDir)
                    _loop.Add(new Vector2(v % vw, v / vw));
                Outlines.Add(_loop, true, 0);
            }
        }
    }

    private static readonly int[] TurnOrder = { 1, 0, 3 };

    private static int Lowest(byte bits) => (bits & 1) != 0 ? 0 : (bits & 2) != 0 ? 1 : (bits & 4) != 0 ? 2 : 3;
}

/// <summary>Iso-lines of a wrapping height grid (marching squares over cell centres), chained, simplified and smoothed, in cell units.
/// Lines are unwrapped along their length, so they may run past the grid edge into the next copy.</summary>
public sealed class ContourSet
{
    // Simplify tolerance and final tolerance in cells; turns sharper than about 80 degrees stay corners.
    private const float SimplifyCells = 0.12f, CleanCells = 0.02f, KeepCornerCos = 0.17f;

    // Tag = level, 1 (lowest) .. Levels.
    public readonly PolylineSet Lines = new();
    public int Levels { get; private set; }
    private ulong _hash;
    private bool _built;

    /// <summary>Hash of the grid and level count these lines were built from; null before the first build.</summary>
    public ulong? Key => _built ? _hash : null;

    public static ulong KeyFor(byte[] cells, int levels) => GridMesh.Hash(cells) * 31UL + (ulong)levels;

    /// <summary>Copies k (offset k * n) of a line spanning lineMin..lineMax that reach the box lo..hi.</summary>
    public static (int X0, int X1, int Y0, int Y1) Copies(Vector2 lineMin, Vector2 lineMax, Vector2 lo, Vector2 hi, float n) =>
        ((int)MathF.Ceiling((lo.X - lineMax.X) / n), (int)MathF.Floor((hi.X - lineMin.X) / n),
         (int)MathF.Ceiling((lo.Y - lineMax.Y) / n), (int)MathF.Floor((hi.Y - lineMin.Y) / n));

    public void Rebuild(byte[] cells, int n, int levels)
    {
        var hash = KeyFor(cells, levels);
        if (hash == _hash && _built)
            return;
        _hash = hash;
        _built = true;
        Lines.Clear();
        Levels = levels;

        // One blur pass so the lines follow the landform rather than single-texel steps.
        var h = new float[n * n];
        for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
            {
                float sum = 0, wsum = 0;
                for (var dy = -1; dy <= 1; dy++)
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        var w = dx == 0 && dy == 0 ? 4f : dx == 0 || dy == 0 ? 2f : 1f;
                        sum += cells[((y + dy + n) % n) * n + (x + dx + n) % n] * w;
                        wsum += w;
                    }
                h[y * n + x] = sum / wsum;
            }

        float lo = float.MaxValue, hi = float.MinValue;
        foreach (var v in h) { lo = MathF.Min(lo, v); hi = MathF.Max(hi, v); }
        if (hi - lo < 1f)
            return;

        for (var l = 1; l <= levels; l++)
        {
            var iso = lo + (hi - lo) * l / (levels + 1f);
            var level = l;
            IsoLines.Trace(h, n, n, iso, true, new Vector2(0.5f), (pts, closed) =>
            {
                var simple = LineOps.Simplify(pts, closed, SimplifyCells);
                var smooth = LineOps.Smooth(simple, closed, 2, KeepCornerCos);
                var clean = LineOps.Simplify(smooth, closed, CleanCells);
                // Unwrapped lines run past the grid; the copy whose box centre lies on the grid is kept.
                Vector2 bmin = new(float.MaxValue), bmax = new(float.MinValue);
                foreach (var q in clean)
                {
                    bmin = Vector2.Min(bmin, q);
                    bmax = Vector2.Max(bmax, q);
                }
                var mid = (bmin + bmax) * 0.5f;
                var shift = new Vector2(MathF.Floor(mid.X / n), MathF.Floor(mid.Y / n)) * n;
                for (var k = 0; k < clean.Count; k++)
                    clean[k] -= shift;
                Lines.Add(clean, closed, level);
            });
        }
    }
}
