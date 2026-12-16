using System.Numerics;
using System.Text.Json;
using ChaosGate;

namespace AreaMap;

/// <summary>Map icons from pictures named by an art map file; kinds without a picture keep the drawn icons.</summary>
internal sealed class ArtIcons : IDisposable
{
    public const string EnvVar = "AREAMAP_ART_MAP";
    private const int MaxSide = 256;

    private sealed class Pic
    {
        public required int W, H;
        public required byte[] Rgba;
        public GameTexture? Tex;
        public bool Failed;
        public int Frames, Cols, Cell;
        public Dictionary<int, Pic>? Sized;
        public bool IsSized;
        public Task<Pic>? Pending;
        public int PendingSide, WantSide;
        public long WantSince;
    }

    private readonly Dictionary<IconKind, Pic> _pics = new();
    private Pic? _keyBadge;
    private readonly Dictionary<int, Pic> _town = new();

    public string File { get; }
    public int Count => _pics.Count + _town.Count;

    private ArtIcons(string file) => File = file;

    public static string BundledMap(string pluginDir) => Path.Combine(pluginDir, "art", "map.json");

    public static string? MapPath(string? configured, string configDir)
    {
        var p = Environment.GetEnvironmentVariable(EnvVar);
        if (string.IsNullOrWhiteSpace(p))
            p = configured;
        if (string.IsNullOrWhiteSpace(p))
            return null;
        return Path.IsPathRooted(p) ? p : Path.Combine(configDir, p);
    }

    /// <summary>The player's map when set and readable, else the bundled one. Null when neither gives a picture. status
    /// names the player's map or tells what went wrong; empty for the bundled one.</summary>
    public static ArtIcons? LoadOwnOrBundled(string? own, string bundled, Action<string> log, out string status)
    {
        status = "";
        if (own != null)
        {
            var mine = TryLoad(own, log);
            if (mine is { Count: > 0 })
            {
                status = $"Art: {mine.File}, {mine.Count} icons.";
                return mine;
            }
            mine?.Dispose();
            status = "The art map gave no pictures, so the plugin's pictures show. See the log.";
        }
        var art = TryLoad(bundled, log, plainNames: true);
        if (art is { Count: > 0 })
            return art;
        art?.Dispose();
        status = "The plugin's pictures are missing. Reinstall the plugin.";
        return null;
    }

    private static ArtIcons? TryLoad(string path, Action<string> log, bool plainNames = false)
    {
        try
        {
            var skipped = new List<string>();
            var art = Load(path, skipped, plainNames);
            foreach (var s in skipped)
                log($"art map: skipped {s}");
            log($"art map {art.File}: {art.Count} icons");
            return art;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            log($"art map {Path.GetFileName(path)} not read: {ex.Message}");
            return null;
        }
    }

    // Decodes on the calling thread; textures are made on the first draw. plainNames: file names only, no folders.
    public static ArtIcons Load(string mapPath, List<string> skipped, bool plainNames = false)
    {
        var art = new ArtIcons(Path.GetFileName(mapPath));
        var dir = Path.GetDirectoryName(mapPath) ?? "";
        var map = JsonSerializer.Deserialize<Dictionary<string, string>>(System.IO.File.ReadAllText(mapPath)) ?? new();
        foreach (var (name, file) in map)
        {
            Pic pic;
            var spin = name.EndsWith(SpinSuffix, StringComparison.Ordinal);
            var key = spin ? name[..^SpinSuffix.Length] : name;
            if (plainNames && file != Path.GetFileName(file))
            {
                skipped.Add($"{name}: not a file name");
                continue;
            }
            try
            {
                var (w, h, rgba) = Png.Decode(System.IO.File.ReadAllBytes(Path.Combine(dir, file)), spin ? SpinSide : MaxSide);
                pic = new Pic { W = w, H = h, Rgba = rgba };
                if (spin)
                    pic = SpinSheet(pic);
                Bleed(pic);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or InvalidDataException or ArgumentException)
            {
                skipped.Add($"{name}: {ex.Message}");
                continue;
            }
            if (key.StartsWith("Town") && int.TryParse(key.AsSpan(4), out var glyph) && glyph is >= 0 and <= 15)
                art._town[glyph] = pic;
            else if (key == "KeyBadge")
                art._keyBadge = pic;
            else if (Enum.TryParse<IconKind>(key, out var kind))
                art._pics[kind] = pic;
            else
                skipped.Add($"{name}: no such icon");
        }
        return art;
    }

    // "Name+spin" turns the picture once per SpinSeconds.
    private const string SpinSuffix = "+spin";
    private const int SpinSide = 128, SpinCount = 72;
    private const double SpinSeconds = 3.0;

    // All turns of the picture in one texture; drawing picks a cell by uv.
    private static Pic SpinSheet(Pic src)
    {
        var n = Math.Max(src.W, src.H);
        var cols = (int)MathF.Ceiling(MathF.Sqrt(SpinCount));
        var rows = (SpinCount + cols - 1) / cols;
        int sw = cols * n, sh = rows * n;
        var dst = new byte[sw * sh * 4];
        float cx = (src.W - 1) * 0.5f, cy = (src.H - 1) * 0.5f, oc = (n - 1) * 0.5f;
        for (var f = 0; f < SpinCount; f++)
        {
            var ang = f * MathF.Tau / SpinCount;
            float c = MathF.Cos(ang), s = MathF.Sin(ang);
            int ox = f % cols * n, oy = f / cols * n;
            for (var y = 0; y < n; y++)
                for (var x = 0; x < n; x++)
                {
                    float dx = x - oc, dy = y - oc;
                    Sample(src, c * dx + s * dy + cx, -s * dx + c * dy + cy, dst, ((oy + y) * sw + ox + x) * 4);
                }
        }
        return new Pic { W = sw, H = sh, Rgba = dst, Frames = SpinCount, Cols = cols, Cell = n };
    }

    // Clear pixels next to the picture take its colour, so filtering while drawing smaller adds no dark rim.
    private static void Bleed(Pic p, int passes = 3)
    {
        int w = p.W, h = p.H;
        var px = p.Rgba;
        var known = new bool[w * h];
        for (var i = 0; i < known.Length; i++)
            known[i] = px[i * 4 + 3] > 0;
        var filled = new List<int>();
        for (var pass = 0; pass < passes; pass++)
        {
            filled.Clear();
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var i = y * w + x;
                    if (known[i])
                        continue;
                    int r = 0, g = 0, b = 0, n = 0;
                    for (var dy = -1; dy <= 1; dy++)
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            int nx = x + dx, ny = y + dy;
                            if ((dx | dy) == 0 || nx < 0 || ny < 0 || nx >= w || ny >= h || !known[ny * w + nx])
                                continue;
                            var k = (ny * w + nx) * 4;
                            r += px[k]; g += px[k + 1]; b += px[k + 2]; n++;
                        }
                    if (n == 0)
                        continue;
                    px[i * 4] = (byte)(r / n);
                    px[i * 4 + 1] = (byte)(g / n);
                    px[i * 4 + 2] = (byte)(b / n);
                    filled.Add(i);
                }
            if (filled.Count == 0)
                break;
            foreach (var i in filled)
                known[i] = true;
        }
    }

    // Bilinear on premultiplied colour so transparent edges stay clean.
    private static void Sample(Pic p, float x, float y, byte[] dst, int o)
    {
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        float fx = x - x0, fy = y - y0;
        float r = 0, g = 0, b = 0, a = 0;
        for (var j = 0; j < 2; j++)
            for (var i = 0; i < 2; i++)
            {
                int px = x0 + i, py = y0 + j;
                if (px < 0 || py < 0 || px >= p.W || py >= p.H)
                    continue;
                var w = (i == 0 ? 1 - fx : fx) * (j == 0 ? 1 - fy : fy);
                var k = (py * p.W + px) * 4;
                var pa = p.Rgba[k + 3] * w;
                r += p.Rgba[k] * pa; g += p.Rgba[k + 1] * pa; b += p.Rgba[k + 2] * pa; a += pa;
            }
        if (a <= 0)
            return;
        dst[o] = (byte)Math.Clamp(r / a, 0, 255);
        dst[o + 1] = (byte)Math.Clamp(g / a, 0, 255);
        dst[o + 2] = (byte)Math.Clamp(b / a, 0, 255);
        dst[o + 3] = (byte)Math.Clamp(a, 0, 255);
    }

    private static GameTexture? Tex(Pic p)
    {
        if (p.Tex == null && !p.Failed)
        {
            p.Tex = GameTexture.Create(p.W, p.H, p.Rgba);
            p.Failed = p.Tex == null;
        }
        return p.Tex;
    }

    // r is the drawn icon's radius; pictures fill about 2.6 r on their longer side.
    public bool Draw(Vector2 p, IconKind kind, float r, float alpha, double time)
    {
        if (!_pics.TryGetValue(kind, out var pic) || Tex(pic) == null)
            return false;
        if (pic.Frames > 0)
            FitFrame(pic, p, r * 2.6f, alpha, time);
        else
            Fit(pic, p, r * 2.6f, alpha);
        if (kind == IconKind.KeyChest && _keyBadge != null)
            Fit(_keyBadge, p + new Vector2(r * 0.85f, r * 0.55f), r * 1.5f, alpha);
        return true;
    }

    // glyph is the client's ICONPOS row, as in Icons.TownGlyph.
    public bool DrawTown(Vector2 p, int glyph, float r, float alpha)
    {
        if (!_town.TryGetValue(glyph, out var pic) || Tex(pic) == null)
            return false;
        Fit(pic, p, r * 2.6f, alpha);
        return true;
    }

    private static void Fit(Pic pic, Vector2 c, float side, float alpha)
    {
        var s = side / MathF.Max(pic.W, pic.H);
        var draw = AtSize(pic, (int)MathF.Round(side));
        var size = draw.IsSized ? new Vector2(draw.W, draw.H) : new Vector2(pic.W * s, pic.H * s);
        if (Tex(draw) is not { } tex)
            return;
        var min = new Vector2(MathF.Round(c.X - size.X * 0.5f), MathF.Round(c.Y - size.Y * 0.5f));
        ChaosGate.Draw.Image(tex, min, min + size, Vector2.Zero, Vector2.One, new Vector4(1f, 1f, 1f, alpha));
    }

    private static void FitFrame(Pic pic, Vector2 c, float side, float alpha, double time)
    {
        var draw = AtSize(pic, (int)MathF.Round(side));
        if (Tex(draw) is not { } tex)
            return;
        var f = (int)((time / SpinSeconds % 1.0 + 1.0) % 1.0 * draw.Frames) % draw.Frames;
        var uv0 = new Vector2(f % draw.Cols * draw.Cell / (float)draw.W, f / draw.Cols * draw.Cell / (float)draw.H);
        var uv1 = uv0 + new Vector2(draw.Cell / (float)draw.W, draw.Cell / (float)draw.H);
        var size = new Vector2(draw.IsSized ? draw.Cell : side);
        var min = new Vector2(MathF.Round(c.X - size.X * 0.5f), MathF.Round(c.Y - size.Y * 0.5f));
        ChaosGate.Draw.Image(tex, min, min + size, uv0, uv1, new Vector4(1f, 1f, 1f, alpha));
    }

    // Bilinear drawing much smaller than the picture skips texels and speckles thin lines, so each drawn size gets an area-averaged copy.
    // A size is built off the draw thread once it has held for SettleMs, so resizing costs no frame time.
    private const int MaxSizes = 4, SettleMs = 250;

    private static Pic AtSize(Pic pic, int side)
    {
        var longer = pic.Frames > 0 ? pic.Cell : Math.Max(pic.W, pic.H);
        if (side < 2 || side * 4 > longer * 3)
            return pic;
        pic.Sized ??= new();
        if (pic.Sized.TryGetValue(side, out var done))
            return done;
        if (pic.Pending is { } task)
        {
            if (!task.IsCompleted)
                return pic;
            pic.Pending = null;
            if (task.IsCompletedSuccessfully && pic.PendingSide == side)
            {
                if (pic.Sized.Count >= MaxSizes)
                    DisposeSized(pic);
                pic.Sized[side] = task.Result;
                return task.Result;
            }
        }
        var now = Environment.TickCount64;
        if (pic.WantSide != side)
        {
            pic.WantSide = side;
            pic.WantSince = now;
            return pic;
        }
        if (now - pic.WantSince < SettleMs)
            return pic;
        pic.PendingSide = side;
        pic.Pending = Task.Run(() => Scaled(pic, side, longer));
        return pic;
    }

    private static Pic Scaled(Pic pic, int side, int longer)
    {
        Pic small;
        if (pic.Frames > 0)
        {
            int sw = pic.Cols * side, sh = (pic.Frames + pic.Cols - 1) / pic.Cols * side;
            var rgba = new byte[sw * sh * 4];
            for (var f = 0; f < pic.Frames; f++)
                AreaScale(pic, f % pic.Cols * pic.Cell, f / pic.Cols * pic.Cell, pic.Cell, pic.Cell, rgba, sw, f % pic.Cols * side, f / pic.Cols * side, side, side);
            small = new Pic { W = sw, H = sh, Rgba = rgba, Frames = pic.Frames, Cols = pic.Cols, Cell = side, IsSized = true };
        }
        else
        {
            var k = side / (float)longer;
            int tw = Math.Max(1, (int)MathF.Round(pic.W * k)), th = Math.Max(1, (int)MathF.Round(pic.H * k));
            var rgba = new byte[tw * th * 4];
            AreaScale(pic, 0, 0, pic.W, pic.H, rgba, tw, 0, 0, tw, th);
            small = new Pic { W = tw, H = th, Rgba = rgba, IsSized = true };
        }
        Bleed(small);
        return small;
    }

    // Box filter on premultiplied colour from a source rectangle into a destination rectangle.
    private static void AreaScale(Pic src, int sx, int sy, int sw, int sh, byte[] dst, int dstW, int dx, int dy, int dw, int dh)
    {
        float kx = sw / (float)dw, ky = sh / (float)dh;
        for (var ty = 0; ty < dh; ty++)
        {
            float y0 = ty * ky, y1 = y0 + ky;
            for (var tx = 0; tx < dw; tx++)
            {
                float x0 = tx * kx, x1 = x0 + kx;
                float r = 0, g = 0, b = 0, a = 0, area = 0;
                for (var y = (int)y0; y < y1 && y < sh; y++)
                {
                    var wy = MathF.Min(y + 1, y1) - MathF.Max(y, y0);
                    for (var x = (int)x0; x < x1 && x < sw; x++)
                    {
                        var w = (MathF.Min(x + 1, x1) - MathF.Max(x, x0)) * wy;
                        var k = ((sy + y) * src.W + sx + x) * 4;
                        var pa = src.Rgba[k + 3] * w;
                        r += src.Rgba[k] * pa; g += src.Rgba[k + 1] * pa; b += src.Rgba[k + 2] * pa; a += pa; area += w;
                    }
                }
                if (a <= 0 || area <= 0)
                    continue;
                var o = ((dy + ty) * dstW + dx + tx) * 4;
                dst[o] = (byte)Math.Clamp(r / a + 0.5f, 0, 255);
                dst[o + 1] = (byte)Math.Clamp(g / a + 0.5f, 0, 255);
                dst[o + 2] = (byte)Math.Clamp(b / a + 0.5f, 0, 255);
                dst[o + 3] = (byte)Math.Clamp(a / area + 0.5f, 0, 255);
            }
        }
    }

    private static void DisposeSized(Pic p)
    {
        if (p.Sized == null)
            return;
        foreach (var s in p.Sized.Values)
            s.Tex?.Dispose();
        p.Sized.Clear();
    }

    public void Dispose()
    {
        foreach (var p in _pics.Values)
        {
            p.Tex?.Dispose();
            DisposeSized(p);
        }
        _keyBadge?.Tex?.Dispose();
        if (_keyBadge != null)
            DisposeSized(_keyBadge);
        foreach (var p in _town.Values)
        {
            p.Tex?.Dispose();
            DisposeSized(p);
        }
    }
}
