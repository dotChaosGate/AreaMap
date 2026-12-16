using System.Numerics;
using ChaosGate;

namespace AreaMap;

// Corner minimap: cut-corner square in an opaque near-black frame, muted map, red arrowhead.
// Shown while the game's own minimap is on; the big map takes its place while the game's minimap is switched off.
public sealed partial class Plugin
{
    // The game's minimap window: field Default 40 cells, Overall the whole field, town 160 texture px at sx px per
    // 100 world units. Dungeons use MinimapDungeonCells; the game's own shows 80.
    // Arrow size 10 and icon size 11 are the minimap's own scale.
    private float ArrowScale => Math.Clamp(_config.ArrowSize, 4f, 30f) / 10f;

    private float IconScale => Math.Clamp(_config.IconSize, 4f, 24f) / 11f;

    private const float MiniFieldCells = 40f, MiniTownPixels = 160f;
    // Frame thickness and corner cut as a share of the side; the frame covers the clipped square's corners while 2 x frame >= cut.
    private const float FrameShare = 0.05f, CutShare = 0.085f;

    private static readonly Vector4 MiniBack = new(0.07f, 0.078f, 0.072f, 0.95f);
    private static readonly Vector4 MiniWalk = new(0.55f, 0.52f, 0.45f, 0.90f);
    private static readonly Vector4 MiniSpecial3 = new(0.44f, 0.51f, 0.62f, 0.90f);
    private static readonly Vector4 MiniSpecial4 = new(0.68f, 0.58f, 0.39f, 0.90f);
    private static readonly Vector4 MiniWall = new(0.17f, 0.17f, 0.16f, 0.95f);
    private static readonly Vector4 MiniLow = new(0.34f, 0.38f, 0.32f, 0.70f), MiniHigh = new(0.62f, 0.66f, 0.56f, 0.90f);
    private static readonly Vector4 MiniFrame = new(0.045f, 0.04f, 0.04f, 1f);
    private static readonly Vector4 MiniRim = new(0.50f, 0.50f, 0.49f, 0.90f);
    private static readonly Vector4 ArrowLight = new(0.94f, 0.24f, 0.19f, 1f), ArrowDark = new(0.66f, 0.08f, 0.07f, 1f);
    private static readonly Vector4 ArrowEdge = new(0.16f, 0.02f, 0.02f, 0.90f);
    // Field Default structures (both sets share the atlas rows): shade and body tones.
    private static readonly Vector4 StructShade = new(0.44f, 0.43f, 0.39f, 1f), StructBody = new(0.68f, 0.66f, 0.59f, 1f);
    // The client draws them at alpha 0x2C of 0x80.
    private const float StructAlpha = 0x2C / 128f;
    private static readonly Vector4 CaptionText = new(0.70f, 0.70f, 0.67f, 0.85f), CaptionShadow = new(0f, 0f, 0f, 0.80f);

    private string _miniWindow = "##areamap-minimap";
    // The game's minimap fade for this frame; the whole corner follows it.
    private float _miniFade = 1f;
    private readonly Vector2[] _oct = new Vector2[8];
    private readonly Vector2[] _arrow = new Vector2[4];
    private readonly MinimapGate _miniGate = new();
    private PatchWatchdog? _watchdog;
    // Set when the position changes outside the drag window, which then moves to it once.
    private bool _minimapPlaced;
    private Vector2 _miniLastDisplay;
    private MinimapPatch? _miniPatch;

    // Shown where the game shows its minimap and the big map is not up; towns need their layout, else the game's stays.
    private bool MinimapWanted() =>
        _config.MinimapEnabled && !_frameShown && _src.Scene != Scene.None && !GameMapHidden()
        && !(_src.Scene == Scene.Town && !TownLayoutReady());

    private bool TownLayoutReady() => _town is { Ok: true } m && m.Index == _src.TownIndex;

    // The corner map has what the game's minimap would show, from a hook that is still firing.
    private bool MinimapClean() => _src.HitFresh(_ctx.Game.Time) && _src.Scene switch
    {
        Scene.Town => TownLayoutReady(),
        Scene.Dungeon => _src.DungeonGridValid,
        // A flat field has no lines; the game's terrain shading stays. Default also needs the structure sprites.
        Scene.Field => MinimapGate.FieldClean(_src.FieldGridValid, FieldContoursReady(), _src.FieldMode, _src.StructuresValid),
        _ => false,
    };

    private void UpdateMinimapHide(HideMode mode)
    {
        _watchdog?.Beat();
        var scene = _src.Scene;
        var hide = _miniGate.Update((int)scene, mode, mode != HideMode.Off && MinimapClean(), _ctx.Game.Time);
        _miniPatch?.Update(hide ? scene : Scene.None);
    }

    private HideMode MinimapHideMode(bool corner) =>
        MinimapGate.ModeFor(_config.MinimapEnabled && _config.HideGameMinimap && _src.Scene != Scene.None, corner, _frameShown);

    private (Vector2 Min, float Side) MinimapRect()
    {
        var display = Ui.DisplaySize;
        var side = MathF.Round(MathF.Min(display.X * Math.Clamp(_config.MinimapSize, 6f, 30f) / 100f, MathF.Min(display.X, display.Y)));
        var min = new Vector2(_config.MinimapX, _config.MinimapY) * display / 100f;
        min = Vector2.Clamp(min, Vector2.Zero, Vector2.Max(Vector2.Zero, display - new Vector2(side)));
        return (Round(min), side);
    }

    private void DrawMinimapDragHandle()
    {
        var (min, side) = MinimapRect();
        var display = Ui.DisplaySize;
        // After a resize the window keeps its old pixel position, which would read as a drag; move it to the map instead.
        var placed = _minimapPlaced || display != _miniLastDisplay;
        _minimapPlaced = false;
        _miniLastDisplay = display;
        Ui.SetNextWindowPos(min, placed ? Cond.Always : Cond.Appearing);
        Ui.SetNextWindowSize(new Vector2(side), Cond.Always);
        try
        {
            if (Ui.Begin("###areamap-minimap-drag", WindowFlags.NoDecoration | WindowFlags.NoBackground | WindowFlags.NoSavedSettings
                                                   | WindowFlags.NoFocusOnAppearing | WindowFlags.NoNav))
            {
                var p = Ui.WindowPos;
                if (!placed && Vector2.DistanceSquared(p, min) > 0.25f && display.X > 0 && display.Y > 0)
                {
                    // Same bounds as the map, so the frame cannot drift off it.
                    var c = Vector2.Clamp(p, Vector2.Zero, Vector2.Max(Vector2.Zero, display - new Vector2(side)));
                    _config.MinimapX = c.X / display.X * 100f;
                    _config.MinimapY = c.Y / display.Y * 100f;
                    if (c != p)
                        _minimapPlaced = true;
                    QueueSave();
                }
                ChaosGate.Draw.Rect(p, p + new Vector2(side), Colors.Accent, 0f, 1.5f, false);
                ChaosGate.Draw.Text(p + new Vector2(6f, 4f), Colors.Accent, "drag to move", Font.Body, 0f, false);
            }
        }
        finally
        {
            Ui.End();
        }
    }

    // Octagon with 45-degree cuts, inset from the square min..min+side; an inset moves the diagonals by the same distance.
    private static void Octagon(Span<Vector2> o, Vector2 min, float side, float cut, float inset)
    {
        var c = cut - inset * (2f - MathF.Sqrt(2f));
        float a = inset, b = side - inset;
        o[0] = min + new Vector2(a + c, a);
        o[1] = min + new Vector2(b - c, a);
        o[2] = min + new Vector2(b, a + c);
        o[3] = min + new Vector2(b, b - c);
        o[4] = min + new Vector2(b - c, b);
        o[5] = min + new Vector2(a + c, b);
        o[6] = min + new Vector2(a, b - c);
        o[7] = min + new Vector2(a, a + c);
    }

    private float FrameWidth(float side) =>
        MathF.Max(1f, MathF.Round(MathF.Max(3f, side * FrameShare) * Math.Clamp(_config.MinimapBorder, 25f, 100f) / 100f));

    // Capped at 2 x frame so a thin frame still covers the clip square's corners.
    private static float CutFor(float side, float frame) => MathF.Min(side * CutShare, 2f * frame);

    // Clip window over the inner square with the translucent back; the caller draws the map, then calls EndMinimap.
    private bool BeginMinimap(Vector2 min, float side, float alpha, out Vector2 innerMin, out Vector2 innerMax)
    {
        var t = FrameWidth(side);
        innerMin = min + new Vector2(t);
        innerMax = min + new Vector2(side - t);
        if (!BeginClip(innerMin, innerMax, _miniWindow))
            return false;
        // The back reaches one pixel under the frame so their soft edges do not leave a see-through line.
        Octagon(_oct, min, side, CutFor(side, t), MathF.Max(0f, t - 1f));
        ChaosGate.Draw.Polygon(_oct, MiniBack with { W = MiniBack.W * alpha });
        return true;
    }

    // The frame is one closed polyline on the host window, which sits in front of the clip window and hides the square's corners.
    private void EndMinimap(Vector2 min, float side, string? caption = null)
    {
        Ui.End();
        var t = FrameWidth(side);
        var cut = CutFor(side, t);
        var fade = _miniFade;
        Octagon(_oct, min, side, cut, (t + 1f) / 2f);
        var frame = !_link.Linked ? MiniFrame : _link.Background ?? Theme.Mix(_link.Accent, MiniFrame, 0.14f) with { W = 1f };
        var rim = _link.Linked ? _link.Accent with { W = 0.95f } : MiniRim;
        ChaosGate.Draw.Polyline(_oct, frame with { W = frame.W * fade }, t + 1f, true);
        Octagon(_oct, min, side, cut, 0.5f);
        ChaosGate.Draw.Polyline(_oct, rim with { W = rim.W * fade }, 1f, true);
        if (caption == null)
            return;
        // Small grey caption under the top edge, where the game puts its own label; shrunk to the inner width, skipped below 7 px.
        var avail = side - 2f * t - 4f;
        var size = Math.Clamp(MathF.Round(side * 0.075f), 8f, 18f);
        var w = CaptionWidth(caption, size);
        if (w > avail)
        {
            size = MathF.Floor(size * avail / w);
            if (size < 7f)
                return;
            w = CaptionWidth(caption, size);
            if (w > avail)
                return;
        }
        var p = Round(new Vector2(min.X + (side - w) / 2f, min.Y + t + 2f));
        ChaosGate.Draw.Text(p + new Vector2(1f, 1f), CaptionShadow with { W = CaptionShadow.W * fade }, caption, Font.Body, size);
        ChaosGate.Draw.Text(p, CaptionText with { W = CaptionText.W * fade }, caption, Font.Body, size);
    }

    private float CaptionWidth(string text, float size) => _canvas!.TextSize(text, false, size).X;

    // Two-tone arrowhead; dir is the screen direction it points.
    private void MiniArrow(Vector2 c, Vector2 dir, float r)
    {
        if (dir.LengthSquared() < 1e-6f)
            dir = new Vector2(0f, -1f);
        dir = Vector2.Normalize(dir);
        var n = new Vector2(-dir.Y, dir.X);
        var tip = c + dir * r * 1.15f;
        var left = c + (-dir * 0.8f + n * 0.78f) * r;
        var notch = c - dir * 0.35f * r;
        var right = c + (-dir * 0.8f - n * 0.78f) * r;
        _arrow[0] = tip;
        _arrow[1] = left;
        _arrow[2] = notch;
        var fade = _miniFade;
        ChaosGate.Draw.Polygon(_arrow.AsSpan(0, 3), ArrowLight with { W = fade });
        _arrow[1] = notch;
        _arrow[2] = right;
        ChaosGate.Draw.Polygon(_arrow.AsSpan(0, 3), ArrowDark with { W = fade });
        _arrow[0] = tip;
        _arrow[1] = left;
        _arrow[2] = notch;
        _arrow[3] = right;
        ChaosGate.Draw.Polyline(_arrow, ArrowEdge with { W = ArrowEdge.W * fade }, 1.2f, true);
    }

    // The client places a sprite's top-left at its cell's top-left corner (world (X + 1, Y), X mirrored) minus the anchor,
    // in minimap pixels of 4 per cell; texel columns are not mirrored.
    private void DrawStructures(in GridXform xf, float scale, ReadOnlySpan<Vector2> wraps, Vector2 imin, Vector2 imax, float alpha)
    {
        var k = scale / 4f;
        Vector4 shade = StructShade with { W = alpha }, body = StructBody with { W = alpha };
        foreach (var w in wraps)
        foreach (var st in _src.Structures)
        {
            var o = xf.ToScreen(new Vector2(st.CellX + 1, st.CellY) + w) - new Vector2(st.AnchorX, st.AnchorY) * k;
            if (o.X > imax.X || o.Y > imax.Y || o.X + st.W * k < imin.X || o.Y + st.H * k < imin.Y)
                continue;
            foreach (var r in _src.Shape(st))
            {
                var lo = Vector2.Max(Round(o + new Vector2(r.X0, r.Y0) * k), imin);
                var hi = Vector2.Min(Round(o + new Vector2(r.X1, r.Y1) * k), imax);
                if (lo.X >= hi.X || lo.Y >= hi.Y)
                    continue;
                ChaosGate.Draw.RectFilled(lo, hi, r.Tone == 0 ? shade : body, 0f, false);
            }
        }
    }

    // Exits keep the map's exit colour in both looks, as the game's map marks them in red.
    private Vector4 MiniCell(byte v, float alpha)
    {
        if (_config.MinimapMapColours)
            return CellColor(v, alpha);
        if (v == 2)
            return Col(_config.Special2Color, alpha);
        var c = v switch { 3 => MiniSpecial3, 4 => MiniSpecial4, _ => MiniWalk };
        return c with { W = c.W * alpha };
    }

    // Field and dungeon corner view; dir is the player's screen direction.
    private void RenderMiniGrid(GridMesh? mesh, ContourSet? contours, Vector2 player, Vector2 dir, float viewCells, bool field,
        List<MapIcon> icons, List<PlayerMark> players, Vector2 min, float side, double time, string? caption)
    {
        var opacity = Math.Clamp(_config.MinimapOpacity, 0.1f, 1f);
        var alpha = opacity * _miniFade;
        if (!BeginMinimap(min, side, alpha, out var imin, out var imax))
        {
            Ui.End();
            return;
        }
        var inner = imax.X - imin.X;
        var centre = (imin + imax) / 2f;
        var scale = inner / viewCells * Math.Clamp(_config.MinimapZoom, 1f, 4f);
        var xf = new GridXform(centre, player, scale);
        var unit = field ? FieldUnit : DungeonUnit;
        var lineW = MathF.Max(1f, side / 160f);

        // Contours only in the Overall Map; Default keeps the game's own look.
        if (field && contours != null && _src.FieldMode == 1)
        {
            var halfCells = inner / 2f / scale + 4f / scale;
            DrawContours(contours, imin, imax, player, halfCells, true, xf, MiniLow with { W = MiniLow.W * alpha },
                MiniHigh with { W = MiniHigh.W * alpha }, lineW * 0.75f, 1f);
        }
        else if (mesh != null)
        {
            foreach (var r in mesh.Rects)
            {
                var a = xf.ToScreen(new Vector2(r.X0, r.Y0));
                var b = xf.ToScreen(new Vector2(r.X1, r.Y1));
                var lo = Round(Vector2.Max(Vector2.Min(a, b), imin));
                var hi = Round(Vector2.Min(Vector2.Max(a, b), imax));
                if (lo.X >= hi.X || lo.Y >= hi.Y)
                    continue;
                ChaosGate.Draw.RectFilled(lo, hi, MiniCell(r.Value, alpha), 0f, false);
            }
            var lx = xf.Lines(Vector2.Zero);
            var wall = _config.MinimapMapColours ? Col(_config.OutlineColor, alpha) : MiniWall with { W = MiniWall.W * alpha };
            // A wall wider than a quarter cell would cover a 1-cell corridor.
            var wallW = Math.Clamp(scale * 0.25f, 0.75f, lineW);
            for (var i = 0; i < mesh.Outlines.Count; i++)
                Stroke.Draw(mesh.Outlines, i, lx, wallW, wall, imin, imax, exact: true);
        }

        var halfView = inner / 2f / scale + 2f;
        ReadOnlySpan<Vector2> wraps = field ? _wrapBuf.AsSpan(0, VisibleWraps(player, halfView)) : NoWrap;
        var ia = MathF.Min(1f, opacity + 0.15f) * _miniFade;
        if (field && _src.FieldMode == 0 && _src.StructuresValid)
            DrawStructures(xf, scale, wraps, imin, imax, ia * StructAlpha);
        var pad = new Vector2(side * 0.05f);
        if (_config.ShowIcons)
        {
            var isz = MathF.Max(3.5f, side * 0.032f) * IconScale;
            Icons.StairWords = _config.StairWords;
            Icons.NewStyle = _config.IconStyle == 1;
            Icons.ArtStyle = _config.IconStyle == 2;
            foreach (var w in wraps)
            foreach (var ic in icons)
            {
                var p = xf.ToScreen(ic.World / unit + w);
                if (p.X < imin.X - pad.X || p.Y < imin.Y - pad.Y || p.X > imax.X + pad.X || p.Y > imax.Y + pad.Y)
                    continue;
                Icons.Draw(p, ic.Kind, isz, field, ia, time);
            }
        }
        var msz = MathF.Max(3f, side * 0.035f) * ArrowScale;
        foreach (var w in wraps)
        foreach (var pm in players)
        {
            if (pm.Slot < 0 ? !_config.ShowOtherPlayers : !_config.ShowParty)
                continue;
            var p = xf.ToScreen(pm.World / unit + w);
            if (p.X < imin.X - pad.X || p.Y < imin.Y - pad.Y || p.X > imax.X + pad.X || p.Y > imax.Y + pad.Y)
                continue;
            Icons.MateArrow(p, HeadingDir(pm.Heading), msz, pm.Slot, ia);
        }
        MiniArrow(centre, dir, MathF.Max(4f, side * 0.05f) * ArrowScale);
        EndMinimap(min, side, caption);
    }

    // Town corner view: the street image, darker outline, place icons and party arrows; dir is the screen direction.
    private void RenderMiniTown(TownMap? map, TownFill? fill, Vector2 player, Vector2 dir, float viewUnits,
        List<(Vector2 World, int Glyph)> icons, List<PlayerMark> mates, Vector2 min, float side, string? caption)
    {
        var opacity = Math.Clamp(_config.MinimapOpacity, 0.1f, 1f);
        var alpha = opacity * _miniFade;
        if (!BeginMinimap(min, side, alpha, out var imin, out var imax))
        {
            Ui.End();
            return;
        }
        var inner = imax.X - imin.X;
        var centre = (imin + imax) / 2f;
        var scale = inner / Math.Max(viewUnits, 1000f) * Math.Clamp(_config.MinimapZoom, 1f, 4f);
        var lx = new LineXform(player, centre, new Vector2(scale, -scale));
        if (map != null)
        {
            if (_config.TownFloors && fill != null && fill.Map == map)
                DrawTownFill(fill, lx, imin, imax, MiniWalk with { W = MiniWalk.W * alpha });
            var wall = MiniWall with { W = MiniWall.W * alpha };
            var w = MathF.Max(1f, side / 140f);
            for (var i = 0; i < map.Outline.Count; i++)
                Stroke.Draw(map.Outline, i, lx, w, wall, imin, imax);
        }
        var ia = MathF.Min(1f, opacity + 0.15f) * _miniFade;
        var pad = new Vector2(side * 0.05f);
        if (_config.ShowIcons)
        {
            var isz = MathF.Max(3.5f, side * 0.036f) * IconScale;
            foreach (var (world, glyph) in icons)
            {
                var p = lx.Apply(world);
                if (p.X < imin.X - pad.X || p.Y < imin.Y - pad.Y || p.X > imax.X + pad.X || p.Y > imax.Y + pad.Y)
                    continue;
                Icons.TownGlyph(p, glyph, isz, ia);
            }
        }
        if (_config.ShowParty)
        {
            var msz = MathF.Max(3f, side * 0.035f) * ArrowScale;
            foreach (var pm in mates)
            {
                var p = lx.Apply(pm.World);
                if (p.X < imin.X - pad.X || p.Y < imin.Y - pad.Y || p.X > imax.X + pad.X || p.Y > imax.Y + pad.Y)
                    continue;
                var md = _mateDir.TryGetValue(pm.Id, out var d) ? d : new Vector2(0f, 1f);
                Icons.MateArrow(p, new Vector2(md.X, -md.Y), msz, pm.Slot, ia);
            }
        }
        MiniArrow(centre, dir, MathF.Max(4f, side * 0.05f) * ArrowScale);
        EndMinimap(min, side, caption);
    }

    // Town view width of the game's minimap window; sx is the town's texture pixels per 100 world units.
    private float MiniTownUnits()
    {
        var sx = _src.TownScale.X;
        return float.IsFinite(sx) && sx > 0.1f ? MiniTownPixels * 100f / sx : _config.TownViewUnits;
    }
}
