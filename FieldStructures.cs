namespace AreaMap;

/// <summary>One faint structure sprite of the client's field Default minimap: atlas cell, anchor and map cell.</summary>
public readonly record struct StructureIcon(int CellX, int CellY, int U, int V, int W, int H, int AnchorX, int AnchorY, bool SetB);

/// <summary>Part of a sprite silhouette in texel units (x0..x1, y0..y1 exclusive); Tone 0 shade, 1 body.</summary>
public readonly record struct ShapeRect(byte X0, byte Y0, byte X1, byte Y1, byte Tone);

/// <summary>Reads the field minimap's structure records (F+0x100 set A, F+0x118 set B) and turns their atlas cells into silhouettes.</summary>
public static class FieldStructures
{
    // Record layout from the field planner 0x140FB8670.
    public const int RecordSize = 0x34;
    private const int R_Some = 0x00, R_U = 0x04, R_V = 0x08, R_W = 0x0C, R_H = 0x10, R_AnchorX = 0x14, R_AnchorY = 0x18, R_Kind = 0x1C;
    private const int R_CellX = 0x24, R_CellY = 0x28;
    public const int MaxSprite = 64, Cells = 80, TexSide = 256;
    // Palette alpha is on the PS2 scale (0x80 = opaque).
    private const int OpaqueAlpha = 0x20;

    public enum Parse { Skip, Ok, Bad }

    private static int I32(ReadOnlySpan<byte> b, int o) => BitConverter.ToInt32(b[o..]);

    /// <summary>Set A draws kinds 1-2, set B kinds 3-4; other kinds are skipped as the client does. Bad = a value the client would not draw sanely.</summary>
    public static Parse TryParse(ReadOnlySpan<byte> rec, bool setB, out StructureIcon icon)
    {
        icon = default;
        if (rec.Length < RecordSize)
            return Parse.Bad;
        var kind = BitConverter.ToUInt32(rec[R_Kind..]);
        if (setB ? kind - 3 > 1 : kind - 1 > 1)
            return Parse.Skip;
        // The client panics on a matching record without its sprite.
        if (rec[R_Some] == 0)
            return Parse.Bad;
        int u = I32(rec, R_U), v = I32(rec, R_V), w = I32(rec, R_W), h = I32(rec, R_H), x = I32(rec, R_CellX), y = I32(rec, R_CellY);
        if (w is < 1 or > MaxSprite || h is < 1 or > MaxSprite || u < 0 || v < 0 || u + w > TexSide || v + h > TexSide
            || x is < 0 or >= Cells || y is < 0 or >= Cells)
            return Parse.Bad;
        int ax = I32(rec, R_AnchorX), ay = I32(rec, R_AnchorY);
        if (Math.Abs(ax) > 4 * MaxSprite || Math.Abs(ay) > 4 * MaxSprite)
            return Parse.Bad;
        icon = new StructureIcon(x, y, u, v, w, h, ax, ay, setB);
        return Parse.Ok;
    }

    /// <summary>
    /// Silhouette of atlas cell (u, v, w, h): opaque texels split into a darker and a lighter tone at the cell's mean
    /// luminance, merged into rectangles. The minimap texture holds atlas row v at buffer row 255 - v.
    /// </summary>
    public static void BuildShape(ReadOnlySpan<byte> tex, ReadOnlySpan<uint> pal, int u, int v, int w, int h, List<ShapeRect> rects)
    {
        rects.Clear();
        if (tex.Length < TexSide * TexSide || w is < 1 or > MaxSprite || h is < 1 or > MaxSprite || u < 0 || v < 0
            || u + w > TexSide || v + h > TexSide)
            return;
        Span<byte> tone = stackalloc byte[MaxSprite * MaxSprite];
        Span<float> lum = stackalloc float[MaxSprite * MaxSprite];
        float sum = 0;
        var count = 0;
        for (var y = 0; y < h; y++)
        {
            var row = (TexSide - 1 - (v + y)) * TexSide + u;
            for (var x = 0; x < w; x++)
            {
                var i = y * MaxSprite + x;
                var idx = tex[row + x];
                var c = idx < pal.Length ? pal[idx] : 0u;
                if ((c >> 24) < OpaqueAlpha)
                {
                    tone[i] = 0xFF;
                    continue;
                }
                var l = 0.299f * (c & 0xFF) + 0.587f * ((c >> 8) & 0xFF) + 0.114f * ((c >> 16) & 0xFF);
                lum[i] = l;
                sum += l;
                count++;
            }
        }
        if (count == 0)
            return;
        var mean = sum / count;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var i = y * MaxSprite + x;
                if (tone[i] != 0xFF)
                    tone[i] = lum[i] < mean ? (byte)0 : (byte)1;
            }

        // Runs per row; a run identical to an open rectangle's span and tone extends it downward.
        Span<int> open = stackalloc int[MaxSprite];
        var openCount = 0;
        Span<int> next = stackalloc int[MaxSprite];
        for (var y = 0; y <= h; y++)
        {
            var nextCount = 0;
            var x = 0;
            while (y < h && x < w)
            {
                var t = tone[y * MaxSprite + x];
                if (t == 0xFF)
                {
                    x++;
                    continue;
                }
                var x0 = x;
                while (x < w && tone[y * MaxSprite + x] == t)
                    x++;
                var found = -1;
                for (var k = 0; k < openCount; k++)
                {
                    var r = rects[open[k]];
                    if (r.X0 == x0 && r.X1 == x && r.Tone == t)
                    {
                        found = open[k];
                        break;
                    }
                }
                if (found >= 0)
                {
                    var r = rects[found];
                    rects[found] = r with { Y1 = (byte)(y + 1) };
                    next[nextCount++] = found;
                }
                else
                {
                    rects.Add(new ShapeRect((byte)x0, (byte)y, (byte)x, (byte)(y + 1), t));
                    next[nextCount++] = rects.Count - 1;
                }
            }
            next[..nextCount].CopyTo(open);
            openCount = nextCount;
        }
    }
}
