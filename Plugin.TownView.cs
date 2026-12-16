using System.Numerics;
using ChaosGate;

namespace AreaMap;

// Town map: street outlines from the player's own disc image, place icons on the parchment markers, party arrows.
public sealed partial class Plugin
{
    private const double IsoRetrySeconds = 10.0;
    // ICONPOS is the callout anchor; the place is the painted marker within this many texture pixels.
    private const float SnapRadius = 16f;

    private volatile TownMap? _town;
    private TownFill? _townFill;
    private volatile int _townWanted = -1;
    // Town index whose worker threw; not retried until the town changes.
    private volatile int _townFailed = -1;
    private int _townBusy;
    // Written by the town worker only.
    private volatile string? _iso;
    private volatile bool _isoSearched;
    private volatile int _isoCandidates;
    private double _isoRetryAt;
    private Vector2 _townLastPos;
    private Vector2 _townDir = new(0f, 1f);
    // The town heading field's convention is not pinned, so arrows in town follow movement.
    private readonly Dictionary<uint, Vector2> _mateDir = new(), _mateLast = new();
    private readonly List<(Vector2 World, int Glyph)> _snapped = new();
    private readonly List<(float D, int Icon, int Dot)> _pairs = new();
    private readonly int[] _iconDot = new int[16];
    private bool[] _dotUsed = new bool[8];
    private int _snappedFor = -1;
    private TownMap? _snappedMap;
    // The last built towns with their ground images (up to about 8 MB each), so going back skips the disc read; worker only.
    private const int TownsKept = 2;
    private readonly List<(int Index, TownMap Map, TownMap.FillImage? Fill)> _builtTowns = new();
    private string? _builtIso;
    private string? _townName;
    private int _townNameFor = int.MinValue;

    // The disc search and the build run on the worker; the render thread only starts it and reads the results.
    private void EnsureTownMap()
    {
        var index = _src.TownIndex;
        if (index < 0 || _town?.Index == index)
            return;
        var failed = _townFailed;
        if (index == failed)
            return;
        // Cleared only when it names another town, so a failure the worker records meanwhile is kept.
        if (failed >= 0)
            _townFailed = -1;
        if (_iso == null)
        {
            var now = _ctx.Game.Time;
            if (now < _isoRetryAt)
                return;
            _isoRetryAt = now + IsoRetrySeconds;
        }
        _townWanted = index;
        if (Interlocked.CompareExchange(ref _townBusy, 1, 0) != 0)
            return;
        Task.Run(BuildTownMaps);
    }

    // One worker at a time; a town change during a build discards the stale result and builds the newest request.
    private void BuildTownMaps()
    {
        var want = -1;
        try
        {
            var iso = _iso;
            if (iso == null)
            {
                iso = DiscImage.Find(out var why, out var candidates);
                _isoCandidates = candidates;
                if (!_isoSearched || iso != null)
                    _ctx.Log.Info($"town maps: {why}");
                _iso = iso;
                _isoSearched = true;
                if (iso == null)
                    return;
            }
            if (_builtIso != iso)
            {
                _builtTowns.Clear();
                _builtIso = iso;
            }
            while (true)
            {
                want = _townWanted;
                var at = _builtTowns.FindIndex(t => t.Index == want);
                var reused = at >= 0;
                var map = reused ? _builtTowns[at].Map : TownMap.Build(iso, want);
                var img = reused ? _builtTowns[at].Fill : map.Fill;
                map.Fill = null;
                if (reused)
                    _builtTowns.RemoveAt(at);
                if (map.Ok)
                {
                    _builtTowns.Add((want, map, img));
                    if (_builtTowns.Count > TownsKept)
                        _builtTowns.RemoveAt(0);
                }
                if (want != _townWanted)
                    continue;
                var fill = UploadFill(map, img);
                Interlocked.Exchange(ref _townFill, fill)?.Texture.Dispose();
                if (Volatile.Read(ref _unloading))
                    Interlocked.Exchange(ref _townFill, null)?.Texture.Dispose();
                _town = map;
                if (!reused)
                    _ctx.Log.Info(map.Status);
                return;
            }
        }
        catch (Exception ex)
        {
            _townFailed = want;
            _ctx.Log.Error(ex, "town map build failed");
        }
        finally
        {
            Volatile.Write(ref _townBusy, 0);
        }
    }

    private sealed record TownFill(TownMap Map, GameTexture Texture, Vector2 Min, Vector2 Max);

    private TownFill? UploadFill(TownMap map, TownMap.FillImage? img)
    {
        if (img == null || Volatile.Read(ref _unloading))
            return null;
        var tex = GameTexture.Create(img.Width, img.Height, img.Rgba);
        if (tex == null)
        {
            _ctx.Log.Info($"town {map.Index + 1}: the overlay refused the {img.Width}x{img.Height} ground texture; ground shading is off");
            return null;
        }
        return new TownFill(map, tex, img.Min, img.Max);
    }

    private void DisposeTownFill() => Interlocked.Exchange(ref _townFill, null)?.Texture.Dispose();

    // The image rows run up the world Y axis, which points up the screen, so v runs from 1 at the top to 0.
    private static void DrawTownFill(TownFill fill, in LineXform lx, Vector2 min, Vector2 max, Vector4 tint)
    {
        var a = lx.Apply(new Vector2(fill.Min.X, fill.Max.Y));
        var b = lx.Apply(new Vector2(fill.Max.X, fill.Min.Y));
        var lo = Vector2.Max(a, min);
        var hi = Vector2.Min(b, max);
        if (lo.X >= hi.X || lo.Y >= hi.Y)
            return;
        var size = b - a;
        var uv0 = new Vector2((lo.X - a.X) / size.X, 1f - (lo.Y - a.Y) / size.Y);
        var uv1 = new Vector2((hi.X - a.X) / size.X, 1f - (hi.Y - a.Y) / size.Y);
        ChaosGate.Draw.Image(fill.Texture, lo, hi, uv0, uv1, tint);
    }

    private string TownStatus()
    {
        if (_iso == null)
            return _isoSearched ? "no disc image found" : "looking for the disc image";
        var map = _town;
        return map != null && map.Index == _src.TownIndex ? map.Status : "loading town layout";
    }

    private void DrawTown()
    {
        var map = _town;
        if (map != null && map.Index != _src.TownIndex)
            map = null;
        var pos = new Vector2(_src.Pos.X, _src.Pos.Y);
        var step = pos - _townLastPos;
        if (step.LengthSquared() > 4f && step.LengthSquared() < 250000f)
            _townDir = Vector2.Normalize(step);
        _townLastPos = pos;
        if (_mateLast.Count > 64)
        {
            _mateLast.Clear();
            _mateDir.Clear();
        }
        foreach (var pm in _src.OtherPlayers)
        {
            if (_mateLast.TryGetValue(pm.Id, out var last))
            {
                var mv = pm.World - last;
                if (mv.LengthSquared() > 4f && mv.LengthSquared() < 250000f)
                    _mateDir[pm.Id] = Vector2.Normalize(mv);
            }
            _mateLast[pm.Id] = pm.World;
        }
        if (_config.ShowIcons)
            SnapTownIcons(map);
        if (BeginCanvas())
        {
            if (_frameShown)
                RenderTown(map, pos);
            else
            {
                var (min, side) = MinimapRect();
                RenderMiniTown(map, Volatile.Read(ref _townFill), pos, new Vector2(_townDir.X, -_townDir.Y), MiniTownUnits(), _snapped,
                    _src.OtherPlayers, min, side, _config.ShowLabel ? TownName() : null);
            }
        }
        Ui.End();
    }

    // Pairs each ICONPOS with its nearest painted marker (one-to-one, nearest first), then converts to world units once.
    // Without a layout the icons stay on ICONPOS.
    private void SnapTownIcons(TownMap? map)
    {
        var version = _src.TownIconsVersion;
        if (version == _snappedFor && ReferenceEquals(map, _snappedMap))
            return;
        _snappedFor = version;
        _snappedMap = map;
        _snapped.Clear();
        var icons = _src.TownIcons;
        var count = Math.Min(icons.Count, _iconDot.Length);
        var dots = map?.Dots;
        var dotCount = dots?.Count ?? 0;
        if (_dotUsed.Length < dotCount)
            _dotUsed = new bool[dotCount];
        Array.Clear(_dotUsed);
        Array.Fill(_iconDot, -1);
        _pairs.Clear();
        for (var i = 0; i < count && dots != null; i++)
            for (var j = 0; j < dotCount; j++)
            {
                var dd = Vector2.Distance(icons[i].Tex, dots[j]);
                if (dd <= SnapRadius)
                    _pairs.Add((dd, i, j));
            }
        _pairs.Sort(static (a, b) => a.D.CompareTo(b.D));
        foreach (var (_, i, j) in _pairs)
            if (_iconDot[i] < 0 && !_dotUsed[j])
            {
                _iconDot[i] = j;
                _dotUsed[j] = true;
            }
        // Town 3's storage ICONPOS sits about 60 px from its marker; when the leftovers match one-to-one, pair them anyway.
        var leftIcons = 0;
        var leftDots = 0;
        for (var i = 0; i < count; i++)
            if (_iconDot[i] < 0)
                leftIcons++;
        for (var j = 0; j < dotCount; j++)
            if (!_dotUsed[j])
                leftDots++;
        if (leftIcons > 0 && leftIcons == leftDots)
        {
            _pairs.Clear();
            for (var i = 0; i < count; i++)
                if (_iconDot[i] < 0)
                    for (var j = 0; j < dotCount; j++)
                        if (!_dotUsed[j])
                            _pairs.Add((Vector2.Distance(icons[i].Tex, dots![j]), i, j));
            _pairs.Sort(static (a, b) => a.D.CompareTo(b.D));
            foreach (var (_, i, j) in _pairs)
                if (_iconDot[i] < 0 && !_dotUsed[j])
                {
                    _iconDot[i] = j;
                    _dotUsed[j] = true;
                }
        }
        var sc = _src.TownScale;
        var paint = _src.TownOffset + _src.TownBase + TownMap.ParchmentOffsetFor(_src.TownIndex);
        for (var i = 0; i < count; i++)
        {
            var t = _iconDot[i] < 0 ? icons[i].Tex : dots![_iconDot[i]];
            var world = new Vector2((t.X - paint.X) * 100f / sc.X, -(t.Y - paint.Y) * 100f / sc.Y);
            _snapped.Add((world, icons[i].Glyph));
        }
    }

    private void RenderTown(TownMap? map, Vector2 player)
    {
        var view = MapView();
        var half = new Vector2(view.Side / 2f);
        var min = view.Centre - half;
        var max = view.Centre + half;
        var alpha = Math.Clamp(view.Alpha, 0.05f, 1f);
        var scale = view.Side / Math.Max(_config.TownViewUnits, 1000f) * Math.Clamp(view.Zoom, 0.1f, 20f);
        var centre = view.Centre;
        Vector2 ToScreen(Vector2 w) => centre + new Vector2(w.X - player.X, player.Y - w.Y) * scale;

        if (view.Frame)
            ChaosGate.Draw.Rect(min, max, Col(_config.OutlineColor, alpha * 0.5f), 4f, 1f, false);
        if (map != null)
        {
            if (BeginClip(min, max))
            {
                var lx = new LineXform(player, centre, new Vector2(scale, -scale));
                var fill = Volatile.Read(ref _townFill);
                if (_config.TownFloors && fill != null && fill.Map == map)
                    DrawTownFill(fill, lx, min, max, Col(_config.TownFloorColor, alpha));
                var wc = Col(_config.TownWallColor, alpha);
                var under = new Vector4(0.05f, 0.03f, 0.01f, wc.W * 0.6f);
                var t = Math.Clamp(_config.TownWallWidth, 0.5f, 8f) * 0.9f;
                var outline = map.Outline;
                for (var i = 0; i < outline.Count; i++)
                    Stroke.Draw(outline, i, lx, t + 1.8f, under, min, max);
                for (var i = 0; i < outline.Count; i++)
                    Stroke.Draw(outline, i, lx, t, wc, min, max);
            }
            Ui.End();
        }

        if (_config.ShowIcons)
        {
            var isz = Math.Clamp(_config.IconSize, 2f, 24f);
            var ia = MathF.Min(1f, alpha + 0.2f);
            Icons.ArtStyle = _config.IconStyle == 2;
            foreach (var (world, glyph) in _snapped)
            {
                var p = ToScreen(world);
                if (p.X < min.X || p.Y < min.Y || p.X > max.X || p.Y > max.Y)
                    continue;
                Icons.TownGlyph(p, glyph, isz, ia);
            }
        }
        if (_config.ShowParty)
        {
            var msz = Math.Clamp(_config.ArrowSize, 4f, 30f) * 0.8f;
            foreach (var pm in _src.OtherPlayers)
            {
                var p = ToScreen(pm.World);
                if (p.X < min.X || p.Y < min.Y || p.X > max.X || p.Y > max.Y)
                    continue;
                var md = _mateDir.TryGetValue(pm.Id, out var d) ? d : new Vector2(0f, 1f);
                Icons.MateArrow(p, new Vector2(md.X, -md.Y), msz, pm.Slot, MathF.Min(1f, alpha + 0.25f));
            }
        }
        var dir = new Vector2(_townDir.X, -_townDir.Y);
        Icons.PlayerArrow(centre, dir, Math.Clamp(_config.ArrowSize, 4f, 30f), false, MathF.Min(1f, alpha + 0.25f), _ctx.Game.Time);
        if (_config.ShowLabel)
            DrawMapLabel(view, min, TownName() ?? "Town Map", alpha);
    }

    private string? TownName()
    {
        var key = _src.TownArea * 8 + _src.TownIndex;
        if (key != _townNameFor)
        {
            _townNameFor = key;
            _townName = MapCaptions.TownName(_src.TownArea, _src.TownIndex);
        }
        return _townName;
    }
}
