using System.Numerics;

namespace AreaMap;

/// <summary>Map space to screen: screen = Offset + (p - Origin) * Scale. Scale components have equal magnitude; a negative one mirrors that axis.</summary>
public readonly struct LineXform
{
    public readonly Vector2 Origin, Offset, Scale;

    public LineXform(Vector2 origin, Vector2 offset, Vector2 scale)
    {
        Origin = origin;
        Offset = offset;
        Scale = scale;
    }

    public Vector2 Apply(Vector2 p) => Offset + (p - Origin) * Scale;

    public Vector2 Dir(Vector2 d) => new(Scale.X < 0f ? -d.X : d.X, Scale.Y < 0f ? -d.Y : d.Y);

    public float Length => MathF.Abs(Scale.X);
}

/// <summary>Polylines in map space with per-vertex join data, built once per geometry change.</summary>
public sealed class PolylineSet
{
    // Joins: turn under this angle needs no fill; within RightSlack of 90 degrees the lines alone make a square corner.
    private const float MinTurnCos = 0.978f; // 12 degrees
    private const float RightSlack = 0.07f;   // |cos| under this, about 4 degrees
    private const float MiterCos = -0.17f;    // 100 degrees: sharper turns get a bevel

    public const byte JoinNone = 0, JoinRight = 1, JoinMiter = 2, JoinBevel = 3;

    public readonly List<Vector2> Points = new();
    // Unit direction and map length of the segment that starts at each point.
    public readonly List<Vector2> Dirs = new();
    public readonly List<float> Lengths = new();
    // tan(turn / 2) and join kind at each point.
    public readonly List<float> TanHalf = new();
    public readonly List<byte> Join = new();
    private readonly List<(int Start, int Count, bool Closed, int Tag, Vector2 Min, Vector2 Max)> _lines = new();
    private readonly List<Vector2> _clean = new();

    public int Count => _lines.Count;
    public int PointCount => Points.Count;
    public Vector2 Min { get; private set; } = new(float.MaxValue);
    public Vector2 Max { get; private set; } = new(float.MinValue);

    public (int Start, int Count, bool Closed, int Tag, Vector2 Min, Vector2 Max) this[int i] => _lines[i];

    public void Clear()
    {
        Points.Clear();
        Dirs.Clear();
        Lengths.Clear();
        TanHalf.Clear();
        Join.Clear();
        _lines.Clear();
        Min = new Vector2(float.MaxValue);
        Max = new Vector2(float.MinValue);
    }

    public void Add(List<Vector2> pts, bool closed, int tag)
    {
        _clean.Clear();
        foreach (var p in pts)
            if (_clean.Count == 0 || Vector2.DistanceSquared(p, _clean[^1]) > 1e-10f)
                _clean.Add(p);
        if (closed && _clean.Count > 2 && Vector2.DistanceSquared(_clean[0], _clean[^1]) < 1e-10f)
            _clean.RemoveAt(_clean.Count - 1);
        pts = _clean;
        var n = pts.Count;
        if (n < 2 || (closed && n < 3))
            return;
        var start = Points.Count;
        Vector2 lo = new(float.MaxValue), hi = new(float.MinValue);
        for (var i = 0; i < n; i++)
        {
            var p = pts[i];
            var q = pts[i + 1 < n ? i + 1 : closed ? 0 : i];
            var d = q - p;
            var len = d.Length();
            Points.Add(p);
            Dirs.Add(len > 1e-9f ? d / len : Vector2.Zero);
            Lengths.Add(len);
            lo = Vector2.Min(lo, p);
            hi = Vector2.Max(hi, p);
        }
        for (var i = 0; i < n; i++)
        {
            if (!closed && (i == 0 || i == n - 1))
            {
                TanHalf.Add(0f);
                Join.Add(JoinNone);
                continue;
            }
            var d0 = Dirs[start + (i == 0 ? n - 1 : i - 1)];
            var d1 = Dirs[start + i];
            var cos = Vector2.Dot(d0, d1);
            var sin = MathF.Abs(d0.X * d1.Y - d0.Y * d1.X);
            TanHalf.Add(cos > -0.999f ? sin / (1f + cos) : 50f);
            Join.Add(cos > MinTurnCos ? JoinNone : MathF.Abs(cos) < RightSlack ? JoinRight : cos >= MiterCos ? JoinMiter : JoinBevel);
        }
        _lines.Add((start, n, closed, tag, lo, hi));
        Min = Vector2.Min(Min, lo);
        Max = Vector2.Max(Max, hi);
    }
}

/// <summary>Builds clean polylines: chaining, Douglas-Peucker simplification and corner-keeping Chaikin smoothing.</summary>
public static class LineOps
{
    /// <summary>Chains segments whose ends share a key into polylines. Open chains start at an end used by one segment.</summary>
    public static void Chain(List<(long Ka, Vector2 Pa, long Kb, Vector2 Pb)> segs, Action<List<Vector2>, bool> emit)
    {
        var byKey = new Dictionary<long, (int S0, int S1)>(segs.Count * 2);
        void Link(long k, int s)
        {
            if (!byKey.TryGetValue(k, out var e))
                byKey[k] = (s, -1);
            else if (e.S1 < 0)
                byKey[k] = (e.S0, s);
        }
        for (var i = 0; i < segs.Count; i++)
        {
            Link(segs[i].Ka, i);
            Link(segs[i].Kb, i);
        }
        var used = new bool[segs.Count];
        var pts = new List<Vector2>();

        void Walk(int s, long key)
        {
            pts.Clear();
            var first = s;
            var end = Vector2.Zero;
            while (s >= 0 && !used[s])
            {
                used[s] = true;
                var g = segs[s];
                var forward = g.Ka == key;
                pts.Add(forward ? g.Pa : g.Pb);
                end = forward ? g.Pb : g.Pa;
                key = forward ? g.Kb : g.Ka;
                var e = byKey[key];
                s = e.S0 == s ? e.S1 : e.S0;
            }
            var closed = s == first && pts.Count > 2;
            if (!closed)
                pts.Add(end);
            emit(pts, closed);
        }

        for (var i = 0; i < segs.Count; i++)
        {
            if (used[i])
                continue;
            if (byKey[segs[i].Ka].S1 < 0)
                Walk(i, segs[i].Ka);
            else if (byKey[segs[i].Kb].S1 < 0)
                Walk(i, segs[i].Kb);
        }
        for (var i = 0; i < segs.Count; i++)
            if (!used[i])
                Walk(i, segs[i].Ka);
    }

    /// <summary>Douglas-Peucker; a closed ring is split at its two most distant points first.</summary>
    public static List<Vector2> Simplify(List<Vector2> pts, bool closed, float tol)
    {
        var n = pts.Count;
        if (n < 3)
            return new List<Vector2>(pts);
        var keep = new bool[n];
        var tol2 = tol * tol;
        var stack = new Stack<(int, int)>();
        if (closed)
        {
            var far = 0;
            var best = -1f;
            for (var i = 1; i < n; i++)
            {
                var d = Vector2.DistanceSquared(pts[0], pts[i]);
                if (d > best) { best = d; far = i; }
            }
            keep[0] = keep[far] = true;
            stack.Push((0, far));
            stack.Push((far, n));
        }
        else
        {
            keep[0] = keep[n - 1] = true;
            stack.Push((0, n - 1));
        }
        while (stack.Count > 0)
        {
            var (a, b) = stack.Pop();
            if (b - a < 2)
                continue;
            var pa = pts[a];
            var pb = pts[b % n];
            var idx = -1;
            var max = tol2;
            for (var i = a + 1; i < b; i++)
            {
                var d = SegDist2(pts[i], pa, pb);
                if (d > max) { max = d; idx = i; }
            }
            if (idx < 0)
                continue;
            keep[idx] = true;
            stack.Push((a, idx));
            stack.Push((idx, b));
        }
        var res = new List<Vector2>();
        for (var i = 0; i < n; i++)
            if (keep[i])
                res.Add(pts[i]);
        return res;
    }

    /// <summary>Chaikin corner cutting; vertices that turn more than keepCos (cosine of the turn) stay sharp.</summary>
    public static List<Vector2> Smooth(List<Vector2> pts, bool closed, int iterations, float keepCos)
    {
        var cur = pts;
        var sharp = new List<bool>();
        for (var i = 0; i < cur.Count; i++)
            sharp.Add(!closed && (i == 0 || i == cur.Count - 1) || Turn(cur, i, closed) < keepCos);
        for (var it = 0; it < iterations; it++)
        {
            var n = cur.Count;
            if (n < 3)
                break;
            var next = new List<Vector2>(n * 2);
            var nextSharp = new List<bool>(n * 2);
            for (var i = 0; i < n; i++)
            {
                var p = cur[i];
                if (sharp[i])
                {
                    next.Add(p);
                    nextSharp.Add(true);
                    continue;
                }
                var prev = cur[(i + n - 1) % n];
                var nxt = cur[(i + 1) % n];
                next.Add(Vector2.Lerp(p, prev, 0.25f));
                nextSharp.Add(false);
                next.Add(Vector2.Lerp(p, nxt, 0.25f));
                nextSharp.Add(false);
            }
            cur = next;
            sharp = nextSharp;
        }
        return cur == pts ? new List<Vector2>(pts) : cur;
    }

    // Cosine of the angle between the incoming and outgoing direction at i (1 = straight).
    private static float Turn(List<Vector2> p, int i, bool closed)
    {
        var n = p.Count;
        if (!closed && (i == 0 || i == n - 1))
            return 1f;
        var a = p[i] - p[(i + n - 1) % n];
        var b = p[(i + 1) % n] - p[i];
        var la = a.Length();
        var lb = b.Length();
        return la < 1e-9f || lb < 1e-9f ? 1f : Vector2.Dot(a, b) / (la * lb);
    }

    private static float SegDist2(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        var l2 = ab.LengthSquared();
        if (l2 < 1e-12f)
            return Vector2.DistanceSquared(p, a);
        var t = Math.Clamp(Vector2.Dot(p - a, ab) / l2, 0f, 1f);
        return Vector2.DistanceSquared(p, a + ab * t);
    }
}

/// <summary>Marching squares over grid points, chained into polylines.</summary>
public static class IsoLines
{
    /// <summary>h[y * w + x]. With wrap the grid is a torus and lines are unwrapped along their length; without it
    /// the caller keeps the border below iso so every line closes. Points are in grid units plus offset.</summary>
    public static void Trace(float[] h, int w, int hgt, float iso, bool wrap, Vector2 offset, Action<List<Vector2>, bool> emit)
    {
        var segs = new List<(long, Vector2, long, Vector2)>();
        int cw = wrap ? w : w - 1, ch = wrap ? hgt : hgt - 1;
        long H(int x, int y) => ((long)(y % hgt) * w + x % w) * 2;
        long V(int x, int y) => ((long)(y % hgt) * w + x % w) * 2 + 1;
        for (var y = 0; y < ch; y++)
            for (var x = 0; x < cw; x++)
            {
                int x1 = (x + 1) % w, y1 = (y + 1) % hgt;
                float a = h[y * w + x], b = h[y * w + x1], c = h[y1 * w + x1], d = h[y1 * w + x];
                var idx = (a > iso ? 1 : 0) | (b > iso ? 2 : 0) | (c > iso ? 4 : 0) | (d > iso ? 8 : 0);
                if (idx is 0 or 15)
                    continue;
                var o = new Vector2(x, y) + offset;
                (long, Vector2) Top() => (H(x, y), o + new Vector2(T(a, b, iso), 0));
                (long, Vector2) Right() => (V(x + 1, y), o + new Vector2(1, T(b, c, iso)));
                (long, Vector2) Bottom() => (H(x, y + 1), o + new Vector2(T(d, c, iso), 1));
                (long, Vector2) Left() => (V(x, y), o + new Vector2(0, T(a, d, iso)));
                void Add((long K, Vector2 P) p, (long K, Vector2 P) q) => segs.Add((p.K, p.P, q.K, q.P));
                var centreHigh = (a + b + c + d) / 4f > iso;
                switch (idx)
                {
                    case 1: case 14: Add(Left(), Top()); break;
                    case 2: case 13: Add(Top(), Right()); break;
                    case 3: case 12: Add(Left(), Right()); break;
                    case 4: case 11: Add(Right(), Bottom()); break;
                    case 6: case 9: Add(Top(), Bottom()); break;
                    case 7: case 8: Add(Left(), Bottom()); break;
                    case 5:
                        if (centreHigh) { Add(Left(), Bottom()); Add(Top(), Right()); }
                        else { Add(Left(), Top()); Add(Right(), Bottom()); }
                        break;
                    case 10:
                        if (centreHigh) { Add(Left(), Top()); Add(Right(), Bottom()); }
                        else { Add(Left(), Bottom()); Add(Top(), Right()); }
                        break;
                }
            }
        if (!wrap)
        {
            LineOps.Chain(segs, emit);
            return;
        }
        var unwrapped = new List<Vector2>();
        LineOps.Chain(segs, (pts, closed) =>
        {
            unwrapped.Clear();
            var shift = Vector2.Zero;
            for (var i = 0; i < pts.Count; i++)
            {
                if (i > 0)
                    shift += Jump(pts[i] - pts[i - 1], w, hgt);
                unwrapped.Add(pts[i] + shift);
            }
            if (closed)
            {
                var close = shift + Jump(pts[0] - pts[^1], w, hgt);
                if (close != Vector2.Zero)
                {
                    // Loops around the torus continue in the next copy.
                    unwrapped.Add(pts[0] + close);
                    closed = false;
                }
            }
            emit(unwrapped, closed);
        });
    }

    private static Vector2 Jump(Vector2 d, int w, int h) =>
        new(d.X > w / 2f ? -w : d.X < -w / 2f ? w : 0, d.Y > h / 2f ? -h : d.Y < -h / 2f ? h : 0);

    private static float T(float p, float q, float iso) => MathF.Abs(q - p) < 1e-6f ? 0.5f : Math.Clamp((iso - p) / (q - p), 0f, 1f);
}

/// <summary>Thick polylines from butt-ended line segments. Joins: trimmed so the inner sides meet and the outer wedge filled
/// with a miter (up to 100 degrees) or bevel, right angles closed by extending one segment, turns under 12 degrees
/// abutted. No two pieces overlap at a join, so see-through colours stay even at the corners.
/// Segments meeting at shallow turns, right angles and miters that need no clamping go out as one polyline, whose own
/// mitered corners cover the same area; bevels and clamped miters keep the separate pieces.</summary>
public static class Stroke
{
    private const int MaxRun = 1024;
    // How a joined vertex is closed if a run must still break there.
    private const byte NotJoined = 0, JoinedAbut = 1, JoinedRight = 2, JoinedMiter = 3;
    private const byte SegDrawn = 1, SegStartIn = 2, SegEndIn = 4;
    private static Vector2[] _p = new Vector2[256], _a = new Vector2[256], _b = new Vector2[256], _d = new Vector2[256];
    private static float[] _t0 = new float[256], _t1 = new float[256], _e = new float[256];
    private static byte[] _joined = new byte[256], _seg = new byte[256];
    private static readonly Vector2[] _run = new Vector2[MaxRun];

    /// <summary>Draws one polyline of the set; returns the triangles submitted. Without a clipping window (exact) segments
    /// are cut at the clip rectangle and joins near its edge are left out.</summary>
    public static int Draw(PolylineSet set, int line, in LineXform xf, float width, Vector4 col, Vector2 clipMin, Vector2 clipMax,
        bool exact = false)
    {
        var (start, n, closed, _, lo, hi) = set[line];
        var pad = new Vector2(width + 1f);
        var s0 = xf.Apply(lo);
        var s1 = xf.Apply(hi);
        var bmin = Vector2.Min(s0, s1) - pad;
        var bmax = Vector2.Max(s0, s1) + pad;
        if (bmax.X < clipMin.X || bmax.Y < clipMin.Y || bmin.X > clipMax.X || bmin.Y > clipMax.Y)
            return 0;
        if (_p.Length < n)
        {
            var size = Math.Max(n, _p.Length * 2);
            _p = new Vector2[size];
            _a = new Vector2[size];
            _b = new Vector2[size];
            _d = new Vector2[size];
            _t0 = new float[size];
            _t1 = new float[size];
            _e = new float[size];
            _joined = new byte[size];
            _seg = new byte[size];
        }
        var half = width * 0.5f;
        var k = xf.Length;
        var cmin = exact ? clipMin + pad : clipMin - pad;
        var cmax = exact ? clipMax - pad : clipMax + pad;
        var pts = set.Points;
        var dirs = set.Dirs;
        var lens = set.Lengths;
        for (var i = 0; i < n; i++)
        {
            _p[i] = xf.Apply(pts[start + i]);
            _t0[i] = _t1[i] = 0f;
            _joined[i] = NotJoined;
        }
        var tris = 0;
        var canvas = Icons.Canvas;
        for (var j = closed ? 0 : 1; j < (closed ? n : n - 1); j++)
        {
            var kind = set.Join[start + j];
            if (kind == PolylineSet.JoinNone)
            {
                _joined[j] = JoinedAbut;
                continue;
            }
            var prev = j == 0 ? n - 1 : j - 1;
            var e = half * set.TanHalf[start + j];
            // The polyline also cuts into the previous segment, so both must be long enough.
            var room = MathF.Min(lens[start + prev], lens[start + j]);
            if (kind == PolylineSet.JoinRight && e < 0.5f * room * k)
            {
                _joined[j] = JoinedRight;
                _e[j] = e;
                continue;
            }
            var ec = MathF.Min(e, 0.5f * MathF.Min(lens[start + prev], lens[start + j]) * k);
            if (kind == PolylineSet.JoinMiter && ec >= e)
            {
                _joined[j] = JoinedMiter;
                _e[j] = e;
                continue;
            }
            _t1[prev] += ec;
            _t0[j] += ec;
            var jp = _p[j];
            if (jp.X < cmin.X || jp.Y < cmin.Y || jp.X > cmax.X || jp.Y > cmax.Y)
                continue;
            tris += JoinPieces(kind == PolylineSet.JoinBevel, jp, xf.Dir(dirs[start + prev]), xf.Dir(dirs[start + j]), e, ec, half, col, canvas);
        }
        var segCount = closed ? n : n - 1;
        for (var i = 0; i < segCount; i++)
        {
            _seg[i] = 0;
            var len = lens[start + i] * k;
            if (len - _t0[i] - _t1[i] < 0.01f)
                continue;
            var d = xf.Dir(dirs[start + i]);
            var a = _p[i] + d * _t0[i];
            var b = _p[i + 1 < n ? i + 1 : 0] - d * _t1[i];
            byte flags = SegDrawn | SegStartIn | SegEndIn;
            if (exact)
            {
                var aIn = Inside(a, clipMin, clipMax);
                var bIn = Inside(b, clipMin, clipMax);
                if (!(aIn && bIn) && !ClipSegment(a, b, clipMin, clipMax, out a, out b))
                    continue;
                flags = (byte)(SegDrawn | (aIn ? SegStartIn : 0) | (bIn ? SegEndIn : 0));
            }
            else if (MathF.Max(a.X, b.X) < cmin.X || MathF.Max(a.Y, b.Y) < cmin.Y || MathF.Min(a.X, b.X) > cmax.X || MathF.Min(a.Y, b.Y) > cmax.Y)
                continue;
            // A cut that leaves almost nothing would give the polyline a segment without a direction.
            if (Vector2.DistanceSquared(a, b) < 1e-4f)
                continue;
            tris += 2;
            _a[i] = a;
            _b[i] = b;
            _d[i] = d;
            _seg[i] = flags;
        }
        tris += DrawRuns(n, closed, segCount, col, width, cmin, cmax, canvas);
        return tris;
    }

    // Outer wedge of a trimmed join: miter up to 100 degrees, bevel beyond.
    private static int JoinPieces(bool bevel, Vector2 jp, Vector2 d0, Vector2 d1, float e, float ec, float half, Vector4 col, ICanvas canvas)
    {
        var left = d0.X * d1.Y - d0.Y * d1.X > 0f;
        var n0 = left ? new Vector2(d0.Y, -d0.X) : new Vector2(-d0.Y, d0.X);
        var n1 = left ? new Vector2(d1.Y, -d1.X) : new Vector2(-d1.Y, d1.X);
        var aOut = jp - d0 * ec + n0 * half;
        var bOut = jp + d1 * ec + n1 * half;
        var inner = ec < e - 1e-3f ? jp : jp - d0 * ec - n0 * half;
        if (bevel)
        {
            // Outer corners at the vertex itself; the trimmed ends sit too far back on sharp turns.
            var c0 = jp + n0 * half;
            var c1 = jp + n1 * half;
            canvas.Tri(inner, aOut, c0, col);
            canvas.Tri(inner, c0, c1, col);
            canvas.Tri(inner, c1, bOut, col);
            return 3;
        }
        var m = jp + (n0 + n1) * (half / (1f + Vector2.Dot(d0, d1)));
        canvas.Tri(inner, aOut, m, col);
        canvas.Tri(inner, m, bOut, col);
        return 2;
    }

    // Segment i runs on into the next one: both drawn, their shared vertex inside the clip and joined.
    private static bool Links(int i, bool closed, int segCount)
    {
        var next = i + 1 < segCount ? i + 1 : closed ? 0 : -1;
        return next >= 0 && _joined[next] != NotJoined && (_seg[i] & (SegDrawn | SegEndIn)) == (SegDrawn | SegEndIn)
            && (_seg[next] & (SegDrawn | SegStartIn)) == (SegDrawn | SegStartIn);
    }

    private static int DrawRuns(int n, bool closed, int segCount, Vector4 col, float width, Vector2 cmin, Vector2 cmax, ICanvas canvas)
    {
        // A closed line starts after a break, so no run wraps past its first point; with none it is one closed polyline.
        var first = 0;
        var wrap = false;
        if (closed)
        {
            first = -1;
            for (var i = 0; i < segCount && first < 0; i++)
                if (!Links(i == 0 ? segCount - 1 : i - 1, true, segCount))
                    first = i;
            if (first < 0 && n <= MaxRun)
            {
                for (var i = 0; i < n; i++)
                    _run[i] = _a[i];
                canvas.Polyline(_run.AsSpan(0, n), col, width, true);
                return 0;
            }
            if (first < 0)
            {
                first = 0;
                wrap = true;
            }
        }
        var half = width * 0.5f;
        var tris = 0;
        var count = 0;
        var prev = -1;
        var wrapEnd = Vector2.Zero;
        for (var q = 0; q < segCount; q++)
        {
            var i = first + q;
            if (i >= segCount)
                i -= segCount;
            if ((_seg[i] & SegDrawn) == 0)
                continue;
            if (count == 0)
            {
                var a = _a[i];
                if (wrap && q == 0)
                    tris += Break(i, segCount - 1, ref wrapEnd, ref a, half, col, cmin, cmax, canvas);
                _run[count++] = a;
            }
            else if (count == MaxRun)
            {
                var a = _run[count - 1];
                tris += Break(i, prev, ref _run[count - 1], ref a, half, col, cmin, cmax, canvas);
                Flush(count, col, width, canvas);
                count = 0;
                _run[count++] = a;
            }
            _run[count++] = _b[i];
            prev = i;
            if (q == segCount - 1 || !Links(i, closed, segCount))
            {
                if (wrap && q == segCount - 1)
                    _run[count - 1] = wrapEnd;
                Flush(count, col, width, canvas);
                count = 0;
            }
        }
        return tris;
    }

    // Closes joined vertex v (end of segment prev, start of segment v) the way the separate pieces do when a run
    // must break there: end and start move apart or overlap as the trims say, a miter gets its wedge.
    private static int Break(int v, int prev, ref Vector2 end, ref Vector2 start, float half, Vector4 col, Vector2 cmin, Vector2 cmax,
        ICanvas canvas)
    {
        var jp = _a[v];
        var d0 = _d[prev];
        var d1 = _d[v];
        var e = _e[v];
        switch (_joined[v])
        {
            case JoinedRight:
                end = jp + d0 * e;
                start = jp + d1 * e;
                return 0;
            case JoinedMiter:
                end = jp - d0 * e;
                start = jp + d1 * e;
                if (jp.X < cmin.X || jp.Y < cmin.Y || jp.X > cmax.X || jp.Y > cmax.Y)
                    return 0;
                return JoinPieces(false, jp, d0, d1, e, e, half, col, canvas);
            default:
                end = start = jp;
                return 0;
        }
    }

    private static void Flush(int count, Vector4 col, float width, ICanvas canvas)
    {
        if (count == 2)
            canvas.Line(_run[0], _run[1], col, width);
        else if (count > 2)
            canvas.Polyline(_run.AsSpan(0, count), col, width, false);
    }

    private static bool Inside(Vector2 p, Vector2 min, Vector2 max) => p.X >= min.X && p.Y >= min.Y && p.X <= max.X && p.Y <= max.Y;

    // Liang-Barsky.
    public static bool ClipSegment(Vector2 p0, Vector2 p1, Vector2 min, Vector2 max, out Vector2 a, out Vector2 b)
    {
        float t0 = 0f, t1 = 1f;
        var d = p1 - p0;
        bool Test(float p, float q)
        {
            if (p == 0f)
                return q >= 0f;
            var r = q / p;
            if (p < 0f)
            {
                if (r > t1) return false;
                if (r > t0) t0 = r;
            }
            else
            {
                if (r < t0) return false;
                if (r < t1) t1 = r;
            }
            return true;
        }
        a = b = default;
        if (!Test(-d.X, p0.X - min.X) || !Test(d.X, max.X - p0.X) || !Test(-d.Y, p0.Y - min.Y) || !Test(d.Y, max.Y - p0.Y))
            return false;
        a = p0 + d * t0;
        b = p0 + d * t1;
        return true;
    }
}
