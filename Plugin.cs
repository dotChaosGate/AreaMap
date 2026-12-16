using System.Numerics;
using ChaosGate;

namespace AreaMap;

public sealed partial class Plugin : IChaosPlugin
{
    private const uint WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
    private const double R3Window = 0.35;

    private PluginContext _ctx = null!;
    private Config _config = new();
    private StyleLink _link = null!;
    private OverlayCanvas? _canvas;
    private GameSource _src = null!;
    private readonly Pad _pad = new();
    private volatile bool _shown;
    // _shown read once per frame: the key handler may flip it mid-frame on the window thread.
    private bool _frameShown;
    private volatile bool _capturing;
    private bool _previewInSettings;
    private bool _unloading;
    private readonly object _artLock = new();
    private double _saveDue = -1;
    private readonly object _saveLock = new();
    private uint _lastMode = uint.MaxValue;
    // Big map state saved while a game menu hides the map.
    private bool _menuHold, _shownBeforeMenu;
    private double _r3PendingUntil;
    private Scene _lastScene;
    private double _modeChangedAt = double.NegativeInfinity;
    private JitWarm? _warm;
    private volatile string _artStatus = "";
    private LayoutCheck _layout = null!;

    public bool HasSettings => true;

    public void Initialize(PluginContext context)
    {
        _ctx = context;
        _config = context.LoadConfig<Config>();
        _link = new StyleLink(context);
        _config.FillMissing();
        _src = new GameSource(context);
        _layout = new LayoutCheck(context);
        Icons.Canvas = _canvas = new OverlayCanvas();
        _watchdog = new PatchWatchdog(context);
        _miniPatch = new MinimapPatch(context, _watchdog);
        context.WindowMessage += OnWindowMessage;
        if (!_ctx.Game.ClientVersion.StartsWith(GameSource.BuildPinned))
            _ctx.Log.Info($"client {_ctx.Game.ClientVersion}, mapped on {GameSource.BuildPinned}; each part runs only while its signatures resolve");
        LoadArt();
        _warm = JitWarm.Start(() =>
        {
            _ = _previewMesh.Value;
            StyleLink.Warm();
        });
    }

    // Without art, the Pictures style draws Classic icons.
    private void LoadArt()
    {
        var own = ArtIcons.MapPath(_config.ArtMap, _ctx.ConfigDirectory);
        var bundled = ArtIcons.BundledMap(_ctx.Manifest.Directory);
        Task.Run(() =>
        {
            var art = ArtIcons.LoadOwnOrBundled(own, bundled, _ctx.Log.Info, out var status);
            lock (_artLock)
            {
                if (_unloading)
                {
                    art?.Dispose();
                    return;
                }
                Icons.Art = art;
                Icons.ArtStyle = _config.IconStyle == 2;
                _artStatus = status;
            }
        });
    }

    public void Dispose()
    {
        lock (_artLock)
        {
            Volatile.Write(ref _unloading, true);
            Icons.Art?.Dispose();
            Icons.Art = null;
        }
        _warm?.Stop();
        _miniPatch?.Dispose();
        _watchdog?.Dispose();
        DisposeTownFill();
        _ctx.WindowMessage -= OnWindowMessage;
        _src.Dispose();
        if (_saveDue >= 0)
            SaveNow();
    }

    private void OnWindowMessage(WindowMessage m)
    {
        var down = m.Msg is WM_KEYDOWN or WM_SYSKEYDOWN;
        var up = m.Msg is WM_KEYUP or WM_SYSKEYUP;
        if (!down && !up)
            return;
        var vk = (int)(m.WParam & 0xFF);

        if (_capturing)
        {
            if (!down || !_ctx.Game.OverlayMenuOpen)
                return;
            m.Handled = true;
            _capturing = false;
            if (vk != 0x1B && !IsRefusedKey(vk))
            {
                _config.ToggleKey = vk;
                QueueSave();
            }
            return;
        }

        if (!_config.Enabled || (_config.FollowGameMap && !_config.KeyWithGameToggle) || vk != _config.ToggleKey)
            return;
        if (up && _config.HoldToShow)
            _shown = false;
        if (_ctx.Game.TextInputOpen || _ctx.Game.OverlayMenuOpen)
            return;
        var repeat = (m.LParam & (1L << 30)) != 0;
        if (_config.HoldToShow)
        {
            if (down)
                _shown = true;
        }
        else if (down && !repeat)
            _shown = !_shown;
        if (_config.SwallowKey)
            m.Handled = true;
    }

    // The game's toggle drives the map; when the game refuses R3 (battle), R3 toggles the map directly.
    private uint GameMode() => _src.Scene switch { Scene.Field => _src.FieldMode, Scene.Town => _src.TownMode, _ => _src.DungeonMode };

    private void FollowGameToggle()
    {
        var now = _ctx.Game.Time;
        var mode = GameMode();
        if (mode != _lastMode || _src.Scene != _lastScene)
        {
            var sceneChanged = _src.Scene != _lastScene;
            SetShown(GameMapHidden(), sceneChanged ? $"scene {_src.Scene}, game mode {mode}" : $"game mode {mode}");
            if (!sceneChanged)
                _wantBig[(int)_src.Scene] = GameMapHidden();
            _lastMode = mode;
            _lastScene = _src.Scene;
            _r3PendingUntil = 0;
            if (!sceneChanged)
                _modeChangedAt = now;
        }
        var focused = _ctx.Game.IsFocused && !_ctx.Game.OverlayMenuOpen && !_ctx.Game.TextInputOpen;
        if (_pad.Pressed(Pad.RightThumb, now) && focused && _src.Scene != Scene.None)
        {
            if ((_src.ToggleGate & GateBlocks) != 0)
                SetShown(!_shown, $"R3, game toggle locked (gate=0x{_src.ToggleGate:X2})");
            // The game reads the pad on its own thread and may change its mode before this poll sees the press.
            else if (now - _modeChangedAt > R3Window)
                _r3PendingUntil = now + R3Window;
        }
        // R3 that the game did not act on (its mode stayed put) toggles the map instead.
        if (_r3PendingUntil > 0 && now >= _r3PendingUntil)
        {
            _r3PendingUntil = 0;
            SetShown(!_shown, "R3 the game ignored");
        }
    }

    // Gate bits 4, 8 and 16 never stop the game's own R3 handling.
    private const int GateBlocks = 1 | 2 | 32 | 64;

    // Per scene: the player last chose the big map there (R3 to the game's minimap clears it).
    private readonly bool[] _wantBig = { true, true, true, true };
    private int _areaSeen = -1;

    private void StartWithBigMap()
    {
        var entries = _src.AreaEntries;
        if (entries == _areaSeen)
            return;
        _areaSeen = entries;
        var scene = _src.Scene;
        if (!_config.StartWithBigMap || scene == Scene.None || !_wantBig[(int)scene] || GameMapHidden() || _src.ModeAddress == 0)
            return;
        var off = scene == Scene.Field ? 2u : 1u;
        var mode = GameMode();
        if (_ctx.Memory.CompareExchange(_src.ModeAddress, off, mode, out var seen) && seen == mode)
        {
            if (_config.LogChanges)
                _ctx.Log.Info($"{scene}: game minimap off on entry (mode {mode} -> {off})");
        }
        else if (_config.LogChanges)
            _ctx.Log.Info($"{scene}: game minimap left as is (found {seen})");
    }

    private void SetShown(bool shown, string reason)
    {
        if (shown == _shown)
            return;
        _shown = shown;
        if (_config.LogChanges)
            _ctx.Log.Info($"big map {(shown ? "on" : "off")} ({reason})");
    }

    // Dungeon minimap: mode 1 hides it. Field minimap cycles Default, Overall, off (2).
    private bool GameMapHidden() => _src.Scene switch
    {
        Scene.Dungeon => _src.DungeonMode == 1,
        Scene.Field => _src.FieldMode == 2,
        Scene.Town => _src.TownMode == 1,
        _ => false,
    };

    public void Draw()
    {
        _canvas?.NewFrame();
        FlushSaveIfDue();
        _link.Poll(_ctx.Game.Time);
        var menuOpen = _ctx.Game.OverlayMenuOpen;
        if (!menuOpen)
            _capturing = false;
        if (!_config.Enabled)
        {
            UpdateMinimapHide(HideMode.Off);
            if (_src.Slot >= 0)
                _src.Disarm();
            return;
        }
        _layout.Poll();
        if (!_layout.Ok)
        {
            UpdateMinimapHide(HideMode.Off);
            if (_src.Slot >= 0)
                _src.Disarm();
            return;
        }
        if (_config.HoldToShow && !_ctx.Game.IsFocused)
            _shown = false;
        _src.Poll();
        LogChanges();
        LogPlayers();
        if (_config.DiagnosticWindow)
            DrawDiagnosticWindow();

        if (_previewInSettings && menuOpen)
        {
            UpdateMinimapHide(HideMode.Suspend);
            DrawPreview();
            return;
        }
        _previewInSettings = false;
        if (_config.HideWhileChatOpen && _ctx.Game.TextInputOpen)
        {
            // The map steps aside for the chat; the game's minimap stays hidden too.
            _watchdog?.Beat();
            if (!_config.MinimapEnabled || !_config.HideGameMinimap || !_miniGate.Freeze((int)_src.Scene, _ctx.Game.Time))
                UpdateMinimapHide(MinimapGate.ModeFor(_config.MinimapEnabled && _config.HideGameMinimap && _src.Scene != Scene.None, false, true));
            return;
        }

        if (_src.Scene != Scene.None && _src.GameMenuOpen)
        {
            if (!_menuHold)
            {
                _menuHold = true;
                _shownBeforeMenu = _shown;
                if (_config.LogChanges)
                    _ctx.Log.Info("game menu open: map hidden");
            }
            _watchdog?.Beat();
            if (!_config.MinimapEnabled || !_config.HideGameMinimap || !_miniGate.Freeze((int)_src.Scene, _ctx.Game.Time))
                UpdateMinimapHide(MinimapGate.ModeFor(_config.MinimapEnabled && _config.HideGameMinimap, false, true));
            return;
        }
        if (_menuHold)
        {
            _menuHold = false;
            _shown = _shownBeforeMenu;
            // A mode change made inside the menu must not flip the restored map.
            _lastMode = GameMode();
            _r3PendingUntil = 0;
            if (_config.LogChanges)
                _ctx.Log.Info($"game menu closed: map restored ({(_shown ? "big map" : "minimap")})");
        }

        if (_src.Scene == Scene.Town)
            EnsureTownMap();
        else if (_src.Scene == Scene.Field)
            EnsureFieldContours();
        if (_config.FollowGameMap)
        {
            StartWithBigMap();
            FollowGameToggle();
        }
        _frameShown = _shown;
        var corner = MinimapWanted();
        UpdateMinimapHide(MinimapHideMode(corner));
        _miniFade = _src.MinimapAlpha;
        if (corner && menuOpen)
            DrawMinimapDragHandle();
        if (!_frameShown && (!corner || _miniFade <= 0f))
            return;

        switch (_src.Scene)
        {
            case Scene.Town:
                DrawTown();
                break;
            case Scene.Dungeon:
                DrawDungeon();
                break;
            case Scene.Field:
                DrawField();
                break;
        }
    }

    // Full-screen click-through host window; NoBringToFrontOnFocus windows are created behind the others, so the menu stays on top.
    private const WindowFlags CanvasFlags = WindowFlags.NoDecoration | WindowFlags.NoInputs | WindowFlags.NoBackground | WindowFlags.NoSavedSettings
                                            | WindowFlags.NoFocusOnAppearing | WindowFlags.NoBringToFrontOnFocus | WindowFlags.NoNav | WindowFlags.NoMove;

    private static bool BeginCanvas()
    {
        Ui.SetNextWindowPos(Vector2.Zero, Cond.Always);
        Ui.SetNextWindowSize(Ui.DisplaySize, Cond.Always);
        Ui.PushStyleVar(StyleVar.WindowPadding, Vector2.Zero);
        var open = Ui.Begin("##areamap-canvas", CanvasFlags);
        Ui.PopStyleVar();
        return open;
    }

    // Child host window the size of the map square, so its draw list clips to the square.
    private static bool BeginClip(Vector2 min, Vector2 max, string id = "##areamap-terrain")
    {
        Ui.SetNextWindowPos(min, Cond.Always);
        Ui.SetNextWindowSize(max - min, Cond.Always);
        Ui.PushStyleVar(StyleVar.WindowPadding, Vector2.Zero);
        var open = Ui.Begin(id, CanvasFlags);
        Ui.PopStyleVar();
        return open;
    }

    private readonly record struct View(Vector2 Centre, float Side, float Zoom, float Alpha, bool Frame);

    private View MapView()
    {
        var display = Ui.DisplaySize;
        var side = MathF.Min(display.X, display.Y) * Math.Clamp(_config.SizePercent, 10f, 100f) / 100f;
        var centre = display / 2f + new Vector2(_config.OffsetX, _config.OffsetY) * display / 100f;
        return new View(centre, side, _config.Zoom, _config.Opacity, _config.ShowFrame);
    }

    private static Vector4 Col(float[] c, float alphaScale) =>
        c.Length >= 4 ? new Vector4(c[0], c[1], c[2], c[3] * alphaScale) : new Vector4(1, 1, 1, alphaScale);

    private void QueueSave() => _saveDue = _ctx.Game.Time + 0.6;

    private void FlushSaveIfDue()
    {
        if (_saveDue >= 0 && _ctx.Game.Time >= _saveDue)
            SaveNow();
    }

    private void SaveNow()
    {
        lock (_saveLock)
        {
            _saveDue = -1;
            _config.Version = Config.CurrentVersion;
            try { _ctx.SaveConfig(_config); }
            catch (Exception ex) { _ctx.Log.Error(ex, "config save failed"); }
        }
    }
}

internal sealed class OverlayCanvas : ICanvas
{
    // ImGui fills want clockwise screen order; the other order puts the AA fringe inside the triangle.
    public void Tri(Vector2 a, Vector2 b, Vector2 c, Vector4 col)
    {
        Calls++;
        if ((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X) < 0f)
            (b, c) = (c, b);
        ChaosGate.Draw.Triangle(a, b, c, col, false);
    }
    public void Rect(Vector2 min, Vector2 max, Vector4 col, float rounding)
    {
        Calls++;
        ChaosGate.Draw.RectFilled(min, max, col, rounding, false);
    }

    public void Line(Vector2 a, Vector2 b, Vector4 col, float thickness)
    {
        Calls++;
        ChaosGate.Draw.Line(a, b, col, thickness, false);
    }

    public void Polygon(ReadOnlySpan<Vector2> pts, Vector4 col)
    {
        Calls++;
        ChaosGate.Draw.Polygon(pts, col, false);
    }

    public void Polyline(ReadOnlySpan<Vector2> pts, Vector4 col, float thickness, bool closed)
    {
        Calls++;
        ChaosGate.Draw.Polyline(pts, col, thickness, closed, false);
    }

    public void Text(Vector2 pos, Vector4 col, string text, bool display, float size = 0f)
    {
        Calls++;
        ChaosGate.Draw.Text(pos, col, text, display ? Font.Display : Font.Body, size, false);
    }

    // Calls made through this canvas: this frame so far, and the whole previous frame.
    public int Calls, LastCalls;

    private readonly TextSizeCache _body = new(Font.Body), _display = new(Font.Display);

    /// <summary>Call once at the start of each frame, before any text is measured.</summary>
    public void NewFrame()
    {
        LastCalls = Calls;
        Calls = 0;
        _body.NewFrame();
        _display.NewFrame();
    }

    public Vector2 TextSize(string text, bool display, float size = 0f) => (display ? _display : _body).Get(text, size);
}
