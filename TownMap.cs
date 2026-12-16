using System.IO.Compression;
using System.Numerics;
using System.Text;

namespace AreaMap;

/// <summary>Town layout from the town's collision mesh, read at runtime from the player's own disc image (never shipped or saved).</summary>
public sealed class TownMap
{
    /// <summary>Street coverage: white, straight alpha, Width x Height RGBA rows running from Min.Y up to Max.Y.</summary>
    public sealed record FillImage(byte[] Rgba, int Width, int Height, Vector2 Min, Vector2 Max);

    // N: the wall face's normal, which points into the walkable side.
    public readonly record struct Wall(Vector2 A, Vector2 B, Vector2 N);
    public readonly record struct Floor(Vector2 A, Vector2 B, Vector2 C);

    public int Index { get; private set; } = -1;
    // Outline walls and the floor triangles of every collision group, in world units.
    public List<Wall> Walls { get; } = new();
    public List<Floor> Floors { get; } = new();
    // Closed outlines of the walkable streets, in world units, and the area they enclose as an image.
    public PolylineSet Outline { get; } = new();
    public FillImage? Fill { get; set; }
    // Place markers painted on the town's parchment map, in its texture pixels.
    public List<Vector2> Dots { get; } = new();

    public Vector2 ParchmentOffset => ParchmentOffsetFor(Index);

    // The client draws its town arrow 48 texture rows below the transformed position, then -14 (+4 in town 1).
    public static Vector2 ParchmentOffsetFor(int index) => new(0f, index == 0 ? 52f : 34f);
    public string Status { get; private set; } = "";
    // Set when the disc read and the street trace both succeeded.
    public bool Ok { get; private set; }

    // DATA.BIN member offset and decompressed size of town01..05.cmp on the disc the client checks (SHA-256 2343fa1f).
    private static readonly (long Offset, int Size)[] Members =
    {
        (0x292cc000, 3257316), (0x29553000, 2775488), (0x297bb000, 3818184), (0x29a8f800, 2471556), (0x29ccd000, 2422620),
    };

    // HIT group attribute words that hold each town's street outline; the other groups are props, roofs and cliffs.
    private static readonly uint[][] OutlineGroups =
    {
        new[] { 0xE00FEFu, 0xE00FEBu }, new[] { 0xE00FEBu }, new[] { 0xE00FE3u }, new[] { 0xE00FE3u }, new[] { 0xE00FEFu },
    };

    // HIT groups whose flat triangles are tops of props, roofs, pillars and fences, not walkable ground.
    private static readonly uint[][] PropGroups =
    {
        new[] { 0xEA0FE7u }, new[] { 0xE00FEFu, 0xEA0FE7u }, new[] { 0xE00FE7u, 0xE00FECu, 0xE00FEFu }, new[] { 0xE00FE7u, 0xE00FEFu },
        new[] { 0xE00FE7u },
    };

    public static TownMap Build(string isoPath, int index)
    {
        var map = new TownMap { Index = index };
        try
        {
            map.BuildCore(isoPath, index);
        }
        catch (Exception ex)
        {
            map.Walls.Clear();
            map.Floors.Clear();
            map.Outline.Clear();
            map.Fill = null;
            map.Ok = false;
            map.Status = $"town map failed: {ex.Message}";
        }
        return map;
    }

    private void BuildCore(string isoPath, int index)
    {
        if (index is < 0 or > 4)
        {
            Status = $"no map for town index {index}";
            return;
        }
        using var iso = File.OpenRead(isoPath);
        var dataBin = FindFile(iso, "DATA", "DATA.BIN");
        if (dataBin < 0)
        {
            Status = "DATA.BIN not found in the disc image";
            return;
        }
        var (offset, size) = Members[index];
        var name = $"town0{index + 1}.cmp";
        iso.Position = dataBin + offset;
        if (!GzipNameIs(iso, name))
        {
            Status = $"{name} not at the expected place (different disc?)";
            return;
        }
        iso.Position = dataBin + offset;
        var ccs = new byte[size];
        using (var gz = new GZipStream(iso, CompressionMode.Decompress, leaveOpen: true))
        {
            var got = 0;
            while (got < size)
            {
                var n = gz.Read(ccs, got, size - got);
                if (n <= 0)
                    break;
                got += n;
            }
            if (got != size)
            {
                Status = $"{name} ended early";
                return;
            }
        }
        if (!ReadHit(ccs, OutlineGroups[index], PropGroups[index]))
        {
            Status = $"no collision mesh in {name}";
            return;
        }
        ReadDots(ccs, $"TEX_sr{index + 1}map1");
        var traced = TownLayout.Build(this);
        Status = $"town {index + 1}: {Walls.Count} walls, {Floors.Count} floors, {Dots.Count} markers, "
                 + (traced ? $"{Outline.Count} outlines, {Outline.PointCount} points" : "outline from walls");
        Ok = Outline.Count > 0;
    }

    // ISO9660: primary volume descriptor at sector 16, root directory record at +156.
    private static long FindFile(Stream iso, string dirName, string fileName)
    {
        var pvd = new byte[2048];
        iso.Position = 16 * 2048L;
        if (iso.Read(pvd, 0, 2048) != 2048 || pvd[0] != 1 || Encoding.ASCII.GetString(pvd, 1, 5) != "CD001")
            return -1;
        var rootLba = BitConverter.ToUInt32(pvd, 156 + 2);
        var rootLen = BitConverter.ToUInt32(pvd, 156 + 10);
        var dir = FindEntry(iso, rootLba, rootLen, dirName);
        if (dir.Lba == 0)
            return -1;
        var file = FindEntry(iso, dir.Lba, dir.Len, fileName);
        return file.Lba == 0 ? -1 : file.Lba * 2048L;
    }

    private static (uint Lba, uint Len) FindEntry(Stream iso, uint lba, uint len, string name)
    {
        var buf = new byte[Math.Min(len, 1u << 20)];
        iso.Position = lba * 2048L;
        if (iso.Read(buf, 0, buf.Length) != buf.Length)
            return (0, 0);
        var p = 0;
        while (p < buf.Length)
        {
            var recLen = buf[p];
            if (recLen == 0)
            {
                p = (p / 2048 + 1) * 2048;
                continue;
            }
            var nameLen = buf[p + 32];
            var entry = Encoding.ASCII.GetString(buf, p + 33, nameLen);
            var semi = entry.IndexOf(';');
            if (semi >= 0)
                entry = entry[..semi];
            if (string.Equals(entry, name, StringComparison.OrdinalIgnoreCase))
                return (BitConverter.ToUInt32(buf, p + 2), BitConverter.ToUInt32(buf, p + 10));
            p += recLen;
        }
        return (0, 0);
    }

    private static bool GzipNameIs(Stream s, string name)
    {
        var head = new byte[10 + 64];
        if (s.Read(head, 0, head.Length) != head.Length || head[0] != 0x1F || head[1] != 0x8B || (head[3] & 0x08) == 0)
            return false;
        var p = 10;
        if ((head[3] & 0x04) != 0)
            p += 2 + BitConverter.ToUInt16(head, 10);
        var end = Array.IndexOf(head, (byte)0, p);
        return end > p && Encoding.ASCII.GetString(head, p, end - p) == name;
    }

    // CCS block 0xCCCC0B00 (HIT_*): u32 id, u32, u32 groups, u32 total; per group u32 n, u32 attributes, then 2n f32 xyz,
    // read as a triangle list. Walls are the steep triangles of the outline groups, seen from above as their longest edge.
    // Floors are the flat triangles of every group except the prop groups.
    private bool ReadHit(byte[] d, uint[] outline, uint[] props)
    {
        for (var p = 0; p + 8 <= d.Length; p += 4)
        {
            if (d[p + 2] != 0xCC || d[p + 3] != 0xCC || BitConverter.ToUInt16(d, p) != 0x0B00)
                continue;
            var words = BitConverter.ToInt32(d, p + 4);
            var pl = p + 8;
            var end = pl + (long)words * 4;
            if (words < 4 || end > d.Length)
                continue;
            var groups = BitConverter.ToInt32(d, pl + 8);
            var q = pl + 16;
            var seen = new HashSet<(int, int, int, int)>();
            for (var g = 0; g < groups && q + 8 <= end; g++)
            {
                var n = BitConverter.ToInt32(d, q);
                var attr = BitConverter.ToUInt32(d, q + 4);
                q += 8;
                var verts = n * 2;
                if (n < 0 || q + verts * 12L > end)
                    return false;
                var isOutline = Array.IndexOf(outline, attr) >= 0;
                var isProp = Array.IndexOf(props, attr) >= 0;
                for (var k = 0; k + 2 < verts; k += 3)
                {
                    var a = V(d, q + k * 12);
                    var b = V(d, q + (k + 1) * 12);
                    var c = V(d, q + (k + 2) * 12);
                    if (!Sane(a) || !Sane(b) || !Sane(c))
                        continue;
                    var nrm = Vector3.Cross(b - a, c - a);
                    var len = nrm.Length();
                    if (len < 1e-3f)
                        continue;
                    if (MathF.Abs(nrm.Z) / len > 0.7f)
                    {
                        if (!isProp)
                            Floors.Add(new Floor(new Vector2(a.X, a.Y), new Vector2(b.X, b.Y), new Vector2(c.X, c.Y)));
                        continue;
                    }
                    if (!isOutline)
                        continue;
                    var flat = new Vector2(nrm.X, nrm.Y);
                    if (flat.LengthSquared() < 1e-6f)
                        continue;
                    var pa = new Vector2(a.X, a.Y);
                    var pb = new Vector2(b.X, b.Y);
                    var pc = new Vector2(c.X, c.Y);
                    var (s0, s1) = Longest(pa, pb, pc);
                    if (Vector2.DistanceSquared(s0, s1) < 4f)
                        continue;
                    var k0 = ((int)MathF.Round(s0.X), (int)MathF.Round(s0.Y));
                    var k1 = ((int)MathF.Round(s1.X), (int)MathF.Round(s1.Y));
                    var key = k0.CompareTo(k1) < 0 ? (k0.Item1, k0.Item2, k1.Item1, k1.Item2) : (k1.Item1, k1.Item2, k0.Item1, k0.Item2);
                    if (seen.Add(key))
                        Walls.Add(new Wall(s0, s1, Vector2.Normalize(flat)));
                }
                q += verts * 12;
            }
            return Walls.Count > 0;
        }
        return false;
    }

    // Markers are isolated 3x3 pure white squares. Tags are found by scanning: some block lengths do not chain.
    private void ReadDots(byte[] d, string texName)
    {
        var texId = -1;
        for (var p = 0; p + 16 <= d.Length && texId < 0; p += 4)
        {
            if (BitConverter.ToUInt32(d, p) != 0xCCCC0002)
                continue;
            var pl = p + 8;
            var files = BitConverter.ToInt32(d, pl);
            var objs = BitConverter.ToInt32(d, pl + 4);
            var q = pl + 8 + (long)files * 32;
            if (files < 0 || objs < 0 || q + (long)objs * 32 > d.Length)
                continue;
            for (var i = 0; i < objs; i++)
            {
                var o = (int)q + i * 32;
                var end = Array.IndexOf(d, (byte)0, o, 30);
                if (Encoding.ASCII.GetString(d, o, (end < 0 ? o + 30 : end) - o) == texName) { texId = i; break; }
            }
        }
        if (texId < 0)
            return;
        var cluts = new Dictionary<uint, int>();
        var tex = -1;
        for (var p = 0; p + 36 <= d.Length; p += 4)
        {
            var type = BitConverter.ToUInt32(d, p);
            if (type == 0xCCCC0400)
                cluts.TryAdd(BitConverter.ToUInt32(d, p + 8), p + 28);
            else if (type == 0xCCCC0300 && tex < 0 && BitConverter.ToUInt32(d, p + 8) == (uint)texId)
                tex = p + 8;
        }
        if (tex < 0 || !cluts.TryGetValue(BitConverter.ToUInt32(d, tex + 4), out var clut) || d[tex + 13] != 0x13)
            return;
        int w = 1 << d[tex + 16], h = 1 << d[tex + 17];
        var px = tex + 28;
        if (w > 1024 || h > 1024 || px + w * h > d.Length)
            return;
        bool White(int x, int y)
        {
            var c = clut + d[px + (h - 1 - y) * w + x] * 4;
            return c + 2 < d.Length && d[c] == 255 && d[c + 1] == 255 && d[c + 2] == 255;
        }
        for (var y = 1; y + 4 < h; y++)
            for (var x = 1; x + 4 < Math.Min(w, GlyphAreaX); x++)
            {
                var ok = true;
                for (var b = 0; b < 3 && ok; b++)
                    for (var a = 0; a < 3 && ok; a++)
                        ok = White(x + a, y + b);
                for (var k = 0; k < 3 && ok; k++)
                    ok = !White(x + k, y - 1) && !White(x + k, y + 3) && !White(x - 1, y + k) && !White(x + 3, y + k);
                if (ok)
                    Dots.Add(new Vector2(x + 1, y + 1));
            }
    }

    // The parchment ends and the glyph area starts at this texture column; markers are searched left of it.
    private const int GlyphAreaX = 228;

    // Town meshes span a few ten thousand units.
    private static bool Sane(Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z) && MathF.Abs(v.X) < 1e6f && MathF.Abs(v.Y) < 1e6f;

    private static Vector3 V(byte[] d, int o) =>
        new(BitConverter.ToSingle(d, o), BitConverter.ToSingle(d, o + 4), BitConverter.ToSingle(d, o + 8));

    private static (Vector2, Vector2) Longest(Vector2 a, Vector2 b, Vector2 c)
    {
        var ab = Vector2.DistanceSquared(a, b);
        var bc = Vector2.DistanceSquared(b, c);
        var ca = Vector2.DistanceSquared(c, a);
        return ab >= bc && ab >= ca ? (a, b) : bc >= ca ? (b, c) : (c, a);
    }
}
