using System.Numerics;
using ChaosGate;

namespace AreaMap;

// Field and dungeon maps.
public sealed partial class Plugin
{
    private const float DungeonUnit = 300f, FieldUnit = 600f;
    // Arrow angle = heading - 90 degrees, then the map's X mirror.
    private const float HeadingOffset = -90f * MathF.PI / 180f;
    private const int MaxContourLevels = 16;

    private readonly GridMesh _dungeonMesh = new();
    // Built on the warm-up thread; only the settings preview uses it.
    private readonly Lazy<GridMesh> _previewMesh = new(BuildPreview, LazyThreadSafetyMode.PublicationOnly);
    private volatile ContourSet _contours = new();
    private ulong _contoursKey;
    private int _contoursBusy;
    private int _dungeonGridFor = -1, _fieldGridFor = -1, _fieldLevelsFor = -1;
    private readonly Vector2[] _wrapBuf = new Vector2[9];
    private readonly Vector4[] _levelCol = new Vector4[MaxContourLevels + 1];
    private readonly float[] _levelThick = new float[MaxContourLevels + 1];
    private static readonly Vector2[] NoWrap = { Vector2.Zero };
    private static readonly List<PlayerMark> NoPlayers = new();
    private string _floorLabel = "";
    private int _floorLabelFor = int.MinValue;

    private static readonly List<MapIcon> PreviewIcons = new()
    {
        new(new Vector2(30.5f, 26f) * DungeonUnit, IconKind.Chest),
        new(new Vector2(50f, 30f) * DungeonUnit, IconKind.Portal),
        new(new Vector2(12f, 12f) * DungeonUnit, IconKind.StairsDown),
        new(new Vector2(50f, 25f) * DungeonUnit, IconKind.Spring),
        new(new Vector2(31f, 51f) * DungeonUnit, IconKind.GreenChest),
    };

    // Cell space to screen. The client's minimap mirrors X and never rotates.
    private readonly struct GridXform
    {
        private readonly Vector2 _centre, _origin;
        private readonly float _scale;

        public GridXform(Vector2 centre, Vector2 player, float scale)
        {
            _centre = centre;
            _origin = Mirror(player);
            _scale = scale;
        }

        public Vector2 ToScreen(Vector2 cell) => _centre + (Mirror(cell) - _origin) * _scale;

        public LineXform Lines(Vector2 wrap) => new(Mirror(_origin) - wrap, _centre, new Vector2(-_scale, _scale));

        public static Vector2 Mirror(Vector2 p) => new(-p.X, p.Y);
    }

    private void DrawDungeon()
    {
        if (!_src.DungeonGridValid)
            return;
        if (_src.GridVersion != _dungeonGridFor)
        {
            _dungeonGridFor = _src.GridVersion;
            _dungeonMesh.Rebuild(_src.DungeonGrid, GameSource.DungeonCells, GameSource.DungeonCells);
        }
        var player = new Vector2(_src.Pos.X, _src.Pos.Y) / DungeonUnit;
        var label = FloorLabel();
        if (BeginCanvas())
        {
            if (_frameShown)
                RenderGrid(_dungeonMesh, player, _src.Heading, _config.DungeonViewCells, false, label, _src.Icons, _src.OtherPlayers);
            else
            {
                var (min, side) = MinimapRect();
                RenderMiniGrid(_dungeonMesh, null, player, HeadingDir(_src.Heading), _config.MinimapDungeonCells, false, _src.Icons, _src.OtherPlayers,
                    min, side, _ctx.Game.Time, null);
            }
        }
        Ui.End();
    }

    // Runs every field frame, drawn or not, so the lines are ready before the corner fades in.
    private void EnsureFieldContours()
    {
        if (!_src.FieldGridValid)
            return;
        var levels = Math.Clamp(_config.ContourLevels, 2, MaxContourLevels);
        if ((_src.GridVersion != _fieldGridFor || levels != _fieldLevelsFor) && Volatile.Read(ref _contoursBusy) == 0)
        {
            _fieldGridFor = _src.GridVersion;
            _fieldLevelsFor = levels;
            RebuildContours(levels);
        }
    }

    // Lines exist and were built from the current field grid; a build still running for an older grid does not count.
    private bool FieldContoursReady() =>
        _fieldGridFor == _src.GridVersion && _contours is { Lines.Count: > 0 } c && c.Key == _contoursKey;

    private void DrawField()
    {
        if (!_src.FieldGridValid)
            return;
        var player = new Vector2(_src.Pos.X, _src.Pos.Y) / FieldUnit;
        var viewCells = _config.FieldOverall ? GameSource.FieldCells : _config.FieldViewCells;
        var label = _config.FieldOverall ? "Overall Map" : "Field";
        if (BeginCanvas())
        {
            if (_frameShown)
                RenderGrid(null, player, _src.Heading, viewCells, true, label, _src.Icons, _src.OtherPlayers);
            else
            {
                // Field minimap mode 1 is the Overall Map.
                var (min, side) = MinimapRect();
                RenderMiniGrid(null, _contours, player, HeadingDir(_src.Heading), _src.FieldMode == 1 ? GameSource.FieldCells : MiniFieldCells,
                    true, _src.Icons, _src.OtherPlayers, min, side, _ctx.Game.Time, _src.FieldMode == 1 ? "Overall Map" : "Default Map");
            }
        }
        Ui.End();
    }

    // Built on a worker; the old field's lines are hidden until the new ones are ready.
    private void RebuildContours(int levels)
    {
        var key = ContourSet.KeyFor(_src.FieldGrid, levels);
        if (key == _contoursKey)
            return;
        _contoursKey = key;
        _contours = new ContourSet();
        var cells = (byte[])_src.FieldGrid.Clone();
        Volatile.Write(ref _contoursBusy, 1);
        Task.Run(() =>
        {
            try
            {
                var set = new ContourSet();
                set.Rebuild(cells, GameSource.FieldCells, levels);
                _contours = set;
            }
            catch (Exception ex)
            {
                _ctx.Log.Error(ex, "field contour build failed");
            }
            finally
            {
                Volatile.Write(ref _contoursBusy, 0);
            }
        });
    }

    private void DrawPreview()
    {
        if (BeginCanvas())
            RenderGrid(_previewMesh.Value, new Vector2(30.5f, 30.5f), 0.7f, _config.DungeonViewCells, false, "Preview", PreviewIcons, NoPlayers);
        Ui.End();
    }

    // Style 8/9 is the surface floor in front of a dungeon (Spring in place of the UP stairs), not a basement.
    private string FloorLabel()
    {
        var surface = (_src.FloorStyle & 0xFE) == 8;
        var key = _src.Floor * 2 + (surface ? 1 : 0);
        if (key != _floorLabelFor)
        {
            _floorLabelFor = key;
            _floorLabel = surface ? $"~{_src.Floor + 1}F~" : $"~B{_src.Floor + 1}F~";
        }
        return _floorLabel;
    }

    private void RenderGrid(GridMesh? mesh, Vector2 player, float heading, float viewCells, bool field, string label,
        List<MapIcon> icons, List<PlayerMark> players)
    {
        var view = MapView();
        var side = view.Side;
        var centre = view.Centre;
        var half = new Vector2(side / 2f);
        var min = centre - half;
        var max = centre + half;
        var scale = side / Math.Max(viewCells, 4f) * Math.Clamp(view.Zoom, 0.1f, 20f);
        var alpha = Math.Clamp(view.Alpha, 0.05f, 1f);
        var unit = field ? FieldUnit : DungeonUnit;
        var xf = new GridXform(centre, player, scale);

        if (view.Frame)
            ChaosGate.Draw.Rect(min, max, Col(_config.OutlineColor, alpha * 0.5f), 4f, 1f, false);

        var halfCells = side / 2f / scale + 8f / scale;
        ReadOnlySpan<Vector2> wraps = field && _config.FieldWrap
            ? _wrapBuf.AsSpan(0, VisibleWraps(player, halfCells))
            : NoWrap;
        if (field)
            DrawFieldContours(min, max, player, halfCells, _config.FieldWrap, xf, alpha);
        else if (mesh != null)
            DrawDungeonCells(mesh, min, max, xf, scale, alpha);

        if (_config.ShowIcons)
        {
            var isz = Math.Clamp(_config.IconSize, 2f, 24f);
            Icons.StairWords = _config.StairWords;
            Icons.NewStyle = _config.IconStyle == 1;
            Icons.ArtStyle = _config.IconStyle == 2;
            var ia = MathF.Min(1f, alpha + 0.2f);
            foreach (var w in wraps)
            foreach (var ic in icons)
            {
                var p = xf.ToScreen(ic.World / unit + w);
                if (p.X < min.X || p.Y < min.Y || p.X > max.X || p.Y > max.Y)
                    continue;
                Icons.Draw(p, ic.Kind, isz, field, ia, _ctx.Game.Time);
            }
        }

        var msz = Math.Clamp(_config.ArrowSize, 4f, 30f) * 0.8f;
        foreach (var w in wraps)
        foreach (var pm in players)
        {
            if (pm.Slot < 0 ? !_config.ShowOtherPlayers : !_config.ShowParty)
                continue;
            var p = xf.ToScreen(pm.World / unit + w);
            if (p.X < min.X || p.Y < min.Y || p.X > max.X || p.Y > max.Y)
                continue;
            Icons.MateArrow(p, HeadingDir(pm.Heading), msz, pm.Slot, MathF.Min(1f, alpha + 0.25f));
        }
        Icons.PlayerArrow(centre, HeadingDir(heading), Math.Clamp(_config.ArrowSize, 4f, 30f), field,
            MathF.Min(1f, alpha + 0.25f), _ctx.Game.Time);

        if (_config.ShowLabel && label.Length > 0)
            DrawMapLabel(view, min, label, alpha);
    }

    private static Vector2 Round(Vector2 p) => new(MathF.Round(p.X), MathF.Round(p.Y));

    private static Vector2 HeadingDir(float h)
    {
        var rad = h + HeadingOffset;
        return GridXform.Mirror(new Vector2(MathF.Cos(rad), MathF.Sin(rad)));
    }

    private static void DrawMapLabel(View view, Vector2 min, string label, float alpha)
    {
        var lsize = Icons.Canvas.TextSize(label, true);
        var y = min.Y - lsize.Y / 2f - 4f;
        Icons.OutlinedText(new Vector2(view.Centre.X, y), label, new Vector4(1f, 1f, 1f, 1f), MathF.Min(1f, alpha + 0.2f), true);
    }

    // The field is an 80-cell torus drawn as up to 9 copies; keeps those that reach within halfCells of the player.
    private int VisibleWraps(Vector2 player, float halfCells)
    {
        const float n = GameSource.FieldCells;
        var lo = Vector2.Zero;
        var hi = new Vector2(n + 1f);
        var count = 0;
        for (var y = -1; y <= 1; y++)
            for (var x = -1; x <= 1; x++)
            {
                var w = new Vector2(x * n, y * n);
                if (w.X + hi.X < player.X - halfCells || w.X + lo.X > player.X + halfCells
                    || w.Y + hi.Y < player.Y - halfCells || w.Y + lo.Y > player.Y + halfCells)
                    continue;
                _wrapBuf[count++] = w;
            }
        return count;
    }

    private void DrawDungeonCells(GridMesh mesh, Vector2 min, Vector2 max, GridXform xf, float scale, float alpha)
    {
        // A line wider than a quarter cell would cover a 1-cell corridor.
        var cap = MathF.Max(0.75f, scale * 0.25f);
        var lineT = MathF.Min(Math.Clamp(_config.LineThickness, 0.5f, 8f), cap);
        if (_config.FillCells)
        {
            // Whole-pixel corners take ImGui's unsmoothed rect path, so neighbouring rects meet without a seam.
            foreach (var r in mesh.Rects)
            {
                var a = xf.ToScreen(new Vector2(r.X0, r.Y0));
                var b = xf.ToScreen(new Vector2(r.X1, r.Y1));
                var lo = Round(Vector2.Max(Vector2.Min(a, b), min));
                var hi = Round(Vector2.Min(Vector2.Max(a, b), max));
                if (lo.X >= hi.X || lo.Y >= hi.Y)
                    continue;
                ChaosGate.Draw.RectFilled(lo, hi, CellColor(r.Value, alpha), 0f, false);
            }
        }

        if (_config.EmphasisePassages)
        {
            var pa = MathF.Min(1f, alpha + 0.2f);
            var pc = CellColor(2, pa) with { W = pa };
            foreach (var r in mesh.Rects)
            {
                if (r.Value != 2)
                    continue;
                var a = xf.ToScreen(new Vector2(r.X0, r.Y0));
                var b = xf.ToScreen(new Vector2(r.X1, r.Y1));
                var lo = Round(Vector2.Min(a, b));
                var hi = Round(Vector2.Max(a, b));
                if (lo.X < min.X || lo.Y < min.Y || hi.X > max.X || hi.Y > max.Y)
                    continue;
                ChaosGate.Draw.RectFilled(lo, hi, pc, 0f, false);
                ChaosGate.Draw.Rect(lo, hi, pc, 0f, lineT, false);
            }
        }

        if (_config.Outline)
        {
            var c = Col(_config.OutlineColor, alpha);
            var lx = xf.Lines(Vector2.Zero);
            for (var i = 0; i < mesh.Outlines.Count; i++)
                Stroke.Draw(mesh.Outlines, i, lx, lineT, c, min, max, exact: true);
        }
    }

    // Line art in the manner of an automap: one thin iso-line per height level, brighter and heavier uphill.
    // Each line is drawn in every 80-cell copy that reaches the view; without wrap, only the copies over the grid,
    // cut at its edges, so a line leaving one side comes back on the other.
    private void DrawFieldContours(Vector2 min, Vector2 max, Vector2 player, float halfCells, bool wrap, GridXform xf,
        float alpha)
    {
        if (BeginClip(min, max))
            DrawContours(_contours, min, max, player, halfCells, wrap, xf, Col(_config.ContourLowColor, alpha),
                Col(_config.ContourHighColor, alpha), Math.Clamp(_config.FieldLineWidth, 0.5f, 8f) * 0.7f, 1.6f);
        Ui.End();
    }

    // Lines from low to high colour; each gets a dark edge underWiden wider, all edges drawn before any line.
    private void DrawContours(ContourSet set, Vector2 min, Vector2 max, Vector2 player, float halfCells, bool wrap, GridXform xf,
        Vector4 low, Vector4 high, float baseT, float underWiden)
    {
        {
            var levels = Math.Clamp(set.Levels, 1, MaxContourLevels);
            for (var l = 1; l <= levels; l++)
            {
                var t = levels == 1 ? 1f : (l - 1) / (float)(levels - 1);
                _levelCol[l] = Vector4.Lerp(low, high, t);
                _levelThick[l] = baseT * (0.8f + 0.8f * t);
            }
            const float n = GameSource.FieldCells;
            var reach = MathF.Min(halfCells, 1.5f * n);
            var boxLo = wrap ? player - new Vector2(reach) : Vector2.Zero;
            var boxHi = wrap ? player + new Vector2(reach) : new Vector2(n);
            Vector2 gridMin = min, gridMax = max;
            if (!wrap)
            {
                var lx0 = xf.Lines(Vector2.Zero);
                var g0 = lx0.Apply(Vector2.Zero);
                var g1 = lx0.Apply(new Vector2(n));
                gridMin = Vector2.Max(Vector2.Min(g0, g1), min);
                gridMax = Vector2.Min(Vector2.Max(g0, g1), max);
            }
            // All dark edges first, so no edge darkens a line drawn before it.
            var lines = set.Lines;
            var passes = wrap || (gridMin.X < gridMax.X && gridMin.Y < gridMax.Y) ? 2 : 0;
            for (var pass = 0; pass < passes; pass++)
                for (var i = 0; i < lines.Count; i++)
                {
                    var line = lines[i];
                    var level = Math.Clamp(line.Tag, 1, levels);
                    var c = _levelCol[level];
                    var width = pass == 0 ? _levelThick[level] + underWiden : _levelThick[level];
                    var col = pass == 0 ? new Vector4(0.05f, 0.03f, 0.01f, c.W * 0.55f) : c;
                    // Stroke cuts exactly at the grid when its clip rectangle is the grid grown by its own pad.
                    var pad = new Vector2(width + 1f);
                    var (kx0, kx1, ky0, ky1) = ContourSet.Copies(line.Min, line.Max, boxLo, boxHi, n);
                    for (var ky = ky0; ky <= ky1; ky++)
                        for (var kx = kx0; kx <= kx1; kx++)
                        {
                            var lx = xf.Lines(new Vector2(kx * n, ky * n));
                            if (wrap)
                                Stroke.Draw(lines, i, lx, width, col, min, max);
                            else
                                Stroke.Draw(lines, i, lx, width, col, gridMin - pad, gridMax + pad, exact: true);
                        }
                }
        }
    }

    private Vector4 CellColor(byte v, float alpha)
    {
        if (_config.UseGameColours && _src.DungeonPaletteValid && v <= 4)
        {
            var c = _src.DungeonPalette[v];
            return c with { W = MathF.Max(c.W, 0.5f) * alpha };
        }
        return v switch
        {
            2 => Col(_config.Special2Color, alpha),
            3 => Col(_config.Special3Color, alpha),
            4 => Col(_config.Special4Color, alpha),
            _ => Col(_config.FloorColor, alpha),
        };
    }

    private static GridMesh BuildPreview()
    {
        const int n = 60;
        var cells = new byte[n * n];
        void Room(int x, int y, int w, int h, byte v = 1)
        {
            for (var j = y; j < y + h; j++)
                for (var i = x; i < x + w; i++)
                    cells[j * n + i] = v;
        }
        Room(24, 24, 13, 13);
        Room(37, 29, 9, 3);
        Room(46, 25, 10, 11);
        Room(29, 37, 3, 9);
        Room(25, 46, 12, 10);
        Room(8, 8, 12, 12);
        Room(19, 19, 6, 3);
        Room(48, 28, 3, 3, 3);
        var mesh = new GridMesh();
        mesh.Rebuild(cells, n, n);
        return mesh;
    }
}
