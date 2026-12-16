using System.Numerics;

namespace AreaMap;

// The client draws every ordinary chest kind with one dot; only green and key chests are tinted.
public enum IconKind { Chest, GreenChest, KeyChest, Portal, StairsUp, StairsDown, Spring, Landmark, Lake }

/// <summary>Drawing surface for the icons, so the same code renders in game and in the offline sheet.</summary>
public interface ICanvas
{
    void Tri(Vector2 a, Vector2 b, Vector2 c, Vector4 col);
    void Rect(Vector2 min, Vector2 max, Vector4 col, float rounding);
    void Line(Vector2 a, Vector2 b, Vector4 col, float thickness);
    // At most 1024 points. Polygon fills a convex outline in either winding; Polyline is butt-ended with mitered corners.
    void Polygon(ReadOnlySpan<Vector2> pts, Vector4 col);
    void Polyline(ReadOnlySpan<Vector2> pts, Vector4 col, float thickness, bool closed);
    // Size 0 is the font's current size; otherwise a pixel size.
    void Text(Vector2 pos, Vector4 col, string text, bool display, float size = 0f);
    Vector2 TextSize(string text, bool display, float size = 0f);
}

/// <summary>Map glyphs designed from the client's minimap: its meanings, shapes and in-game colours, redrawn sharp with an ink outline.</summary>
public static class Icons
{
    public static ICanvas Canvas = null!;
    internal static ArtIcons? Art;
    public static bool ArtStyle;

    /// <summary>Discs, rings and arcs as one triangle per segment, and the swirl as single lines.</summary>
    private const int MaxSeg = 64;

    private static Vector4 Hex(uint rgb) =>
        new(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f);

    private static readonly Vector4 Ink = Hex(0x120C04);
    private static readonly Vector4 White = Hex(0xFFFFFF);
    private static readonly Vector4 Cream = Hex(0xF6EED2);
    private static readonly Vector4 Sand = Hex(0xCCBD7D);
    private static readonly Vector4 SandDark = Hex(0x836F37);
    private static readonly Vector4 Flame = Hex(0xFF8D8D);
    private static readonly Vector4 Red = Hex(0xFE3838);
    private static readonly Vector4 RedDark = Hex(0xB0141A);
    private static readonly Vector4 MarkerRed = Hex(0xFF0000);
    private static readonly Vector4 GreenTop = Hex(0x6CF06C);
    private static readonly Vector4 GreenBottom = Hex(0x1E9E28);
    private static readonly Vector4 KeyTop = Hex(0xFF6A5A);
    private static readonly Vector4 KeyBottom = Hex(0xC01E18);
    private static readonly Vector4 BlueTop = Hex(0x4A6BFF);
    private static readonly Vector4 BlueBottom = Hex(0x0A18C8);
    private static readonly Vector4 Gold = Hex(0xF7F700);
    private static readonly Vector4 GoldRim = Hex(0xC8B200);
    private static readonly Vector4 GoldDeep = Hex(0x8C7A00);
    private static readonly Vector4 Rose = Hex(0xA3546A);
    private static readonly Vector4 SpringGold = Hex(0xAB914A);
    private static readonly Vector4 SpringCyan = Hex(0x14BCBA);
    private static readonly Vector4 SpringPink = Hex(0xF764E8);
    private static readonly Vector4 SpringYellow = Hex(0xFFDE00);

    private static Vector4 A(Vector4 c, float a) => c with { W = c.W * a };

    // Storage portrait hair spikes (tip, base, base) relative to the hair centre, in icon radii.
    private static readonly (Vector2 Tip, Vector2 A, Vector2 B)[] HairSpikes =
    {
        (new(-0.95f, 0.05f), new(-0.45f, -0.3f), new(-0.35f, 0.12f)),
        (new(-0.4f, -0.92f), new(-0.4f, -0.3f), new(0.05f, -0.5f)),
        (new(0.45f, -0.9f), new(0.0f, -0.5f), new(0.45f, -0.3f)),
        (new(0.98f, -0.2f), new(0.4f, -0.4f), new(0.5f, 0.1f)),
    };

    private static void Tri(Vector2 a, Vector2 b, Vector2 c, Vector4 col) => Canvas.Tri(a, b, c, col);
    private static void Box(Vector2 min, Vector2 max, Vector4 col, float r = 0f) => Canvas.Rect(min, max, col, r);

    private static void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Vector4 col)
    {
        Tri(a, b, c, col);
        Tri(a, c, d, col);
    }

    public static void Circle(Vector2 c, float r, Vector4 col, int seg = 20) => Ellipse(c, r, r, col, seg);

    public static void Ellipse(Vector2 c, float rx, float ry, Vector4 col, int seg = 24)
    {
        if (seg > MaxSeg)
        {
            EllipseTris(c, rx, ry, col, seg);
            return;
        }
        Span<Vector2> p = stackalloc Vector2[seg];
        for (var i = 0; i < seg; i++)
        {
            var t = i * MathF.Tau / seg;
            p[i] = c + new Vector2(MathF.Cos(t) * rx, MathF.Sin(t) * ry);
        }
        Canvas.Polygon(p, col);
    }

    // Stroke at the mid radius; thickness times cos(half step) puts the mitered corners exactly on r0 and r1.
    public static void Ring(Vector2 c, float r0, float r1, Vector4 col, int seg = 24)
    {
        if (seg > MaxSeg)
        {
            RingTris(c, r0, r1, col, seg);
            return;
        }
        Span<Vector2> p = stackalloc Vector2[seg];
        var rm = (r0 + r1) * 0.5f;
        for (var i = 0; i < seg; i++)
        {
            var t = i * MathF.Tau / seg;
            p[i] = c + new Vector2(MathF.Cos(t), MathF.Sin(t)) * rm;
        }
        Canvas.Polyline(p, col, (r1 - r0) * MathF.Cos(MathF.PI / seg), true);
    }

    private static void Arc(Vector2 c, float r0, float r1, float from, float to, Vector4 col, int seg = 8)
    {
        if (seg >= MaxSeg)
        {
            ArcTris(c, r0, r1, from, to, col, seg);
            return;
        }
        Span<Vector2> p = stackalloc Vector2[seg + 1];
        var rm = (r0 + r1) * 0.5f;
        for (var i = 0; i <= seg; i++)
        {
            var t = from + (to - from) * i / seg;
            p[i] = c + new Vector2(MathF.Cos(t), MathF.Sin(t)) * rm;
        }
        Canvas.Polyline(p, col, (r1 - r0) * MathF.Cos(MathF.Abs(to - from) / (2f * seg)), false);
    }

    private static void EllipseTris(Vector2 c, float rx, float ry, Vector4 col, int seg)
    {
        var prev = c + new Vector2(rx, 0);
        for (var i = 1; i <= seg; i++)
        {
            var t = i * MathF.Tau / seg;
            var q = c + new Vector2(MathF.Cos(t) * rx, MathF.Sin(t) * ry);
            Tri(c, prev, q, col);
            prev = q;
        }
    }

    private static void RingTris(Vector2 c, float r0, float r1, Vector4 col, int seg)
    {
        for (var i = 0; i < seg; i++)
        {
            float t0 = i * MathF.Tau / seg, t1 = (i + 1) * MathF.Tau / seg;
            var d0 = new Vector2(MathF.Cos(t0), MathF.Sin(t0));
            var d1 = new Vector2(MathF.Cos(t1), MathF.Sin(t1));
            Quad(c + d0 * r0, c + d0 * r1, c + d1 * r1, c + d1 * r0, col);
        }
    }

    private static void ArcTris(Vector2 c, float r0, float r1, float from, float to, Vector4 col, int seg)
    {
        for (var i = 0; i < seg; i++)
        {
            float t0 = from + (to - from) * i / seg, t1 = from + (to - from) * (i + 1) / seg;
            var d0 = new Vector2(MathF.Cos(t0), MathF.Sin(t0));
            var d1 = new Vector2(MathF.Cos(t1), MathF.Sin(t1));
            Quad(c + d0 * r0, c + d0 * r1, c + d1 * r1, c + d1 * r0, col);
        }
    }

    /// <summary>Text with the client's white-on-ink outline, centred.</summary>
    public static void OutlinedText(Vector2 centre, string text, Vector4 fill, float alpha, bool display = false)
    {
        var size = Canvas.TextSize(text, display);
        var p = centre - size / 2f;
        var ink = A(Ink, alpha);
        for (var dy = -1; dy <= 1; dy++)
            for (var dx = -1; dx <= 1; dx++)
                if (dx != 0 || dy != 0)
                    Canvas.Text(p + new Vector2(dx, dy), ink, text, display);
        Canvas.Text(p, A(fill, alpha), text, display);
    }

    /// <summary>Soft dark disc that lifts an icon off the terrain lines and the scene behind.</summary>
    public static void Halo(Vector2 c, float radius, float alpha)
    {
        Circle(c, radius, A(Ink, alpha * 0.22f), 24);
        Circle(c, radius * 0.78f, A(Ink, alpha * 0.25f), 24);
    }

    /// <summary>Treasure chest in the client's chest colour, gold straps and clasp, domed lid.</summary>
    private static void Chest(Vector2 p, float r, Vector4 lid, Vector4 body, float alpha)
    {
        var ink = A(Ink, alpha);
        var o = MathF.Max(1.5f, r * 0.13f);
        var w = r * 0.95f;
        var top = p.Y - r * 0.45f;
        var seam = p.Y - r * 0.02f;
        var bot = p.Y + r * 0.62f;
        var dome = r * 0.3f;
        Halo(p, r * 1.5f, alpha);
        Ellipse(new Vector2(p.X, top), w + o, dome + o, ink, 20);
        Box(new Vector2(p.X - w - o, top), new Vector2(p.X + w + o, bot + o), ink, r * 0.12f);
        Ellipse(new Vector2(p.X, top), w, dome, A(lid, alpha), 20);
        Box(new Vector2(p.X - w, top), new Vector2(p.X + w, seam), A(lid, alpha));
        Box(new Vector2(p.X - w, seam), new Vector2(p.X + w, bot), A(body, alpha), r * 0.08f);
        Ellipse(new Vector2(p.X - w * 0.25f, top - dome * 0.35f), w * 0.45f, dome * 0.3f, A(White, alpha * 0.45f), 12);
        var strap = r * 0.16f;
        for (var k = 0; k < 2; k++)
        {
            var x = p.X + w * (k == 0 ? -0.58f : 0.58f);
            Box(new Vector2(x - strap / 2f, top - dome * 0.8f), new Vector2(x + strap / 2f, bot), A(Gold, alpha));
            Box(new Vector2(x + strap * 0.1f, top - dome * 0.8f), new Vector2(x + strap / 2f, bot), A(GoldDeep, alpha));
        }
        Box(new Vector2(p.X - w, seam - r * 0.05f), new Vector2(p.X + w, seam + r * 0.07f), ink);
        var cw = r * 0.24f;
        Box(new Vector2(p.X - cw - 1f, seam - r * 0.18f - 1f), new Vector2(p.X + cw + 1f, seam + r * 0.3f + 1f), ink, r * 0.05f);
        Box(new Vector2(p.X - cw, seam - r * 0.18f), new Vector2(p.X + cw, seam + r * 0.3f), A(Gold, alpha), r * 0.04f);
        Box(new Vector2(p.X - cw * 0.3f, seam), new Vector2(p.X + cw * 0.3f, seam + r * 0.18f), ink);
    }

    /// <summary>Swallowtail pointer: cream in dungeons, white with a red tip in fields.</summary>
    public static void PlayerArrow(Vector2 c, Vector2 dir, float r, bool field, float alpha, double time)
    {
        if (dir.LengthSquared() < 1e-6f)
            dir = new Vector2(0, -1);
        dir = Vector2.Normalize(dir);
        var s = new Vector2(-dir.Y, dir.X);
        Vector2 P(float fwd, float side) => c + dir * (fwd * r) + s * (side * r);

        var tip = P(1.05f, 0f);
        var wingL = P(-0.55f, 0.72f);
        var wingR = P(-0.55f, -0.72f);
        var notch = P(-0.18f, 0f);

        var o = MathF.Max(1.5f, r * 0.14f) / r;
        Tri(P(1.05f + o * 1.6f, 0f), P(-0.55f - o, 0.72f + o * 1.4f), P(-0.18f - o * 1.2f, 0f), A(Ink, alpha));
        Tri(P(1.05f + o * 1.6f, 0f), P(-0.18f - o * 1.2f, 0f), P(-0.55f - o, -0.72f - o * 1.4f), A(Ink, alpha));

        var body = field ? White : Cream;
        var shade = field ? Hex(0xE6D8D8) : Sand;
        Tri(tip, wingL, notch, A(body, alpha));
        Tri(tip, notch, wingR, A(shade, alpha));
        var tipCol = field ? Red : SandDark;
        var tipDark = field ? RedDark : Hex(0x5E4E24);
        Tri(tip, P(0.42f, 0.3f), P(0.5f, 0f), A(tipCol, alpha));
        Tri(tip, P(0.5f, 0f), P(0.42f, -0.3f), A(tipDark, alpha));
    }

    /// <summary>Another player: slot 0/1 in the game's party colours, -1 in its blue for other players.</summary>
    public static void MateArrow(Vector2 c, Vector2 dir, float r, int slot, float alpha)
    {
        if (dir.LengthSquared() < 1e-6f)
            dir = new Vector2(0, -1);
        dir = Vector2.Normalize(dir);
        var s = new Vector2(-dir.Y, dir.X);
        Vector2 P(float fwd, float side) => c + dir * (fwd * r) + s * (side * r);
        var col = slot switch { 0 => Hex(0x60A0FF), 1 => Hex(0x90FF90), _ when slot > 1 => Hex(0x60A0FF), _ => Hex(0x3848E8) };
        var dark = col * new Vector4(0.62f, 0.62f, 0.62f, 1f);
        var o = MathF.Max(1.5f, r * 0.16f) / r;
        Tri(P(1.0f + o * 1.6f, 0f), P(-0.6f - o, 0.7f + o * 1.4f), P(-0.2f - o * 1.2f, 0f), A(Ink, alpha));
        Tri(P(1.0f + o * 1.6f, 0f), P(-0.2f - o * 1.2f, 0f), P(-0.6f - o, -0.7f - o * 1.4f), A(Ink, alpha));
        Tri(P(1.0f, 0f), P(-0.6f, 0.7f), P(-0.2f, 0f), A(col, alpha));
        Tri(P(1.0f, 0f), P(-0.2f, 0f), P(-0.6f, -0.7f), A(dark, alpha));
    }

    private static void Stroke(Vector2 a, Vector2 b, float w, Vector4 fill, Vector4 ink, float o)
    {
        Canvas.Line(a, b, ink, w + o * 2f);
        Canvas.Line(a, b, fill, w);
    }

    /// <summary>Town place marker; glyph is the client's ICONPOS row (0 weapon shop, 1 storage, 2 item shop, 3 magic shop, 4 scroll,
    /// 5 Chaos Gate, 6..8 red, green and purple flags).</summary>
    public static void TownGlyph(Vector2 p, int glyph, float r, float alpha)
    {
        if (ArtStyle && Art != null && Art.DrawTown(p, glyph, r, alpha))
            return;
        var ink = A(Ink, alpha);
        var o = MathF.Max(1.2f, r * 0.12f);
        Halo(p, r * 1.55f, alpha);
        switch (glyph)
        {
            case 0:
            {
                var steel = A(Hex(0xE4EEF4), alpha);
                var hilt = A(Gold, alpha);
                for (var k = 0; k < 2; k++)
                {
                    var sx = k == 0 ? -1f : 1f;
                    var tip = p + new Vector2(-sx * r * 0.85f, -r * 0.85f);
                    var guard = p + new Vector2(sx * r * 0.45f, r * 0.45f);
                    var pommel = p + new Vector2(sx * r * 0.85f, r * 0.85f);
                    Stroke(tip, guard, r * 0.26f, steel, ink, o);
                    var g = Vector2.Normalize(new Vector2(sx, -1f)) * r * 0.32f;
                    Stroke(guard - g, guard + g, r * 0.16f, hilt, ink, o);
                    Stroke(guard, pommel, r * 0.16f, A(Hex(0x7A4A20), alpha), ink, o);
                }
                break;
            }
            case 1:
            {
                var head = p + new Vector2(-r * 0.14f, r * 0.14f);
                var hair = p + new Vector2(r * 0.22f, -r * 0.3f);
                var skin = A(Hex(0xEDBE8E), alpha);
                var red = A(Hex(0xD8361C), alpha);
                Box(new Vector2(p.X - r * 0.05f - o, p.Y + r * 0.55f), new Vector2(p.X + r * 0.3f + o, p.Y + r * 0.98f + o), ink);
                Circle(head, r * 0.64f + o, ink, 20);
                Circle(hair, r * 0.5f + o, ink, 20);
                foreach (var (st, ss, sz) in HairSpikes)
                {
                    Vector2 tip = hair + st * r, sa = hair + ss * r, sb = hair + sz * r;
                    var c = (tip + sa + sb) / 3f;
                    Tri(tip + Vector2.Normalize(tip - c) * o * 1.5f, sa + Vector2.Normalize(sa - c) * o, sb + Vector2.Normalize(sb - c) * o, ink);
                }
                Box(new Vector2(p.X - r * 0.05f, p.Y + r * 0.55f), new Vector2(p.X + r * 0.3f, p.Y + r * 0.98f), A(Hex(0xC8905C), alpha));
                Circle(head, r * 0.64f, skin, 20);
                Circle(head + new Vector2(r * 0.4f, r * 0.12f), r * 0.28f, A(Hex(0x8A4E24), alpha), 12);
                Circle(hair, r * 0.5f, red, 20);
                foreach (var (st, ss, sz) in HairSpikes)
                    Tri(hair + st * r, hair + ss * r, hair + sz * r, red);
                Arc(hair, r * 0.28f, r * 0.42f, MathF.PI * 1.15f, MathF.PI * 1.75f, A(Hex(0xF2884A), alpha), 8);
                Box(new Vector2(head.X - r * 0.4f, head.Y - r * 0.04f), new Vector2(head.X - r * 0.31f, head.Y + r * 0.16f), ink);
                break;
            }
            case 2:
            {
                var c = p + new Vector2(0, r * 0.25f);
                Circle(c, r * 0.68f + o, ink, 22);
                Box(new Vector2(p.X - r * 0.26f - o, p.Y - r * 0.85f - o), new Vector2(p.X + r * 0.26f + o, p.Y - r * 0.2f), ink);
                Circle(c, r * 0.68f, A(Hex(0x2EB84A), alpha), 22);
                Box(new Vector2(p.X - r * 0.22f, p.Y - r * 0.6f), new Vector2(p.X + r * 0.22f, p.Y - r * 0.2f), A(Hex(0xBFE8C8), alpha));
                Box(new Vector2(p.X - r * 0.26f, p.Y - r * 0.85f), new Vector2(p.X + r * 0.26f, p.Y - r * 0.6f), A(Hex(0x8A5A2A), alpha));
                Box(new Vector2(c.X - r * 0.08f, c.Y - r * 0.32f), new Vector2(c.X + r * 0.08f, c.Y + r * 0.32f), A(White, alpha));
                Box(new Vector2(c.X - r * 0.32f, c.Y - r * 0.08f), new Vector2(c.X + r * 0.32f, c.Y + r * 0.08f), A(White, alpha));
                Ellipse(c + new Vector2(-r * 0.32f, -r * 0.3f), r * 0.14f, r * 0.09f, A(White, alpha * 0.6f), 10);
                break;
            }
            case 3:
            {
                var head = p + new Vector2(r * 0.18f, -r * 0.2f);
                var foot = p + new Vector2(-r * 0.95f, r * 0.95f);
                var neck = head + new Vector2(-r * 0.5f, r * 0.5f);
                Stroke(foot, neck, r * 0.26f, A(Hex(0x7A4520), alpha), ink, o);
                Circle(head, r * 0.74f + o, ink, 24);
                Circle(head, r * 0.74f, A(Hex(0x8A4E22), alpha), 24);
                Span<Vector2> spiral = stackalloc Vector2[31];
                spiral[0] = head;
                for (var i = 1; i <= 30; i++)
                {
                    var th = i * 0.42f;
                    var rr = r * 0.06f + r * 0.6f * th / (30 * 0.42f);
                    spiral[i] = head + new Vector2(MathF.Cos(th + 2.4f), MathF.Sin(th + 2.4f)) * rr;
                }
                var swirl = A(Hex(0x3E1C08), alpha);
                var swirlW = MathF.Max(1f, r * 0.11f);
                Canvas.Polyline(spiral, swirl, swirlW, false);
                Arc(head, r * 0.5f, r * 0.64f, MathF.PI * 1.05f, MathF.PI * 1.6f, A(Hex(0xD9893A), alpha), 10);
                var band = Vector2.Lerp(foot, neck, 0.62f);
                var d = Vector2.Normalize(neck - foot) * r * 0.16f;
                Stroke(band - d, band + d, r * 0.36f, A(Hex(0xA8D4F8), alpha), ink, o);
                Canvas.Line(band - d * 0.6f + new Vector2(-d.Y, d.X) * 0.9f, band + d * 0.6f + new Vector2(-d.Y, d.X) * 0.9f, A(White, alpha * 0.8f), MathF.Max(1f, r * 0.06f));
                break;
            }
            case 4:
            {
                var min = p - new Vector2(r * 0.62f, r * 0.75f);
                var max = p + new Vector2(r * 0.62f, r * 0.75f);
                Box(min - new Vector2(o), max + new Vector2(o), ink);
                Box(min, max, A(Cream, alpha));
                Ellipse(new Vector2(p.X, min.Y), r * 0.78f + o, r * 0.17f + o, ink, 16);
                Ellipse(new Vector2(p.X, min.Y), r * 0.78f, r * 0.17f, A(Sand, alpha), 16);
                Ellipse(new Vector2(p.X, max.Y), r * 0.78f + o, r * 0.17f + o, ink, 16);
                Ellipse(new Vector2(p.X, max.Y), r * 0.78f, r * 0.17f, A(Sand, alpha), 16);
                for (var i = 0; i < 3; i++)
                {
                    var y = p.Y - r * 0.3f + i * r * 0.3f;
                    Box(new Vector2(p.X - r * 0.4f, y - r * 0.04f), new Vector2(p.X + r * (i == 2 ? 0.1f : 0.4f), y + r * 0.04f), A(Hex(0x9A3A2A), alpha));
                }
                break;
            }
            case 5:
            {
                // Chaos Gate: gold ring with a glowing core, studded like the gate in town.
                for (var k = 0; k < 4; k++)
                {
                    var u = new Vector2(MathF.Cos(k * MathF.PI / 2f), MathF.Sin(k * MathF.PI / 2f));
                    var n = new Vector2(-u.Y, u.X);
                    Tri(p + u * r * 1.18f, p + u * r * 0.8f + n * r * 0.22f, p + u * r * 0.8f - n * r * 0.22f, ink);
                    Tri(p + u * r * 1.08f, p + u * r * 0.82f + n * r * 0.15f, p + u * r * 0.82f - n * r * 0.15f, A(Gold, alpha));
                }
                Circle(p, r * 0.95f + o, ink, 28);
                Ring(p, r * 0.62f, r * 0.95f, A(GoldRim, alpha), 28);
                Ring(p, r * 0.68f, r * 0.86f, A(Gold, alpha), 28);
                Circle(p, r * 0.62f, A(Hex(0x7FB8E8), alpha), 24);
                Circle(p, r * 0.44f, A(Hex(0xC4E8FF), alpha), 20);
                Circle(p, r * 0.22f, A(White, alpha), 14);
                Arc(p, r * 0.72f, r * 0.82f, MathF.PI * 1.1f, MathF.PI * 1.45f, A(White, alpha * 0.8f));
                break;
            }
            default:
            {
                var col = glyph switch { 6 => Hex(0xE8402A), 7 => Hex(0x34D058), _ => Hex(0xA04CE0) };
                var dark = col * new Vector4(0.6f, 0.6f, 0.6f, 1f);
                var top = p + new Vector2(-r * 0.5f, -r * 0.9f);
                var foot = p + new Vector2(-r * 0.5f, r * 0.95f);
                var a0 = top + new Vector2(0, r * 0.05f);
                var a1 = top + new Vector2(r * 1.2f, r * 0.15f);
                var b1 = top + new Vector2(r * 1.1f, r * 0.85f);
                var b0 = top + new Vector2(0, r * 0.95f);
                var mid0 = top + new Vector2(r * 0.6f, r * 0.0f);
                var mid1 = top + new Vector2(r * 0.6f, r * 0.95f);
                Quad(a0 + new Vector2(-o, -o), a1 + new Vector2(o, -o), b1 + new Vector2(o, o), b0 + new Vector2(-o, o), ink);
                Quad(a0, mid0, mid1, b0, A(col, alpha));
                Quad(mid0, a1, b1, mid1, A(dark, alpha));
                Stroke(top, foot, r * 0.14f, A(Hex(0xD8C08A), alpha), ink, o);
                Circle(top, r * 0.12f + o * 0.5f, A(Gold, alpha), 10);
                break;
            }
        }
    }

    public static bool StairWords = true;
    public static bool NewStyle;

    // Word to the right of a stairs picture, outlined so it reads on any floor.
    private static void ArtStairWord(Vector2 p, string label, float r, float alpha)
    {
        var px = MathF.Min(Canvas.TextSize(label, true).Y, MathF.Max(6f, r * 1.35f));
        var size = Canvas.TextSize(label, true, px);
        var at = new Vector2(p.X + r * 1.4f, p.Y - size.Y / 2f);
        var ink = A(Ink, alpha);
        for (var dy = -1; dy <= 1; dy++)
            for (var dx = -1; dx <= 1; dx++)
                if (dx != 0 || dy != 0)
                    Canvas.Text(at + new Vector2(dx, dy), ink, label, true, px);
        Canvas.Text(at, A(White, alpha), label, true, px);
    }

    public static void Draw(Vector2 p, IconKind kind, float r, bool field, float alpha, double time)
    {
        if (ArtStyle && Art != null && Art.Draw(p, kind, r, alpha, time))
        {
            if (StairWords && kind is IconKind.StairsUp or IconKind.StairsDown)
                ArtStairWord(p, kind == IconKind.StairsUp ? "UP" : "DOWN", r, alpha);
            return;
        }
        if (NewStyle && DrawNew(p, kind, r, alpha, time))
            return;
        var ink = A(Ink, alpha);
        switch (kind)
        {
            // The client marks chests blue and portals yellow.
            case IconKind.Chest:
                Chest(p, r, BlueTop, BlueBottom, alpha);
                break;
            case IconKind.GreenChest:
                Chest(p, r, GreenTop, GreenBottom, alpha);
                break;
            case IconKind.KeyChest:
                Chest(p, r, KeyTop, KeyBottom, alpha);
                break;

            case IconKind.Portal:
            {
                // Magic Portal: gold ring around a swirling rose core, slow spin and the client's blink.
                var blink = 0.8f + 0.2f * MathF.Sin((float)time * MathF.PI);
                var spin = (float)time * 1.6f;
                Halo(p, r * 1.6f, alpha);
                Circle(p, r * 1.12f, ink, 28);
                Ring(p, r * 0.72f, r, A(GoldRim, alpha), 28);
                Ring(p, r * 0.76f, r * 0.92f, A(Gold, alpha * blink), 28);
                Arc(p, r * 0.8f, r * 0.9f, MathF.PI * 1.1f, MathF.PI * 1.5f, A(White, alpha * 0.8f));
                Circle(p, r * 0.72f, A(Hex(0x2A0E22), alpha), 24);
                for (var k = 0; k < 3; k++)
                {
                    var a0 = spin + k * MathF.Tau / 3f;
                    Arc(p, r * 0.22f, r * 0.6f, a0, a0 + 1.1f, A(Rose, alpha * 0.9f), 6);
                    Arc(p, r * 0.3f, r * 0.42f, a0 + 0.2f, a0 + 0.9f, A(Hex(0xF2A0C0), alpha * 0.9f), 5);
                }
                Circle(p, r * 0.2f, A(Hex(0xFFD8EC), alpha * blink), 12);
                break;
            }

            case IconKind.StairsUp:
            case IconKind.StairsDown:
            {
                // Stairs: the client's word and sand arrow, set on a dark tag so it reads on any background.
                var up = kind == IconKind.StairsUp;
                var label = up ? "UP" : "DOWN";
                // The word follows the icon size, so a small minimap tag stays in proportion; never above the font's own size.
                var full = Canvas.TextSize(label, true).Y;
                var px = MathF.Min(full, MathF.Max(6f, r * 1.35f));
                var size = Canvas.TextSize(label, true, px);
                var aw = r * 0.62f;
                var gap = r * 0.3f;
                var padX = r * 0.45f;
                var h = MathF.Max(size.Y, r * 1.3f) + r * 0.35f;
                var words = StairWords;
                var wTot = words ? padX * 2 + aw * 2 + gap + size.X : padX * 2 + aw * 2;
                var min = new Vector2(p.X - wTot / 2f, p.Y - h / 2f);
                var max = new Vector2(p.X + wTot / 2f, p.Y + h / 2f);
                Box(min - new Vector2(1.5f) + new Vector2(1.2f), max + new Vector2(1.5f) + new Vector2(1.2f), A(Ink, alpha * 0.35f), h * 0.3f);
                Box(min - new Vector2(1.5f), max + new Vector2(1.5f), A(Sand, alpha * 0.9f), h * 0.3f);
                Box(min, max, A(Hex(0x1A140A), alpha * 0.88f), h * 0.28f);
                var ac = new Vector2(min.X + padX + aw, p.Y);
                var d = up ? -1f : 1f;
                var ah = r * 0.5f;
                Tri(ac + new Vector2(0, d * ah * 1.05f), ac + new Vector2(-aw, d * ah * 0.05f), ac + new Vector2(aw, d * ah * 0.05f), A(Sand, alpha));
                Box(new Vector2(ac.X - aw * 0.36f, up ? ac.Y : ac.Y - ah * 0.95f), new Vector2(ac.X + aw * 0.36f, up ? ac.Y + ah * 0.95f : ac.Y + ah * 0.06f), A(Sand, alpha));
                if (words)
                    Canvas.Text(new Vector2(ac.X + aw + gap, p.Y - size.Y / 2f), A(White, alpha), label, true, px);
                break;
            }

            case IconKind.Spring:
            case IconKind.Lake:
            {
                // Spring of Myst: the squat onion spirit, wider than tall, curled tip, wide pink lip.
                var body = field ? SpringCyan : SpringGold;
                var fleck = field ? Hex(0x0B6E6C) : SpringCyan;
                var bob = MathF.Sin((float)time * 2.5f) * r * 0.06f;
                var c = p + new Vector2(0, r * 0.25f + bob);
                var o = MathF.Max(1.5f, r * 0.14f);
                Halo(p, r * 1.6f, alpha);
                Ellipse(c, r * 1.05f + o, r * 0.72f + o, ink);
                Tri(c + new Vector2(-r * 0.55f - o, -r * 0.35f), c + new Vector2(r * 0.15f, -r * 1.45f - o * 1.3f), c + new Vector2(r * 0.55f + o, -r * 0.35f), ink);
                Ellipse(c, r * 1.05f, r * 0.72f, A(body, alpha));
                Tri(c + new Vector2(-r * 0.5f, -r * 0.4f), c + new Vector2(r * 0.15f, -r * 1.45f), c + new Vector2(r * 0.5f, -r * 0.4f), A(body, alpha));
                Tri(c + new Vector2(r * 0.15f, -r * 1.45f), c + new Vector2(r * 0.42f, -r * 1.2f), c + new Vector2(r * 0.25f, -r * 1.05f), A(body, alpha));
                Circle(c + new Vector2(-r * 0.7f, -r * 0.1f), r * 0.1f, A(fleck, alpha));
                Circle(c + new Vector2(r * 0.72f, -r * 0.18f), r * 0.1f, A(SpringYellow, alpha));
                Circle(c + new Vector2(-r * 0.05f, -r * 0.75f), r * 0.09f, A(SpringYellow, alpha));
                Circle(c + new Vector2(r * 0.12f, -r * 0.5f), r * 0.08f, A(fleck, alpha));
                Box(c + new Vector2(-r * 0.42f, -r * 0.2f), c + new Vector2(-r * 0.16f, -r * 0.06f), ink);
                Box(c + new Vector2(r * 0.16f, -r * 0.2f), c + new Vector2(r * 0.42f, -r * 0.06f), ink);
                Box(c + new Vector2(-r * 0.78f - o * 0.6f, r * 0.12f - o * 0.6f), c + new Vector2(r * 0.78f + o * 0.6f, r * 0.55f + o * 0.6f), ink, r * 0.2f);
                Box(c + new Vector2(-r * 0.78f, r * 0.12f), c + new Vector2(r * 0.78f, r * 0.55f), A(SpringPink, alpha), r * 0.15f);
                Box(c + new Vector2(-r * 0.6f, r * 0.31f), c + new Vector2(r * 0.6f, r * 0.36f), A(Hex(0x9C2E8E), alpha));
                break;
            }

            case IconKind.Landmark:
            {
                // Dungeon entrance: arched gateway with amber-lit pillar feet, the red marker diving into the doorway.
                var R = r * 1.6f;
                var o = MathF.Max(1.5f, R * 0.11f);
                var glow = 0.75f + 0.25f * MathF.Sin((float)time * 2.4f);
                var pillar = Hex(0x5A3418);
                var pillarLit = Hex(0x8A5426);
                var amber = Hex(0xFFB020);
                var ember = Hex(0xE06A10);
                var door = Hex(0x0E0804);

                Halo(p + new Vector2(0, R * 0.05f), R * 1.15f, alpha);

                var top = p.Y - R * 0.55f;
                var bot = p.Y + R * 0.75f;
                var halfTop = R * 0.62f;
                var halfBot = R * 0.85f;
                var archC = new Vector2(p.X, top + halfTop * 0.2f);
                // Outline, then pillars, then doorway.
                Circle(archC, halfTop + o, ink, 20);
                Quad(new Vector2(p.X - halfTop - o, archC.Y), new Vector2(p.X + halfTop + o, archC.Y),
                    new Vector2(p.X + halfBot + o, bot + o), new Vector2(p.X - halfBot - o, bot + o), ink);
                Circle(archC, halfTop, A(pillar, alpha), 20);
                Quad(new Vector2(p.X - halfTop, archC.Y), new Vector2(p.X + halfTop, archC.Y),
                    new Vector2(p.X + halfBot, bot), new Vector2(p.X - halfBot, bot), A(pillar, alpha));
                Quad(new Vector2(p.X - halfTop, archC.Y), new Vector2(p.X - halfTop * 0.62f, archC.Y),
                    new Vector2(p.X - halfBot * 0.6f, bot), new Vector2(p.X - halfBot, bot), A(pillarLit, alpha));
                var dTop = halfTop * 0.48f;
                var dBot = halfBot * 0.5f;
                Circle(archC, dTop, A(door, alpha), 16);
                Quad(new Vector2(p.X - dTop, archC.Y), new Vector2(p.X + dTop, archC.Y),
                    new Vector2(p.X + dBot, bot), new Vector2(p.X - dBot, bot), A(door, alpha));
                // Amber feet and threshold.
                Box(new Vector2(p.X - halfBot, bot - R * 0.2f), new Vector2(p.X - dBot, bot), A(amber, alpha * glow));
                Box(new Vector2(p.X + dBot, bot - R * 0.2f), new Vector2(p.X + halfBot, bot), A(amber, alpha * glow));
                Box(new Vector2(p.X - halfBot - o, bot), new Vector2(p.X + halfBot + o, bot + R * 0.14f + o), ink);
                Box(new Vector2(p.X - halfBot, bot), new Vector2(p.X + halfBot, bot + R * 0.14f), A(ember, alpha));

                // Red marker, tip inside the doorway.
                var bob = MathF.Sin((float)time * 3f) * R * 0.06f;
                var tip = new Vector2(p.X, p.Y + R * 0.05f + bob);
                var hw = R * 0.62f;
                var hh = R * 0.55f;
                var sw = R * 0.24f;
                var shaftTop = tip.Y - hh - R * 1.05f;
                Tri(tip + new Vector2(0, o * 1.6f), new Vector2(p.X - hw - o * 1.7f, tip.Y - hh - o * 0.7f), new Vector2(p.X + hw + o * 1.7f, tip.Y - hh - o * 0.7f), ink);
                Box(new Vector2(p.X - sw - o, shaftTop - o), new Vector2(p.X + sw + o, tip.Y - hh), ink);
                Tri(tip, new Vector2(p.X - hw, tip.Y - hh), new Vector2(p.X + hw, tip.Y - hh), A(MarkerRed, alpha));
                Box(new Vector2(p.X - sw, shaftTop), new Vector2(p.X + sw, tip.Y - hh + 0.5f), A(MarkerRed, alpha));
                Box(new Vector2(p.X - sw, shaftTop), new Vector2(p.X - sw * 0.25f, tip.Y - hh), A(Hex(0xFF7A7A), alpha));
                Tri(new Vector2(p.X - hw * 0.85f, tip.Y - hh * 0.95f), new Vector2(p.X - hw * 0.2f, tip.Y - hh * 0.95f), new Vector2(p.X - hw * 0.2f, tip.Y - hh * 0.35f), A(Hex(0xFF5A5A), alpha));
                break;
            }
        }
    }

    private static readonly Vector4 StoneTread = Hex(0xD2E4F6);
    private static readonly Vector4 StoneFace = Hex(0x7F9EC6);
    private static readonly Vector4 StoneShade = Hex(0x56739C);
    private static readonly Vector4 DownLight = Hex(0x3CBEFF);
    private static readonly Vector4 DownDark = Hex(0x0A6AE0);
    private static readonly Vector4 UpLight = Hex(0xFFB028);
    private static readonly Vector4 UpDark = Hex(0xE8481A);
    private static readonly Vector4 BandGold = Hex(0xF0C030);
    private static readonly Vector4 BandDeep = Hex(0x9A6C14);
    private static readonly Vector4 Wood = Hex(0x6B4420);
    private static readonly Vector4 PortalVoid = Hex(0x240A30);
    private static readonly Vector4 PortalMid = Hex(0x8E3E8C);
    private static readonly Vector4 PortalGlow = Hex(0xF59AD6);

    /// <summary>Second icon style: the same meanings and colours as Classic, with stepped stairs, a banded chest and a gemmed portal. False for kinds it does not redraw.</summary>
    private static bool DrawNew(Vector2 p, IconKind kind, float r, float alpha, double time)
    {
        switch (kind)
        {
            case IconKind.Chest:
                NewChest(p, r, BlueTop, BlueBottom, alpha, false);
                return true;
            case IconKind.GreenChest:
                NewChest(p, r, GreenTop, GreenBottom, alpha, false);
                return true;
            case IconKind.KeyChest:
                NewChest(p, r, KeyTop, KeyBottom, alpha, true);
                return true;
            case IconKind.StairsUp:
            case IconKind.StairsDown:
                NewStairs(p, r, kind == IconKind.StairsUp, alpha);
                return true;
            case IconKind.Portal:
                NewPortal(p, r, alpha, time);
                return true;
            default:
                return false;
        }
    }

    // Convex lid: a half ellipse on a flat base; grow pushes the outline out for the ink pass.
    private static void LidPoints(Span<Vector2> d, Vector2 p, float r, float w, float seam, float grow)
    {
        var cy = p.Y + r * -0.45f;
        var rx = r * w + grow;
        var ry = r * 0.37f + grow;
        d[0] = new Vector2(p.X - rx, p.Y + r * seam);
        for (var i = 0; i <= 8; i++)
        {
            var t = MathF.PI + MathF.PI * i / 8f;
            d[i + 1] = new Vector2(p.X + MathF.Cos(t) * rx, cy + MathF.Sin(t) * ry);
        }
        d[10] = new Vector2(p.X + rx, p.Y + r * seam);
    }

    private static void NewChest(Vector2 p, float r, Vector4 lid, Vector4 body, float alpha, bool key)
    {
        var ink = A(Ink, alpha);
        var o = MathF.Max(1f, r * 0.12f);
        var detail = r >= 7f;
        const float w = 1f, bw = 0.93f, seam = -0.12f, bot = 0.74f;
        Span<Vector2> pts = stackalloc Vector2[11];

        Circle(p, r * 1.45f, A(Ink, alpha * 0.22f), 20);
        LidPoints(pts, p, r, w, seam, o);
        Canvas.Polygon(pts, ink);
        Box(new Vector2(p.X - r * bw - o, p.Y + r * seam), new Vector2(p.X + r * bw + o, p.Y + r * bot + o), ink);

        Box(new Vector2(p.X - r * bw, p.Y + r * seam), new Vector2(p.X + r * bw, p.Y + r * bot), A(body, alpha));
        if (detail)
            Box(new Vector2(p.X - r * bw, p.Y + r * (bot - 0.2f)), new Vector2(p.X + r * bw, p.Y + r * bot), A(Wood, alpha * 0.55f));
        LidPoints(pts, p, r, w, seam, 0f);
        Canvas.Polygon(pts, A(lid, alpha));
        Box(new Vector2(p.X - r * w, p.Y + r * -0.26f), new Vector2(p.X + r * w, p.Y + r * seam), A(body, alpha * 0.7f));
        if (detail)
            Canvas.Line(new Vector2(p.X - r * 0.62f, p.Y + r * -0.72f), new Vector2(p.X + r * 0.1f, p.Y + r * -0.8f), A(White, alpha * 0.55f), MathF.Max(1f, r * 0.1f));

        Box(new Vector2(p.X - r * w, p.Y + r * (seam - 0.04f)), new Vector2(p.X + r * w, p.Y + r * (seam + 0.07f)), ink);
        var sw = r * 0.1f;
        for (var k = 0; k < 2; k++)
        {
            var x = p.X + r * (k == 0 ? -0.6f : 0.6f);
            Box(new Vector2(x - sw, p.Y + r * -0.76f), new Vector2(x + sw, p.Y + r * bot), A(BandGold, alpha));
            if (detail)
                Box(new Vector2(x + sw * 0.3f, p.Y + r * -0.76f), new Vector2(x + sw, p.Y + r * bot), A(BandDeep, alpha));
        }

        if (key && detail)
        {
            var bc = p + new Vector2(0f, r * 0.16f);
            var kr = r * 0.24f;
            Circle(bc, kr + o, ink, 14);
            Box(new Vector2(bc.X - r * 0.07f - o, bc.Y), new Vector2(bc.X + r * 0.07f + o, bc.Y + r * 0.62f + o), ink);
            Circle(bc, kr, A(BandGold, alpha), 14);
            Box(new Vector2(bc.X - r * 0.07f, bc.Y), new Vector2(bc.X + r * 0.07f, bc.Y + r * 0.6f), A(BandGold, alpha));
            Box(new Vector2(bc.X + r * 0.07f, bc.Y + r * 0.38f), new Vector2(bc.X + r * 0.22f, bc.Y + r * 0.5f), A(BandGold, alpha));
            Circle(bc, kr * 0.4f, A(Ink, alpha), 8);
        }
        else
        {
            var cw = r * 0.25f;
            var top = p.Y + r * (seam - 0.16f);
            Box(new Vector2(p.X - cw - o, top - o), new Vector2(p.X + cw + o, p.Y + r * (seam + 0.34f) + o), ink);
            Box(new Vector2(p.X - cw, top), new Vector2(p.X + cw, p.Y + r * (seam + 0.34f)), A(BandGold, alpha));
            if (detail)
                Box(new Vector2(p.X - cw * 0.28f, p.Y + r * seam), new Vector2(p.X + cw * 0.28f, p.Y + r * (seam + 0.22f)), ink);
        }
    }

    // Arrow with the head at tipY..baseY and the shaft running from the head base to endY; two tones split along the axis.
    private static void NewArrow(Vector2 p, float r, float ax, float tipY, float baseY, float endY, float hw, float sh, Vector4 light, Vector4 dark, float o, float alpha, bool detail)
    {
        var ink = A(Ink, alpha);
        var dir = MathF.Sign(baseY - tipY);
        var cx = p.X + r * ax;
        var tip = new Vector2(cx, p.Y + r * tipY);
        var bl = new Vector2(cx - r * hw, p.Y + r * baseY);
        var br = new Vector2(cx + r * hw, p.Y + r * baseY);
        var bm = new Vector2(cx, bl.Y);
        var ya = p.Y + r * MathF.Min(baseY, endY);
        var yb = p.Y + r * MathF.Max(baseY, endY);
        Tri(tip - new Vector2(0f, dir * o * 2.2f), bl + new Vector2(-o * 1.5f, dir * o * 0.8f), br + new Vector2(o * 1.5f, dir * o * 0.8f), ink);
        Box(new Vector2(cx - r * sh - o, ya - o), new Vector2(cx + r * sh + o, yb + o), ink);
        Tri(tip, bl, bm, A(light, alpha));
        Tri(tip, bm, br, A(dark, alpha));
        Box(new Vector2(cx - r * sh, ya), new Vector2(cx, yb), A(light, alpha));
        Box(new Vector2(cx, ya), new Vector2(cx + r * sh, yb), A(dark, alpha));
        if (detail)
        {
            var gx = cx - r * sh * 0.5f;
            Canvas.Line(new Vector2(gx, ya + r * 0.1f), new Vector2(gx, yb - r * 0.1f), A(White, alpha * 0.5f), MathF.Max(1f, r * 0.07f));
        }
    }

    private static void NewStairs(Vector2 p, float r, bool up, float alpha)
    {
        var ink = A(Ink, alpha);
        var o = MathF.Max(1f, r * 0.12f);
        var detail = r >= 7f;
        var sx = up ? 1f : -1f;
        Span<float> x0 = stackalloc float[3] { -0.95f, -0.2f, 0.5f };
        Span<float> top = stackalloc float[3] { 0.45f, 0.05f, -0.35f };
        const float bot = 0.95f;

        Circle(p, r * 1.45f, A(Ink, alpha * 0.22f), 20);
        for (var i = 0; i < 3; i++)
            StepBox(p, r, sx, x0[i], 0.95f, top[i], bot, ink, o);
        for (var i = 0; i < 3; i++)
        {
            StepBox(p, r, sx, x0[i], 0.95f, top[i], bot, A(StoneFace, alpha), 0f);
            if (detail)
                StepBox(p, r, sx, x0[i], 0.95f, top[i] + 0.2f, bot, A(StoneShade, alpha * 0.5f), 0f);
            StepBox(p, r, sx, x0[i], 0.95f, top[i], top[i] + 0.15f, A(StoneTread, alpha), 0f);
        }
        if (up)
            NewArrow(p, r, -0.55f, -0.95f, -0.36f, 0.6f, 0.5f, 0.17f, UpLight, UpDark, o, alpha, detail);
        else
            NewArrow(p, r, 0.58f, 0.52f, -0.04f, -0.95f, 0.48f, 0.17f, DownLight, DownDark, o, alpha, detail);
    }

    private static void StepBox(Vector2 p, float r, float sx, float xa, float xb, float ya, float yb, Vector4 col, float g)
    {
        var a = p.X + sx * r * xa;
        var b = p.X + sx * r * xb;
        Box(new Vector2(MathF.Min(a, b) - g, p.Y + r * ya - g), new Vector2(MathF.Max(a, b) + g, p.Y + r * yb + g), col);
    }

    private static void NewPortal(Vector2 p, float r, float alpha, double time)
    {
        var ink = A(Ink, alpha);
        var detail = r >= 7f;
        var pulse = 0.85f + 0.15f * MathF.Sin((float)time * MathF.PI);
        Circle(p, r * 1.6f, A(Ink, alpha * 0.2f), 24);
        Circle(p, r * 1.1f, ink, 28);
        Ring(p, r * 0.66f, r * 1.0f, A(GoldDeep, alpha), 28);
        Ring(p, r * 0.7f, r * 0.94f, A(Gold, alpha), 28);
        Arc(p, r * 0.72f, r * 0.92f, MathF.PI * 0.2f, MathF.PI * 0.85f, A(GoldRim, alpha), 6);
        Arc(p, r * 0.74f, r * 0.9f, MathF.PI * 1.05f, MathF.PI * 1.55f, A(White, alpha * 0.8f), 6);
        Circle(p, r * 0.66f, ink, 24);
        Circle(p, r * 0.58f, A(PortalVoid, alpha), 24);
        Circle(p, r * 0.46f, A(PortalMid, alpha), 20);
        Ellipse(p, r * 0.26f, r * 0.4f, A(PortalGlow, alpha * pulse), 16);
        Ellipse(p, r * 0.12f, r * 0.24f, A(White, alpha * pulse), 12);
        if (detail)
        {
            Span<Vector2> stud = stackalloc Vector2[4];
            for (var k = 0; k < 4; k++)
            {
                var u = new Vector2(MathF.Cos(k * MathF.PI / 2f), MathF.Sin(k * MathF.PI / 2f));
                var n = new Vector2(-u.Y, u.X);
                var c = p + u * r * 0.82f;
                stud[0] = c + u * r * 0.2f;
                stud[1] = c + n * r * 0.1f;
                stud[2] = c - u * r * 0.2f;
                stud[3] = c - n * r * 0.1f;
                Canvas.Polygon(stud, A(White, alpha * 0.9f));
            }
            var t = (float)time * 1.6f;
            Circle(p + new Vector2(MathF.Cos(t), MathF.Sin(t)) * r * 0.36f, r * 0.07f, A(White, alpha), 6);
        }
    }
}
