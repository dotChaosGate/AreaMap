using System.Numerics;

namespace AreaMap;

/// <summary>Walkable streets of a town from its collision mesh: floors minus walls on a raster, the regions the wall faces
/// look into, closed and cleaned, then traced into simplified closed outlines.</summary>
internal static class TownLayout
{
    private const float Res = 25f;           // world units per raster pixel
    private const int WallRadius = 2;        // walls block this many pixels each side: closes gaps and merges double walls
    private const int CloseRadius = 3;       // inlets narrower than twice this are filled (wall stubs, door niches)
    private const int FloorReach = 4;        // floors are widened by this, so walls rather than ragged floor edges bound the streets
    private const int Margin = 8;
    private const int MaxPixels = 1_500_000;
    private const float MinAreaUnits = 250f * 250f;  // walkable pieces smaller than this are dropped
    private const float MaxHoleUnits = 300f * 300f;  // enclosed holes smaller than this are filled
    private const float SimplifyUnits = 35f, CleanUnits = 8f;
    private const float KeepCornerCos = 0.57f;       // turns sharper than about 55 degrees stay corners
    private const float MaxExtentUnits = 200_000f;
    // Fill image: GameTexture.MaxSize per side, texels no finer than MinTexelUnits, at most MaxTexels in all.
    private const int MaxTextureSide = 2048, MaxTexels = 1 << 21, TexelPad = 2, SubRows = 4;
    private const float MinTexelUnits = 4f;

    /// <summary>False when no street region was found; the outline then holds the raw walls.</summary>
    public static bool Build(TownMap map)
    {
        map.Outline.Clear();
        map.Fill = null;
        if (TryTrace(map))
        {
            map.Fill = Rasterise(map.Outline);
            return true;
        }
        map.Outline.Clear();
        map.Fill = null;
        var pair = new List<Vector2>(2);
        foreach (var w in map.Walls)
        {
            pair.Clear();
            pair.Add(w.A);
            pair.Add(w.B);
            map.Outline.Add(pair, false, 0);
        }
        return false;
    }

    private static bool TryTrace(TownMap map)
    {
        if (map.Walls.Count == 0 || map.Floors.Count == 0)
            return false;
        Vector2 lo = new(float.MaxValue), hi = new(float.MinValue);
        foreach (var w in map.Walls)
        {
            lo = Vector2.Min(lo, Vector2.Min(w.A, w.B));
            hi = Vector2.Max(hi, Vector2.Max(w.A, w.B));
        }
        var extent = hi - lo;
        if (!float.IsFinite(extent.X) || !float.IsFinite(extent.Y) || extent.X > MaxExtentUnits || extent.Y > MaxExtentUnits)
            return false;
        var res = Res;
        int W = 0, H = 0;
        for (var tries = 0; ; tries++)
        {
            if (tries == 40)
                return false;
            W = (int)MathF.Ceiling(extent.X / res) + 2 * Margin;
            H = (int)MathF.Ceiling(extent.Y / res) + 2 * Margin;
            if ((long)W * H <= MaxPixels)
                break;
            res *= 1.25f;
        }
        var origin = lo - new Vector2(Margin * res);
        Vector2 ToPx(Vector2 p) => (p - origin) / res;

        var floor = new byte[W * H];
        foreach (var f in map.Floors)
            FillTriangle(floor, W, H, ToPx(f.A), ToPx(f.B), ToPx(f.C));
        Dilate(floor, W, H, FloorReach);
        var wall = new byte[W * H];
        foreach (var w in map.Walls)
            ThickSegment(wall, W, H, ToPx(w.A), ToPx(w.B), WallRadius);

        var labels = new int[W * H];
        for (var i = 0; i < labels.Length; i++)
            labels[i] = floor[i] != 0 && wall[i] == 0 ? -1 : 0;
        var areas = new List<int> { 0 };
        var queue = new Queue<int>();
        for (var i = 0; i < labels.Length; i++)
            if (labels[i] == -1)
                areas.Add(Flood(labels, W, H, i, -1, areas.Count, queue));

        // Each wall face votes for the region in front of it and against the region behind it.
        var votesIn = new float[areas.Count];
        var votesOut = new float[areas.Count];
        var reach = WallRadius + 1.5f;
        foreach (var w in map.Walls)
        {
            var a = ToPx(w.A);
            var b = ToPx(w.B);
            var len = Vector2.Distance(a, b);
            var steps = Math.Max(1, (int)MathF.Ceiling(len));
            for (var s = 0; s < steps; s++)
            {
                var m = Vector2.Lerp(a, b, (s + 0.5f) / steps);
                var front = LabelAt(labels, W, H, m + w.N * reach);
                var back = LabelAt(labels, W, H, m - w.N * reach);
                if (front > 0) votesIn[front] += len / steps;
                if (back > 0) votesOut[back] += len / steps;
            }
        }
        var walk = new byte[W * H];
        var minArea = MinAreaUnits / (res * res);
        var any = false;
        var street = new bool[areas.Count];
        for (var c = 1; c < areas.Count; c++)
            street[c] = areas[c] >= minArea && votesIn[c] > 4f && votesIn[c] > 1.2f * votesOut[c];
        for (var i = 0; i < labels.Length; i++)
            if (labels[i] > 0 && street[labels[i]])
            {
                walk[i] = 1;
                any = true;
            }
        if (!any)
            return false;

        // Back out to the wall centre lines, closing narrow inlets on the way.
        Dilate(walk, W, H, WallRadius + CloseRadius);
        Erode(walk, W, H, CloseRadius);
        FillHoles(walk, W, H, MaxHoleUnits / (res * res), labels, queue);
        DropSmall(walk, W, H, minArea, labels, queue);

        var field = new float[W * H];
        for (var y = 1; y < H - 1; y++)
            for (var x = 1; x < W - 1; x++)
            {
                var i = y * W + x;
                field[i] = (4 * walk[i] + 2 * (walk[i - 1] + walk[i + 1] + walk[i - W] + walk[i + W])
                            + walk[i - W - 1] + walk[i - W + 1] + walk[i + W - 1] + walk[i + W + 1]) / 16f;
            }
        var world = new List<Vector2>();
        var simplifyPx = SimplifyUnits / res;
        var cleanPx = CleanUnits / res;
        IsoLines.Trace(field, W, H, 0.5f, false, Vector2.Zero, (pts, closed) =>
        {
            var simple = LineOps.Simplify(pts, closed, simplifyPx);
            var smooth = LineOps.Smooth(simple, closed, 2, KeepCornerCos);
            var clean = LineOps.Simplify(smooth, closed, cleanPx);
            world.Clear();
            foreach (var p in clean)
                world.Add(origin + p * res);
            map.Outline.Add(world, closed, 0);
        });
        return map.Outline.Count > 0;
    }

    // Even-odd coverage of the closed outlines: SubRows scanlines per texel row, exact horizontal coverage on each.
    internal static TownMap.FillImage? Rasterise(PolylineSet set)
    {
        Vector2 lo = new(float.MaxValue), hi = new(float.MinValue);
        for (var i = 0; i < set.Count; i++)
        {
            var line = set[i];
            if (!line.Closed || line.Count < 3)
                continue;
            lo = Vector2.Min(lo, line.Min);
            hi = Vector2.Max(hi, line.Max);
        }
        var size = hi - lo;
        if (!(size.X > 0f && size.Y > 0f) || size.X > MaxExtentUnits || size.Y > MaxExtentUnits)
            return null;
        var texel = MathF.Max(MinTexelUnits, MathF.Max(size.X, size.Y) / (MaxTextureSide - 2 * TexelPad));
        int w = 0, h = 0;
        for (var tries = 0; ; tries++)
        {
            if (tries == 100)
                return null;
            w = (int)MathF.Ceiling(size.X / texel) + 2 * TexelPad;
            h = (int)MathF.Ceiling(size.Y / texel) + 2 * TexelPad;
            if (w <= MaxTextureSide && h <= MaxTextureSide && (long)w * h <= MaxTexels)
                break;
            texel *= 1.05f;
        }
        var min = lo - new Vector2(TexelPad * texel);

        // Edges in texel units, bucketed by the rows they cross.
        var edges = new List<(Vector2 A, Vector2 B)>();
        for (var i = 0; i < set.Count; i++)
        {
            var (start, n, closed, _, _, _) = set[i];
            if (!closed || n < 3)
                continue;
            for (var k = 0; k < n; k++)
            {
                var a = (set.Points[start + k] - min) / texel;
                var b = (set.Points[start + (k + 1) % n] - min) / texel;
                if (a.Y != b.Y)
                    edges.Add(a.Y < b.Y ? (a, b) : (b, a));
            }
        }
        var rowStart = new int[h + 1];
        foreach (var (a, b) in edges)
            for (var r = Math.Max(0, (int)a.Y); r <= Math.Min(h - 1, (int)b.Y); r++)
                rowStart[r + 1]++;
        for (var r = 0; r < h; r++)
            rowStart[r + 1] += rowStart[r];
        var rowEdges = new int[rowStart[h]];
        var fillAt = (int[])rowStart.Clone();
        for (var e = 0; e < edges.Count; e++)
            for (var r = Math.Max(0, (int)edges[e].A.Y); r <= Math.Min(h - 1, (int)edges[e].B.Y); r++)
                rowEdges[fillAt[r]++] = e;

        var rgba = new byte[w * h * 4];
        var acc = new float[w];
        var xs = new List<float>();
        const float weight = 1f / SubRows;
        for (var r = 0; r < h; r++)
        {
            Array.Clear(acc);
            for (var s = 0; s < SubRows; s++)
            {
                var y = r + (s + 0.5f) * weight;
                xs.Clear();
                for (var j = rowStart[r]; j < rowStart[r + 1]; j++)
                {
                    var (a, b) = edges[rowEdges[j]];
                    if (y >= a.Y && y < b.Y)
                        xs.Add(a.X + (b.X - a.X) * (y - a.Y) / (b.Y - a.Y));
                }
                xs.Sort();
                for (var j = 0; j + 1 < xs.Count; j += 2)
                    Span(acc, w, xs[j], xs[j + 1], weight);
            }
            var o = r * w * 4;
            for (var x = 0; x < w; x++, o += 4)
            {
                rgba[o] = rgba[o + 1] = rgba[o + 2] = 255;
                rgba[o + 3] = (byte)MathF.Round(Math.Clamp(acc[x], 0f, 1f) * 255f);
            }
        }
        return new TownMap.FillImage(rgba, w, h, min, min + new Vector2(w, h) * texel);
    }

    private static void Span(float[] acc, int w, float x0, float x1, float weight)
    {
        x0 = Math.Clamp(x0, 0f, w);
        x1 = Math.Clamp(x1, 0f, w);
        if (x1 <= x0)
            return;
        int i0 = (int)x0, i1 = (int)x1;
        if (i0 == i1)
        {
            acc[i0] += (x1 - x0) * weight;
            return;
        }
        acc[i0] += (i0 + 1 - x0) * weight;
        for (var i = i0 + 1; i < i1; i++)
            acc[i] += weight;
        if (i1 < w)
            acc[i1] += (x1 - i1) * weight;
    }

    private static int LabelAt(int[] labels, int w, int h, Vector2 p)
    {
        int x = (int)p.X, y = (int)p.Y;
        return x < 0 || y < 0 || x >= w || y >= h ? 0 : labels[y * w + x];
    }

    // Pixel centres inside the triangle.
    private static void FillTriangle(byte[] m, int w, int h, Vector2 a, Vector2 b, Vector2 c)
    {
        var area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        if (MathF.Abs(area) < 1e-6f)
            return;
        int x0 = Math.Max(0, (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X))));
        int x1 = Math.Min(w - 1, (int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X))));
        int y0 = Math.Max(0, (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y))));
        int y1 = Math.Min(h - 1, (int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y))));
        var sign = MathF.Sign(area);
        for (var y = y0; y <= y1; y++)
            for (var x = x0; x <= x1; x++)
            {
                var p = new Vector2(x + 0.5f, y + 0.5f);
                var e0 = ((b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X)) * sign;
                var e1 = ((c.X - b.X) * (p.Y - b.Y) - (c.Y - b.Y) * (p.X - b.X)) * sign;
                var e2 = ((a.X - c.X) * (p.Y - c.Y) - (a.Y - c.Y) * (p.X - c.X)) * sign;
                if (e0 >= -0.5f && e1 >= -0.5f && e2 >= -0.5f)
                    m[y * w + x] = 1;
            }
    }

    private static void ThickSegment(byte[] m, int w, int h, Vector2 a, Vector2 b, float r)
    {
        int x0 = Math.Max(0, (int)MathF.Floor(MathF.Min(a.X, b.X) - r - 1));
        int x1 = Math.Min(w - 1, (int)MathF.Ceiling(MathF.Max(a.X, b.X) + r + 1));
        int y0 = Math.Max(0, (int)MathF.Floor(MathF.Min(a.Y, b.Y) - r - 1));
        int y1 = Math.Min(h - 1, (int)MathF.Ceiling(MathF.Max(a.Y, b.Y) + r + 1));
        // Pixels whose square of half-side r touches the segment (Liang-Barsky against the square).
        var d = b - a;
        for (var y = y0; y <= y1; y++)
            for (var x = x0; x <= x1; x++)
                if (Touches(a, d, x + 0.5f - r, y + 0.5f - r, x + 0.5f + r, y + 0.5f + r))
                    m[y * w + x] = 1;
    }

    private static bool Touches(Vector2 a, Vector2 d, float minX, float minY, float maxX, float maxY)
    {
        float t0 = 0f, t1 = 1f;
        bool Clip(float p, float q)
        {
            if (MathF.Abs(p) < 1e-9f)
                return q >= 0f;
            var t = q / p;
            if (p < 0f) { if (t > t1) return false; if (t > t0) t0 = t; }
            else { if (t < t0) return false; if (t < t1) t1 = t; }
            return true;
        }
        return Clip(-d.X, a.X - minX) && Clip(d.X, maxX - a.X) && Clip(-d.Y, a.Y - minY) && Clip(d.Y, maxY - a.Y);
    }

    // 4-connected flood of cells equal to match; returns the cell count.
    private static int Flood(int[] labels, int w, int h, int seed, int match, int id, Queue<int> q)
    {
        var count = 0;
        labels[seed] = id;
        q.Enqueue(seed);
        while (q.Count > 0)
        {
            var i = q.Dequeue();
            count++;
            int x = i % w, y = i / w;
            if (x > 0 && labels[i - 1] == match) { labels[i - 1] = id; q.Enqueue(i - 1); }
            if (x < w - 1 && labels[i + 1] == match) { labels[i + 1] = id; q.Enqueue(i + 1); }
            if (y > 0 && labels[i - w] == match) { labels[i - w] = id; q.Enqueue(i - w); }
            if (y < h - 1 && labels[i + w] == match) { labels[i + w] = id; q.Enqueue(i + w); }
        }
        return count;
    }

    // Square neighbourhood (chessboard distance), so axis-aligned corners stay square.
    private static void Dilate(byte[] m, int w, int h, int r)
    {
        var tmp = new byte[w * h];
        for (var y = 0; y < h; y++)
        {
            var row = y * w;
            var last = int.MinValue / 2;
            for (var x = 0; x < w; x++)
            {
                if (m[row + x] != 0) last = x;
                tmp[row + x] = x - last <= r ? (byte)1 : (byte)0;
            }
            last = int.MaxValue / 2;
            for (var x = w - 1; x >= 0; x--)
            {
                if (m[row + x] != 0) last = x;
                if (last - x <= r) tmp[row + x] = 1;
            }
        }
        for (var x = 0; x < w; x++)
        {
            var last = int.MinValue / 2;
            for (var y = 0; y < h; y++)
            {
                if (tmp[y * w + x] != 0) last = y;
                m[y * w + x] = y - last <= r ? (byte)1 : (byte)0;
            }
            last = int.MaxValue / 2;
            for (var y = h - 1; y >= 0; y--)
            {
                if (tmp[y * w + x] != 0) last = y;
                if (last - y <= r) m[y * w + x] = 1;
            }
        }
    }

    private static void Erode(byte[] m, int w, int h, int r)
    {
        for (var i = 0; i < m.Length; i++)
            m[i] ^= 1;
        Dilate(m, w, h, r);
        for (var i = 0; i < m.Length; i++)
            m[i] ^= 1;
    }

    // Empty regions that do not reach the raster edge and are smaller than maxArea cells become walkable.
    private static void FillHoles(byte[] m, int w, int h, float maxArea, int[] labels, Queue<int> q)
    {
        for (var i = 0; i < m.Length; i++)
            labels[i] = m[i] == 0 ? -1 : 0;
        var id = 0;
        var cells = new List<int>();
        for (var i = 0; i < m.Length; i++)
        {
            if (labels[i] != -1)
                continue;
            id++;
            var count = Flood(labels, w, h, i, -1, id, q);
            if (count >= maxArea)
                continue;
            cells.Clear();
            var edge = false;
            CollectRegion(labels, w, h, i, id, cells, q);
            foreach (var c in cells)
            {
                int x = c % w, y = c / w;
                if (x == 0 || y == 0 || x == w - 1 || y == h - 1) { edge = true; break; }
            }
            if (!edge)
                foreach (var c in cells)
                    m[c] = 1;
        }
    }

    private static void DropSmall(byte[] m, int w, int h, float minArea, int[] labels, Queue<int> q)
    {
        for (var i = 0; i < m.Length; i++)
            labels[i] = m[i] != 0 ? -1 : 0;
        var id = 0;
        var cells = new List<int>();
        for (var i = 0; i < m.Length; i++)
        {
            if (labels[i] != -1)
                continue;
            id++;
            if (Flood(labels, w, h, i, -1, id, q) >= minArea)
                continue;
            cells.Clear();
            CollectRegion(labels, w, h, i, id, cells, q);
            foreach (var c in cells)
                m[c] = 0;
        }
    }

    // Cells of the already labelled region containing seed.
    private static void CollectRegion(int[] labels, int w, int h, int seed, int id, List<int> cells, Queue<int> q)
    {
        var mark = -2 - id;
        labels[seed] = mark;
        q.Enqueue(seed);
        while (q.Count > 0)
        {
            var i = q.Dequeue();
            cells.Add(i);
            int x = i % w, y = i / w;
            if (x > 0 && labels[i - 1] == id) { labels[i - 1] = mark; q.Enqueue(i - 1); }
            if (x < w - 1 && labels[i + 1] == id) { labels[i + 1] = mark; q.Enqueue(i + 1); }
            if (y > 0 && labels[i - w] == id) { labels[i - w] = mark; q.Enqueue(i - w); }
            if (y < h - 1 && labels[i + w] == id) { labels[i + w] = mark; q.Enqueue(i + w); }
        }
    }
}
