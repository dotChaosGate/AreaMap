using System.Numerics;
using System.Text;
using ChaosGate;

namespace AreaMap;

// Developer tools: change log, readout window, minimap image dump.
public sealed partial class Plugin
{
    private string _dumpResult = "";
    private string _lastLogged = "";
    private int _logStamp;
    private (int Others, int Party) _playersLogged = (-1, -1);
    private int _countCacheValue;
    private int _countCacheVersion = -1;

    private void LogPlayers()
    {
        if (!_config.LogChanges)
            return;
        var party = 0;
        foreach (var p in _src.OtherPlayers)
            if (p.Slot >= 0)
                party++;
        var now = (_src.OtherPlayers.Count - party, party);
        if (now == _playersLogged)
            return;
        _playersLogged = now;
        _ctx.Log.Info($"players: {now.Item1} other, {now.Item2} party ({_src.Scene})");
    }

    private void LogChanges()
    {
        if (!_config.LogChanges)
            return;
        var s = _src;
        var stamp = HashCode.Combine(s.Scene, s.TagRaw, s.Floor, s.Room, s.HasMap, s.PaintedMask, s.GridVersion,
            HashCode.Combine(s.RevealFlag, s.FieldReveal, s.FieldMode, s.DungeonMode, s.WatchStatus, s.FieldTexLen, s.Icons.Count,
                HashCode.Combine(s.Tracer, s.ToggleGate, s.TownIndex, s.TownMode, s.TownIcons.Count, s.TownWatchStatus, s.TownSkipped)));
        if (stamp == _logStamp)
            return;
        _logStamp = stamp;
        var line = s.Scene switch
        {
            Scene.Dungeon => $"dungeon tag={s.TagRaw} floor={s.Floor} room={s.Room} hasMap={s.HasMap} painted=0x{s.PaintedMask:X4} cells={(s.DungeonGridValid ? CountNonZero() : -1)} icons={IconSummary()} entries={s.IconEntries} tracer={s.Tracer} style={s.FloorStyle} reveal={s.RevealFlag} mode={s.DungeonMode} gate=0x{s.ToggleGate:X2}",
            Scene.Field => $"field tag={s.TagRaw} tex={s.FieldTexLen} pal={s.FieldPalLen} grid={(s.FieldGridValid ? "ok" : "no")} icons={IconSummary()} reveal={s.RevealFlag}/{s.FieldReveal} mode={s.FieldMode} gate=0x{s.ToggleGate:X2}",
            Scene.Town => $"town index={s.TownIndex} T=0x{s.T:X} pos=({s.Pos.X:F0},{s.Pos.Y:F0},{s.Pos.Z:F0}) heading={s.Heading:F2} mode={s.TownMode} gate=0x{s.ToggleGate:X2} scale=({s.TownScale.X},{s.TownScale.Y}) off=({s.TownOffset.X},{s.TownOffset.Y}) base=({s.TownBase.X},{s.TownBase.Y}) icons=[{TownIconSummary()}] map={TownStatus()}",
            _ => $"no map (tag={s.TagRaw}, {s.WatchStatus}; town {s.TownWatchStatus}{(s.TownSkipped ? ", town minimap skipped by the game" : "")})",
        };
        if (line == _lastLogged)
            return;
        _lastLogged = line;
        _ctx.Log.Info($"{line} S=0x{s.S:X} pos=({s.Pos.X:0},{s.Pos.Y:0},{s.Pos.Z:0}) heading={s.Heading:0.###} frame={s.SimFrame}");
    }

    private string IconSummary()
    {
        if (_src.Icons.Count == 0)
            return "0";
        Span<int> counts = stackalloc int[(int)IconKind.Lake + 1];
        foreach (var ic in _src.Icons)
            counts[(int)ic.Kind]++;
        var sb = new StringBuilder();
        for (var k = 0; k < counts.Length; k++)
            if (counts[k] > 0)
                sb.Append(sb.Length > 0 ? "," : "").Append((IconKind)k).Append(':').Append(counts[k]);
        return sb.ToString();
    }

    private string TownIconSummary()
    {
        var sb = new StringBuilder();
        foreach (var i in _src.TownIcons)
            sb.Append(sb.Length > 0 ? " " : "").Append($"g{i.Glyph}@{i.Tex.X:F0},{i.Tex.Y:F0}");
        return sb.ToString();
    }

    private int CountNonZero()
    {
        if (_src.GridVersion == _countCacheVersion)
            return _countCacheValue;
        var n = 0;
        foreach (var b in _src.DungeonGrid)
            if (b != 0)
                n++;
        _countCacheVersion = _src.GridVersion;
        _countCacheValue = n;
        return n;
    }

    private void DrawDiagnosticWindow()
    {
        Ui.SetNextWindowPos(new Vector2(12f, 140f), Cond.FirstUseEver);
        Ui.SetNextWindowBgAlpha(0.75f);
        var open = true;
        try
        {
            if (Ui.Begin("Area Map readout###areamap-diag", ref open, WindowFlags.AlwaysAutoResize | WindowFlags.NoFocusOnAppearing | WindowFlags.NoSavedSettings))
                DiagnosticBody();
        }
        finally
        {
            Ui.End();
        }
        if (!open)
        {
            _config.DiagnosticWindow = false;
            QueueSave();
        }
    }

    private void DiagnosticBody()
    {
        var s = _src;
        Ui.TextDisabled($"client {_ctx.Game.ClientVersion} (mapped {GameSource.BuildPinned})");
        Ui.Text($"watch: {s.WatchStatus}");
        Ui.Text($"town watch: {s.TownWatchStatus}{(s.TownSkipped ? "  (town minimap skipped by the game)" : "")}");
        Ui.Text($"hits {s.Hits}   sim frame {s.SimFrame}");
        Ui.TextColored(Colors.Accent, $"scene: {s.Scene} (tag {s.TagRaw})   S 0x{s.S:X}");
        Ui.Text($"pos {s.Pos.X:0.0} {s.Pos.Y:0.0} {s.Pos.Z:0.0}  w {s.Pos.W:0.##}");
        Ui.Text($"heading {s.Heading:0.000} ({s.Heading * 180f / MathF.PI:0}°)");
        Ui.Text($"reveal flag {s.RevealFlag}   field reveal {s.FieldReveal}   toggle gate 0x{s.ToggleGate:X2}");
        if (s.Scene == Scene.Dungeon)
        {
            Ui.Text($"floor {s.Floor}  room {s.Room}  has map {s.HasMap}  floors {s.FloorCount}");
            Ui.Text($"painted 0x{s.PaintedMask:X4}  raster {s.RasterLen}  borrow {s.Borrow}");
            Ui.Text($"explored cells {(s.DungeonGridValid ? CountNonZero().ToString() : "n/a")}  dungeon mode {s.DungeonMode}");
            Ui.Text($"player cell {s.Pos.X / DungeonUnit:0.0}, {s.Pos.Y / DungeonUnit:0.0}");
            Ui.Text($"icons {s.Icons.Count} (object map {s.IconEntries})  tracer {s.Tracer}  floor style {s.FloorStyle}  palette {s.DungeonPaletteValid}");
        }
        else if (s.Scene == Scene.Field)
        {
            Ui.Text($"texture {s.FieldTexLen}  palette {s.FieldPalLen}  grid {(s.FieldGridValid ? "ok" : "no")}");
            Ui.Text($"field mode {s.FieldMode}  player cell {s.Pos.X / FieldUnit:0.0}, {s.Pos.Y / FieldUnit:0.0}");
            Ui.Text($"icons {s.Icons.Count}  structures: {(s.StructuresValid ? "" : "not shown, ")}{s.StructureStatus}");
            foreach (var ic in s.Icons)
                if (ic.Kind == IconKind.Landmark)
                    Ui.Text($"landmark cell {ic.World.X / FieldUnit:0}, {ic.World.Y / FieldUnit:0}");
        }
        else if (s.Scene == Scene.Town)
        {
            Ui.Text($"town index {s.TownIndex}  town mode {s.TownMode}  T 0x{s.T:X}");
            Ui.Text($"scale {s.TownScale.X:0.###}, {s.TownScale.Y:0.###}  offset {s.TownOffset.X:0}, {s.TownOffset.Y:0}  base {s.TownBase.X:0}, {s.TownBase.Y:0}");
            Ui.Text($"place icons {s.TownIcons.Count}: {TownIconSummary()}");
            Ui.Text($"party members {s.OtherPlayers.Count}");
            Ui.Text($"layout: {TownStatus()}");
            var map = _town;
            if (map != null && map.Index == s.TownIndex)
                Ui.Text($"painted markers {map.Dots.Count}  snapped icons {_snapped.Count}");
        }
        Ui.TextDisabled($"{_canvas?.LastCalls ?? 0} line and icon calls last frame");
        if (Ui.SmallButton("Save minimap image for checking"))
            _dumpResult = s.DumpTexture(Path.Combine(_ctx.ConfigDirectory, "dumps"));
        if (_dumpResult.Length > 0)
        {
            Ui.SameLine();
            Ui.TextDisabled(_dumpResult);
        }
    }
}
