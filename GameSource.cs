using System.Numerics;
using ChaosGate;

namespace AreaMap;

public enum Scene { None, Field, Dungeon, Town }

/// <summary>A place marker on the town map: position in parchment texture pixels and the glyph row (0..8) the client names for it.</summary>
public readonly record struct TownIcon(Vector2 Tex, int Glyph);

/// <summary>A marker the client minimap would draw right now; position in world units.</summary>
public readonly record struct MapIcon(Vector2 World, IconKind Kind);

/// <summary>Read-only view of the client's minimap state. Offsets are for client 0.1.825a.</summary>
public sealed class GameSource : IDisposable
{
    public const string BuildPinned = "0.1.825";
    // Field-scene dispatcher entry; RDX is the scene object S for fields and dungeons.
    private const string DispatcherSig = "55 41 57 41 56 56 57 53 48 81 EC E8 00 00 00 48 8D AC 24 80 00 00 00 48 C7 45 60 FE FF FF FF 48 89 D7 48 FF 82 50 B5 00 00";
    private const long DispatcherIda = 0x1402614A0;
    // Town scene update; RDX is the town scene object T.
    private const string TownSig = "55 41 57 41 56 56 57 53 48 81 EC E8 00 00 00 48 8D AC 24 80 00 00 00 48 C7 45 60 FE FF FF FF 48 89 D7 48 89 CE 48 FF 82 20 70 00 00";
    private const long TownIda = 0x1403B58A0;
    internal const int T_Pos = 0x6868, T_Heading = 0x6880, T_Mode = 0x53B0, T_Model = 0x6538, T_Skip = 0x7C80, T_Frame = 0x7020;
    // u16 T+0x7C80 == 5: the client skips its town minimap (0x1403A8673).
    private const ushort TownMapSkipped = 5;
    private const int M_Icons = 0x208, M_IconsLen = 0x210, M_Ox = 0x230, M_Base = 0x238, M_Index = 0x240, M_Scale = 0x250, TownIconStride = 0x24;
    // ICONPOS +0x18/+0x1C: the icon's glyph cell in the parchment texture, column 231, 24 px rows.
    private const int TownGlyphCellX = 231, TownGlyphCellH = 24;
    // A hook hit older than this may point at a scene object freed by a loading screen.
    private const double FreshHit = 0.15;
    // Short hit gaps (hitches, menus) keep the last scene shown without reading through a stale pointer.
    private const double SceneHold = 0.5;
    private static readonly int[] ArmSlots = { 1, 2, 3, 0 };

    private const int S_Tag = 0x70, S_Dungeon = 0x78, S_RevealFlag = 0x5288, S_Field = 0x7070;
    private const int S_FieldReveal = 0x7248, S_FieldMode = 0x5434, S_DungeonMode = 0x5438;
    // H+0x502C i32: minimap fade, 0..0x80 (PS2 scale). H is embedded at S+0x80; the town object T shares H's layout.
    private const int H_Embed = 0x80, H_Alpha = 0x502C;
    internal const int S_Pos = 0xAE70, S_Heading = 0xAE88, S_Frame = 0xB550;
    private const int D_HasMap = 0x749, D_Floor = 0x74A, D_Room = 0x74B, D_Map = 0x750;
    private const int R_Borrow = 0x10, R_Tex = 0x310, R_TexLen = 0x318, R_Pal = 0x328, R_PalLen = 0x330;
    private const int R_Floors = 0x508, R_FloorCount = 0x510, FloorStride = 0x28;
    private const int F_Tex = 0x168, F_TexLen = 0x170, F_Pal = 0x180, F_PalLen = 0x188;
    public const int DungeonCells = 200, FieldCells = 80;
    private const int S_HudTag = 0x80, S_InvTag = 0x2BB0, S_InvPtr = 0x2BD0, S_InvLen = 0x2BD8, InvStride = 0xA0;
    private const int S_Objects = 0x6E08, S_ObjectsLen = 0x6E10, ObjectStride = 0x88;
    private const int S_Entities = 0xA980, S_EntitiesLen = 0xA988, EntityStride = 0xB58;
    private const int S_IconRoot = 0xB498, S_IconHeight = 0xB4A0, S_IconLen = 0xB4A8;
    private const int S_Spring = 0x8570, S_SpringPos = 0x87A0, S_SpringReady = 0x8845;
    private const int D_TracerGate = 0x72F, D_Layout = 0x760, L_Style = 0x35;
    private const int R_Stairs = 0x520, R_StairsLen = 0x528, StairFloorStride = 0x30, StairStride = 0x14;
    private const int F_LandmarkX = 0x1B0, F_LandmarkY = 0x1B4;
    // Structure records (Vec ptr, len): set A kinds 1-2, set B kinds 3-4, drawn faint in the Default view only.
    private const int F_SetA = 0x108, F_SetALen = 0x110, F_SetB = 0x120, F_SetBLen = 0x128, MaxStructures = 512;

    private readonly PluginContext _ctx;
    private readonly GameMemory _mem;
    private nint _dispatcher;
    private RootWatch? _watch;
    private RootWatch? _townWatch;
    private nint _townHook;
    private ulong _townHits;
    private double _townHitTime = -1;
    private ulong _lastHits;
    private double _lastHitTime = -1;
    private double _nextArmAttempt;
    private double _nextTownArmAttempt;
    private bool _sigFailed;
    private nint _gridS;
    private int _gridFloor = -1;
    private Scene _gridScene;

    public string WatchStatus { get; private set; } = "not armed";
    /// <summary>The memory watch cannot work on this system; set once and kept until Re-arm.</summary>
    public bool CantRead { get; private set; }
    public int Slot => _watch?.Slot ?? -1;
    public ulong Hits => _lastHits;

    private float ReadAlpha(nint h) => _mem.Read<int>(h + H_Alpha, out var a) ? Math.Clamp(a / 128f, 0f, 1f) : 1f;

    /// <summary>The hook feeding the current scene has fired within the last 0.15 s.</summary>
    public bool HitFresh(double now) => Scene switch
    {
        Scene.Town => _townHitTime >= 0 && now - _townHitTime <= FreshHit,
        Scene.Field or Scene.Dungeon => _lastHitTime >= 0 && now - _lastHitTime <= FreshHit,
        _ => false,
    };

    public nint S { get; private set; }
    public nint T { get; private set; }
    public int TownIndex { get; private set; } = -1;
    /// <summary>Town area word, client town number + 1 (1..6).</summary>
    public int TownArea { get; private set; }
    public uint TownMode { get; private set; }
    /// <summary>Counts area entries: a new scene struct, or its frame counter starting over.</summary>
    public int AreaEntries { get; private set; }
    /// <summary>The current scene's minimap mode field (u32), 0 when none.</summary>
    public nint ModeAddress { get; private set; }
    public bool TownSkipped { get; private set; }
    public Vector2 TownOffset { get; private set; }
    public Vector2 TownBase { get; private set; }
    public Vector2 TownScale { get; private set; }
    public List<TownIcon> TownIcons { get; } = new();
    /// <summary>Increments on every read of TownIcons.</summary>
    public int TownIconsVersion { get; private set; }
    public List<PlayerMark> OtherPlayers => _players.Marks;
    private Players _players = null!;
    public string TownWatchStatus { get; private set; } = "not armed";
    public Scene Scene { get; private set; }
    public ulong TagRaw { get; private set; }
    public ulong SimFrame { get; private set; }
    public Vector4 Pos { get; private set; }
    public float Heading { get; private set; }
    public byte RevealFlag { get; private set; }
    public byte FieldReveal { get; private set; }
    public uint FieldMode { get; private set; }
    public uint DungeonMode { get; private set; }
    /// <summary>The game's minimap fade, 0..1.</summary>
    public float MinimapAlpha { get; private set; } = 1f;
    // Bit per failed condition of the client's minimap-toggle gate (0x1402D0F60); 0 = the toggle works.
    public int ToggleGate { get; private set; }
    // u16 H+0x51BA: 1 opening, 2 open, 3 closing, 0 none; u8 H+0x2C50 is 9 for the whole menu. Death also sets 0x51BA = 1, not 0x2C50 = 9.
    public bool GameMenuOpen { get; private set; }
    private const int H_MenuState = 0x51BA, H_Action = 0x2C50;

    // Pages switch by closing the menu (3, then 0 for about two frames) and opening the next; some pages set 0x2C50 to 7
    // while open, so action 9 is only needed to start hiding.
    private const long MenuGapMs = 200;
    private bool _menuHeld;
    private long _menuClosedAt;

    private bool ReadMenuOpen(nint h)
    {
        var ms = _mem.Read<ushort>(h + H_MenuState, out var m) ? m : (ushort)0;
        var active = ms is 1 or 2 or 3;
        if (active && (_menuHeld || ms != 3 && _mem.Read<byte>(h + H_Action, out var act) && act == 9))
        {
            _menuHeld = true;
            _menuClosedAt = 0;
            return true;
        }
        if (!_menuHeld)
            return false;
        var now = Environment.TickCount64;
        if (_menuClosedAt == 0)
            _menuClosedAt = now;
        if (now - _menuClosedAt < MenuGapMs)
            return true;
        _menuHeld = false;
        return false;
    }

    private Scene _areaScene;
    private nint _areaPtr;
    private ulong _areaFrame;

    // The game rebuilds or restarts the scene on area entry; its frame counter is zeroed then.
    private void NoteArea(nint ptr, ulong frame)
    {
        if (Scene != _areaScene || ptr != _areaPtr || frame < _areaFrame)
            AreaEntries++;
        _areaScene = Scene;
        _areaPtr = ptr;
        _areaFrame = frame;
    }

    private int ReadToggleGate(nint h)
    {
        var bits = 0;
        if (!_mem.Read<byte>(h + 0x5209, out var a) || a != 0) bits |= 1;
        if (!_mem.Read<byte>(h + 0x51F4, out var b) || b != 0) bits |= 2;
        if (!_mem.Read<uint>(h + 0x518, out var c) || c != 2) bits |= 4;
        if (!_mem.Read<long>(h + 0x1810, out var d) || d != -1) bits |= 8;
        if (!_mem.Read<uint>(h + 0x1D0, out var e) || (e != 2 && (!_mem.Read<byte>(h + 0x512, out var f) || f == 3))) bits |= 16;
        if (!_mem.Read<byte>(h + 0x4F7C, out var g) || g != 0) bits |= 32;
        if (!_mem.Read<uint>(h + 0x34E8, out var i) || i != 0) bits |= 64;
        return bits;
    }

    public nint D { get; private set; }
    public nint R { get; private set; }
    public byte HasMap { get; private set; }
    public int Floor { get; private set; } = -1;
    public int Room { get; private set; } = -1;
    public long FloorCount { get; private set; }
    public long RasterLen { get; private set; }
    public ushort PaintedMask { get; private set; }
    public long Borrow { get; private set; }

    public readonly List<MapIcon> Icons = new();
    public bool Tracer { get; private set; }
    public int FloorStyle { get; private set; } = -1;
    public int IconEntries { get; private set; }
    /// <summary>RGBA 0..1 for raster values 0..4 from the client's palette, when it could be read.</summary>
    public readonly Vector4[] DungeonPalette = new Vector4[5];
    public bool DungeonPaletteValid { get; private set; }
    public long FieldTexLen { get; private set; }
    public long FieldPalLen { get; private set; }

    /// <summary>The field Default view's structure sprites, in the client's draw order; valid only when StructuresValid.</summary>
    public readonly List<StructureIcon> Structures = new();
    public bool StructuresValid { get; private set; }
    public string StructureStatus { get; private set; } = "";
    private readonly Dictionary<(int U, int V, int W, int H), ShapeRect[]> _shapes = new();
    private readonly List<ShapeRect> _shapeBuf = new();
    private readonly uint[] _fieldPal = new uint[256];
    private int _fieldPalCount;
    private byte[] _recBuf = new byte[FieldStructures.RecordSize * 64];

    /// <summary>Silhouette of a structure's atlas cell from the current field texture, built once per texture.</summary>
    public ShapeRect[] Shape(in StructureIcon s)
    {
        var key = (s.U, s.V, s.W, s.H);
        if (_shapes.TryGetValue(key, out var r))
            return r;
        FieldStructures.BuildShape(_tex, _fieldPal.AsSpan(0, _fieldPalCount), s.U, s.V, s.W, s.H, _shapeBuf);
        r = _shapeBuf.ToArray();
        _shapes[key] = r;
        return r;
    }

    /// <summary>cells[y * w + x] for the current scene; dungeon 200x200 values 0..4, field 80x80 raw texels.</summary>
    public readonly byte[] DungeonGrid = new byte[DungeonCells * DungeonCells];
    public readonly byte[] FieldGrid = new byte[FieldCells * FieldCells];
    public bool DungeonGridValid { get; private set; }
    public bool FieldGridValid { get; private set; }
    /// <summary>Increments whenever either grid's bytes or validity change.</summary>
    public int GridVersion { get; private set; }
    private readonly byte[] _raster = new byte[DungeonCells * 256];
    private readonly byte[] _tex = new byte[0x10000];
    private readonly byte[] _iconBuf = new byte[TownIconStride * 16];
    private readonly byte[] _objBuf = new byte[ObjectStride];
    private readonly byte[] _invBuf = new byte[InvStride];
    private readonly byte[] _stairBuf = new byte[StairStride];
    private readonly byte[] _iconVal = new byte[0x20];
    private readonly TableReader _table;
    // One buffer per tree level; an internal node holds 12 edges up to +0x228, a leaf ends after its length at +0x1C4.
    private readonly byte[][] _nodeBufs = Enumerable.Range(0, 9).Select(_ => new byte[0x228]).ToArray();
    // Previous grid and texture bytes, compared to tell whether they changed.
    private readonly byte[] _dungeonPrev = new byte[DungeonCells * DungeonCells], _fieldPrev = new byte[FieldCells * FieldCells];
    private readonly byte[] _texPrev = new byte[0x10000];
    private bool _texPrevValid;
    private double _nextGridPoll;

    public GameSource(PluginContext ctx)
    {
        _ctx = ctx;
        _mem = ctx.Memory;
        _players = new Players(_mem);
        _table = new TableReader(_mem);
    }

    public void Dispose()
    {
        _watch?.Dispose();
        _watch = null;
        _townWatch?.Dispose();
        _townWatch = null;
    }

    public void Rearm()
    {
        Disarm();
        _sigFailed = false;
        CantRead = false;
        _dispatcher = 0;
        EnsureArmed();
    }

    public void Disarm()
    {
        _watch?.Dispose();
        _watch = null;
        _townWatch?.Dispose();
        _townWatch = null;
        _townHook = 0;
        _townHits = 0;
        _townHitTime = -1;
        _nextTownArmAttempt = 0;
        TownSkipped = false;
        TownWatchStatus = "not armed";
        _lastHits = 0;
        _lastHitTime = -1;
        _nextArmAttempt = 0;
        Scene = Scene.None;
        WatchStatus = "not armed";
        InvalidateGrids();
    }

    private void InvalidateGrids()
    {
        if (DungeonGridValid || FieldGridValid)
            GridVersion++;
        DungeonGridValid = FieldGridValid = false;
        DungeonPaletteValid = false;
        Icons.Clear();
        Structures.Clear();
        StructuresValid = false;
        _shapes.Clear();
        _texPrevValid = false;
    }

    private void EnsureArmed()
    {
        if (_watch != null || _sigFailed || _ctx.Game.Time < _nextArmAttempt)
            return;
        _nextArmAttempt = _ctx.Game.Time + 5.0;
        if (!_mem.Available)
        {
            WatchStatus = "memory services unavailable (ChaosGate overlay too old)";
            return;
        }
        if (_dispatcher == 0)
            _dispatcher = _mem.Resolve("areamap-dispatcher", DispatcherSig);
        if (_dispatcher == 0)
        {
            var abs = _mem.Absolute(DispatcherIda);
            var want = Convert.FromHexString(DispatcherSig.Replace(" ", ""));
            var got = new byte[want.Length];
            if (abs != 0 && _mem.ReadBytes(abs, got) == got.Length && got.AsSpan().SequenceEqual(want))
            {
                _dispatcher = abs;
                _ctx.Log.Info("signature scan failed; using the recorded address, whose bytes match");
            }
        }
        if (_dispatcher == 0)
        {
            // A full exe scan per retry would hitch the game; retry only from Re-arm.
            _sigFailed = true;
            WatchStatus = "signature not found on this client build (re-pin needed)";
            _ctx.Log.Info(WatchStatus);
            return;
        }
        foreach (var slot in ArmSlots)
        {
            _watch = _mem.ArmRoot(slot, _dispatcher, out var why);
            if (_watch != null)
            {
                WatchStatus = $"armed at 0x{_dispatcher:X}, slot {slot}";
                _ctx.Log.Info(WatchStatus);
                return;
            }
            if (why == RootArmFailure.SlotBusy)
                continue;
            if (why.IsPermanent())
            {
                _sigFailed = true;
                CantRead = true;
                WatchStatus = $"memory watch not available on this system ({why})";
                _ctx.Log.Info(WatchStatus);
                return;
            }
            WatchStatus = $"memory watch not ready ({why}), retrying";
            return;
        }
        WatchStatus = "no free watch slot (other plugins use them)";
    }

    public void Poll()
    {
        EnsureArmed();
        EnsureTownArmed();
        var now = _ctx.Game.Time;
        if (PollTown(now, out var townHeld))
        {
            if (!townHeld)
                _players.ReadTown(T);
            return;
        }
        _players.Clear();
        if (_watch == null || !_watch.Latest(out var args, out var hits))
        {
            Scene = Scene.None;
            return;
        }
        if (hits != _lastHits)
        {
            _lastHits = hits;
            _lastHitTime = now;
            S = (nint)args.Arg2;
        }
        // The scene object is freed when the scene ends; no hits means no field or dungeon.
        if (_lastHitTime < 0 || now - _lastHitTime > FreshHit || S == 0)
        {
            if (S == 0 || _lastHitTime < 0 || now - _lastHitTime > SceneHold || Scene is not (Scene.Field or Scene.Dungeon))
                Scene = Scene.None;
            return;
        }
        ReadScene();
        if (Scene != Scene.None)
            _players.ReadField(S);
        if (S != _gridS || Scene != _gridScene || (Scene == Scene.Dungeon && Floor != _gridFloor))
        {
            _gridS = S;
            _gridScene = Scene;
            _gridFloor = Floor;
            InvalidateGrids();
            _nextGridPoll = 0;
        }
        if (now >= _nextGridPoll)
        {
            _nextGridPoll = now + 0.25;
            Icons.Clear();
            if (Scene == Scene.Dungeon)
            {
                ReadDungeonGrid();
                ReadDungeonIcons();
            }
            else if (Scene == Scene.Field)
            {
                ReadFieldGrid();
                ReadFieldIcons();
            }
        }
    }

    private void EnsureTownArmed()
    {
        if (_townWatch != null || _watch == null || _townHook == -1 || _ctx.Game.Time < _nextTownArmAttempt)
            return;
        _nextTownArmAttempt = _ctx.Game.Time + 5.0;
        if (_townHook == 0)
        {
            _townHook = _mem.Resolve("areamap-town", TownSig);
            if (_townHook == 0)
            {
                var abs = _mem.Absolute(TownIda);
                var want = Convert.FromHexString(TownSig.Replace(" ", ""));
                var got = new byte[want.Length];
                _townHook = abs != 0 && _mem.ReadBytes(abs, got) == got.Length && got.AsSpan().SequenceEqual(want) ? abs : -1;
            }
            if (_townHook == -1)
            {
                TownWatchStatus = "town signature not found (re-pin needed)";
                _ctx.Log.Info(TownWatchStatus);
                return;
            }
        }
        foreach (var slot in ArmSlots)
        {
            if (slot == _watch.Slot)
                continue;
            _townWatch = _mem.ArmRoot(slot, _townHook, out var why);
            if (_townWatch != null)
            {
                TownWatchStatus = $"armed at 0x{_townHook:X}, slot {slot}";
                _ctx.Log.Info("town " + TownWatchStatus);
                return;
            }
            if (why == RootArmFailure.SlotBusy)
                continue;
            if (why.IsPermanent())
            {
                _townHook = -1;
                TownWatchStatus = $"memory watch not available on this system ({why})";
                _ctx.Log.Info("town " + TownWatchStatus);
                return;
            }
            TownWatchStatus = $"memory watch not ready ({why}), retrying";
            return;
        }
        TownWatchStatus = "no free watch slot for towns";
    }

    // The town update runs instead of the field one while in a town; recent hits mean the player is in town.
    private bool PollTown(double now, out bool held)
    {
        held = false;
        TownSkipped = false;
        if (_townWatch == null || !_townWatch.Latest(out var args, out var hits))
            return false;
        if (hits != _townHits)
        {
            _townHits = hits;
            _townHitTime = now;
            T = (nint)args.Arg2;
        }
        if (_townHitTime < 0 || now - _townHitTime > FreshHit || T == 0)
        {
            held = Scene == Scene.Town && T != 0 && _townHitTime >= 0 && now - _townHitTime <= SceneHold;
            return held;
        }
        var t = T;
        if (!_mem.Read<ushort>(t + T_Skip, out var skip))
            return false;
        if (skip == TownMapSkipped)
        {
            TownSkipped = true;
            return false;
        }
        var m = t + T_Model;
        if (!_mem.Read<Vector3>(t + T_Pos, out var pos) || !float.IsFinite(pos.X) || !float.IsFinite(pos.Y)
            || !_mem.Read<int>(m + M_Index, out var index) || index is < 0 or > 4
            || !_mem.Read<Vector2>(m + M_Scale, out var scale) || scale.X is < 0.3f or > 3f || scale.Y is < 0.3f or > 3f)
            return false;
        if (Scene != Scene.Town || index != TownIndex)
        {
            InvalidateGrids();
            _gridScene = Scene.Town;
            TownIcons.Clear();
            TownIconsVersion++;
            _nextGridPoll = 0;
        }
        Scene = Scene.Town;
        TownIndex = index;
        TownArea = skip;
        TownScale = scale;
        Pos = new Vector4(pos, 1f);
        Heading = _mem.Read<float>(t + T_Heading, out var h) && float.IsFinite(h) ? h : 0f;
        TownMode = _mem.Read<uint>(t + T_Mode, out var tm) ? tm : 0;
        ModeAddress = t + T_Mode;
        NoteArea(t, _mem.Read<ulong>(t + T_Frame, out var tf) ? tf : 0);
        MinimapAlpha = ReadAlpha(t);
        ToggleGate = ReadToggleGate(t);
        GameMenuOpen = ReadMenuOpen(t);
        TownOffset = _mem.Read<int>(m + M_Ox, out var ox) && _mem.Read<int>(m + M_Ox + 4, out var oy) ? new Vector2(ox, oy) : Vector2.Zero;
        TownBase = _mem.Read<Vector2>(m + M_Base, out var b) && float.IsFinite(b.X) && float.IsFinite(b.Y) ? b : new Vector2(68f, 80f);
        if (now >= _nextGridPoll)
        {
            _nextGridPoll = now + 0.25;
            ReadTownIcons(m);
        }
        return true;
    }

    // ICONPOS rows sit in parchment texture pixels; the painted marker centre is 3 px inside the row's corner.
    private void ReadTownIcons(nint m)
    {
        TownIcons.Clear();
        TownIconsVersion++;
        if (!_mem.Read<nint>(m + M_Icons, out var ptr) || !_mem.Read<long>(m + M_IconsLen, out var len) || ptr == 0 || len is <= 0 or > 16)
            return;
        var buf = _iconBuf.AsSpan(0, TownIconStride * (int)len);
        if (_mem.ReadBytes(ptr, buf) != buf.Length)
            return;
        for (var i = 0; i < len; i++)
        {
            var e = buf[(i * TownIconStride)..];
            var tx = BitConverter.ToInt32(e[0x10..]) + 3f;
            var ty = BitConverter.ToInt32(e[0x14..]) + 3f;
            var cx = BitConverter.ToInt32(e[0x18..]);
            var cy = BitConverter.ToInt32(e[0x1C..]);
            if (cx != TownGlyphCellX || cy < 0 || cy % TownGlyphCellH != 0 || cy / TownGlyphCellH > 8)
                continue;
            TownIcons.Add(new TownIcon(new Vector2(tx, ty), cy / TownGlyphCellH));
        }
    }

    private void ReadScene()
    {
        var s = S;
        if (!_mem.Read<Vector4>(s + S_Pos, out var pos) || pos.W != 1f || !float.IsFinite(pos.X) || !float.IsFinite(pos.Y)
            || !_mem.Read<ulong>(s + S_Tag, out var tag))
        {
            Scene = Scene.None;
            return;
        }
        TagRaw = tag;
        Pos = pos;
        Heading = _mem.Read<float>(s + S_Heading, out var h) && float.IsFinite(h) ? h : 0f;
        SimFrame = _mem.Read<ulong>(s + S_Frame, out var f) ? f : 0;
        RevealFlag = _mem.Read<byte>(s + S_RevealFlag, out var rf) ? rf : (byte)0;
        FieldReveal = _mem.Read<byte>(s + S_FieldReveal, out var fr) ? fr : (byte)0;
        FieldMode = _mem.Read<uint>(s + S_FieldMode, out var fm) ? fm : 0;
        DungeonMode = _mem.Read<uint>(s + S_DungeonMode, out var dm) ? dm : 0;
        MinimapAlpha = ReadAlpha(s + H_Embed);
        ToggleGate = ReadToggleGate(s + 0x80);
        GameMenuOpen = ReadMenuOpen(s + H_Embed);
        Scene = tag switch { 0 => Scene.Field, 1 => Scene.Dungeon, _ => Scene.None };
        ModeAddress = Scene switch { Scene.Field => s + S_FieldMode, Scene.Dungeon => s + S_DungeonMode, _ => 0 };
        if (Scene != Scene.None)
            NoteArea(s, SimFrame);

        if (Scene == Scene.Dungeon)
        {
            D = _mem.Read<nint>(s + S_Dungeon, out var d) ? d : 0;
            if (D == 0 || !_mem.Read<byte>(D + D_HasMap, out var hm))
            {
                HasMap = 2;
                return;
            }
            HasMap = hm;
            Floor = _mem.Read<byte>(D + D_Floor, out var fl) ? fl : -1;
            Room = _mem.Read<byte>(D + D_Room, out var rm) ? rm : -1;
            R = _mem.Read<nint>(D + D_Map, out var r) ? r : 0;
        }
    }

    private void ReadDungeonGrid()
    {
        if (HasMap == 2 || R == 0 || Floor is < 0 or > 9)
        {
            InvalidateGrids();
            return;
        }
        if (!_mem.Read<long>(R + R_Borrow, out var borrow))
            return;
        Borrow = borrow;
        if (borrow != 0)
            return;
        if (!_mem.Read<nint>(R + R_Floors, out var floors) || !_mem.Read<long>(R + R_FloorCount, out var count))
            return;
        FloorCount = count;
        if (floors == 0 || Floor >= count || count > 64)
            return;
        var rec = floors + Floor * FloorStride;
        if (!_mem.Read<nint>(rec + 0x08, out var raster) || !_mem.Read<long>(rec + 0x10, out var len))
            return;
        RasterLen = len;
        Span<byte> painted = stackalloc byte[15];
        if (_mem.ReadBytes(rec + 0x18, painted) == 15)
        {
            ushort mask = 0;
            for (var i = 0; i < 15; i++)
                if (painted[i] != 0)
                    mask |= (ushort)(1 << i);
            PaintedMask = mask;
        }
        var want = (int)Math.Min(len, _raster.Length);
        if (raster == 0 || want < (DungeonCells - 1) * 256 + DungeonCells)
            return;
        if (_mem.ReadBytes(raster, _raster.AsSpan(0, want)) != want)
            return;
        if (!_mem.Read<long>(R + R_Borrow, out var after) || after != 0)
            return;
        // Raster index is cx*256 + cy; the grid is stored [cy * 200 + cx].
        for (var cx = 0; cx < DungeonCells; cx++)
            for (var cy = 0; cy < DungeonCells; cy++)
            {
                var v = _raster[cx * 256 + cy];
                DungeonGrid[cy * DungeonCells + cx] = v <= 4 ? v : (byte)1;
            }
        if (!DungeonPaletteValid)
            DungeonPaletteValid = ReadDungeonPalette();
        if (!DungeonGridValid || !DungeonGrid.AsSpan().SequenceEqual(_dungeonPrev))
        {
            GridVersion++;
            DungeonGrid.CopyTo(_dungeonPrev, 0);
        }
        DungeonGridValid = true;
    }

    private void ReadFieldGrid()
    {
        var f = S + S_Field;
        if (!_mem.Read<long>(f, out var first) || first == -1)
        {
            InvalidateGrids();
            return;
        }
        if (!_mem.Read<nint>(f + F_Tex, out var tex) || !_mem.Read<long>(f + F_TexLen, out var len))
            return;
        FieldTexLen = len;
        FieldPalLen = _mem.Read<long>(f + F_PalLen, out var pl) ? pl : 0;
        if (tex == 0 || len != 0x10000)
            return;
        if (_mem.ReadBytes(tex, _tex) != _tex.Length)
            return;
        if (!_texPrevValid || !_tex.AsSpan().SequenceEqual(_texPrev))
        {
            _tex.CopyTo(_texPrev, 0);
            _texPrevValid = true;
            _shapes.Clear();
        }
        // Terrain texel for cell (gx, gy) is row 255 - gy, column 79 - gx.
        for (var gy = 0; gy < FieldCells; gy++)
            for (var gx = 0; gx < FieldCells; gx++)
                FieldGrid[gy * FieldCells + gx] = _tex[(255 - gy) * 256 + (79 - gx)];
        if (!FieldGridValid || !FieldGrid.AsSpan().SequenceEqual(_fieldPrev))
        {
            GridVersion++;
            FieldGrid.CopyTo(_fieldPrev, 0);
        }
        FieldGridValid = true;
    }

    private static readonly int[] RasterPaletteIndex = { 0x01, 0xFF, 0xFE, 0xFD, 0xFB };

    private bool ReadDungeonPalette()
    {
        var full = new Vector4[256];
        if (!ReadPalette(R + R_Pal, R + R_PalLen, full))
            return false;
        for (var i = 0; i < 5; i++)
            DungeonPalette[i] = full[RasterPaletteIndex[i]];
        return true;
    }

    // Entries are u32 RGBA with PS2 alpha, 0x80 = opaque.
    private bool ReadPalette(nint ptrAt, nint lenAt, Vector4[] dest)
    {
        if (!_mem.Read<nint>(ptrAt, out var ptr) || !_mem.Read<long>(lenAt, out var len) || ptr == 0 || len < 256 || len > 4096)
            return false;
        var raw = new byte[256 * 4];
        if (_mem.ReadBytes(ptr, raw) != raw.Length)
            return false;
        for (var i = 0; i < 256; i++)
            dest[i] = new Vector4(raw[i * 4] / 255f, raw[i * 4 + 1] / 255f, raw[i * 4 + 2] / 255f, Math.Min(1f, raw[i * 4 + 3] / 128f));
        return true;
    }

    private bool ReadTracer()
    {
        if (D == 0 || !_mem.Read<byte>(D + D_TracerGate, out var gate) || gate == 2)
            return false;
        if (!_mem.Read<int>(S + S_HudTag, out var hud) || hud == 2)
            return false;
        if (!_mem.Read<long>(S + S_InvTag, out var tag) || tag == -1)
            return false;
        if (!_mem.Read<nint>(S + S_InvPtr, out var inv) || !_mem.Read<long>(S + S_InvLen, out var len) || inv == 0 || len is <= 0 or > 1024)
            return false;
        var buf = _invBuf;
        _table.Begin(inv, InvStride, len);
        for (var i = 0; i < len; i++)
        {
            if (!_table.Read(i, 0, buf))
                return false;
            if (buf[0x99] == 0x0D && BitConverter.ToUInt16(buf, 0x86) == 0x21)
                return true;
        }
        return false;
    }

    private bool Painted(int room) => room is >= 0 and < 15 && (PaintedMask & (1 << room)) != 0;

    private void ReadDungeonIcons()
    {
        if (!DungeonGridValid || Floor < 0)
            return;
        Tracer = ReadTracer();
        FloorStyle = -1;
        if (_mem.Read<nint>(D + D_Layout, out var layout) && layout != 0 && _mem.Read<byte>(layout + L_Style, out var style))
            FloorStyle = style;
        var springFloor = (FloorStyle & 0xFE) == 8;

        // Magic Portals.
        if (_mem.Read<nint>(S + S_Objects, out var objs) && _mem.Read<long>(S + S_ObjectsLen, out var objLen) && objs != 0 && objLen is > 0 and <= 512)
        {
            var o = _objBuf;
            _table.Begin(objs, ObjectStride, objLen);
            for (var i = 0; i < objLen; i++)
            {
                if (!_table.Read(i, 0, o))
                    break;
                if (o[0x38] != 1 || o[0x3A] != Floor || o[0x3B] > 14 || !Painted(o[0x3B]) || BitConverter.ToUInt16(o, 0x70) == 5)
                    continue;
                Icons.Add(new MapIcon(new Vector2(BitConverter.ToSingle(o, 0x48), BitConverter.ToSingle(o, 0x4C)), IconKind.Portal));
            }
        }

        // Server object map: chests and the Spring.
        var springDone = false;
        var entries = 0;
        WalkIconMap(v =>
        {
            entries++;
            int floor = v[0x19], room = v[0x1A], kind = v[0x1B], state = v[0x1C];
            if (room > 14 || !Painted(room))
                return;
            var pos = new Vector2(BitConverter.ToSingle(v, 0), BitConverter.ToSingle(v, 4));
            if (kind == 0x14)
            {
                if (springFloor && !springDone)
                {
                    springDone = true;
                    Icons.Add(new MapIcon(pos, IconKind.Spring));
                }
                return;
            }
            if (floor != Floor)
                return;
            var stateful = kind == 0x11 || kind is >= 0x26 and <= 0x2D;
            if (!(kind < 6 || (stateful && state != 0)))
                return;
            if (kind == 0x2D && !Tracer)
                return;
            var ik = kind switch
            {
                0x26 => IconKind.GreenChest,
                0x2D => IconKind.KeyChest,
                _ => IconKind.Chest,
            };
            Icons.Add(new MapIcon(pos, ik));
        });
        IconEntries = entries;

        // Stairs.
        if (_mem.Read<nint>(R + R_Stairs, out var stairs) && _mem.Read<long>(R + R_StairsLen, out var stairsLen) && stairs != 0 && Floor < stairsLen && stairsLen <= 64)
        {
            var rec = stairs + Floor * StairFloorStride;
            if (!springFloor)
                ReadStairList(rec + 0x08, rec + 0x10, IconKind.StairsUp);
            ReadStairList(rec + 0x20, rec + 0x28, IconKind.StairsDown);
        }
    }

    private void ReadStairList(nint ptrAt, nint lenAt, IconKind kind)
    {
        if (!_mem.Read<nint>(ptrAt, out var ptr) || !_mem.Read<long>(lenAt, out var len) || ptr == 0 || len is <= 0 or > 32)
            return;
        var e = _stairBuf;
        _table.Begin(ptr, StairStride, len);
        for (var i = 0; i < len; i++)
        {
            if (!_table.Read(i, 0, e))
                return;
            if (!Painted(e[0]))
                continue;
            Icons.Add(new MapIcon(new Vector2(BitConverter.ToSingle(e, 4), BitConverter.ToSingle(e, 8)), kind));
        }
    }

    // Rust BTreeMap: vals[11] x 0x20 at +0, keys at +0x168, len u16 +0x1C2, edges[12] at +0x1C8.
    private void WalkIconMap(Action<byte[]> visit)
    {
        if (!_mem.Read<nint>(S + S_IconRoot, out var root) || root == 0)
            return;
        if (!_mem.Read<long>(S + S_IconHeight, out var height) || height is < 0 or > 8)
            return;
        if (!_mem.Read<long>(S + S_IconLen, out var total) || total is <= 0 or > 4096)
            return;
        var val = _iconVal;
        var budget = (int)total + 16;
        // Bounds the walk if a node is freed or rewritten mid-read.
        var nodeBudget = (int)total + 64;
        void Node(nint node, long h)
        {
            if (budget <= 0 || --nodeBudget < 0 || node == 0)
                return;
            var v = new MemView(_mem, node, _nodeBufs[h].AsSpan(0, h > 0 ? 0x228 : 0x1C4));
            if (!v.Read<ushort>(node + 0x1C2, out var len) || len > 11)
                return;
            for (var i = 0; i <= len && budget > 0; i++)
            {
                if (h > 0 && v.Read<nint>(node + 0x1C8 + i * 8, out var child))
                    Node(child, h - 1);
                if (i == len)
                    break;
                if (v.ReadBytes(node + i * 0x20, val) != val.Length)
                    return;
                budget--;
                visit(val);
            }
        }
        Node(root, height);
    }

    private void ReadFieldIcons()
    {
        if (!FieldGridValid)
            return;
        var f = S + S_Field;
        // Magic Portals show only while the client's reveal flag is set.
        if (FieldReveal != 0 && _mem.Read<nint>(S + S_Objects, out var objs) && _mem.Read<long>(S + S_ObjectsLen, out var objLen)
            && objs != 0 && objLen is > 0 and <= 512)
        {
            var o = _objBuf;
            _table.Begin(objs, ObjectStride, objLen);
            for (var i = 0; i < objLen; i++)
            {
                if (!_table.Read(i, 0, o))
                    break;
                // Same skips as the client's field portal list (0x1401F63B8).
                if ((o[0x38] & 1) == 0 && o[0x39] > 0xFD || BitConverter.ToUInt16(o, 0x70) == 5)
                    continue;
                Icons.Add(new MapIcon(new Vector2(BitConverter.ToSingle(o, 0x48), BitConverter.ToSingle(o, 0x4C)), IconKind.Portal));
            }
        }
        // Closed Green Chests.
        if (_mem.Read<nint>(S + S_Entities, out var ents) && _mem.Read<long>(S + S_EntitiesLen, out var entLen) && ents != 0 && entLen is > 0 and <= 512)
        {
            _table.Begin(ents, EntityStride, entLen);
            for (var i = 0; i < entLen; i++)
            {
                if (!_table.Read<byte>(i, 0xAC8, out var kind) || kind != 0x26)
                    continue;
                if (!_table.Read<byte>(i, 0xB4C, out var live) || live != 1)
                    continue;
                if (_table.Read<Vector2>(i, 0xA98, out var p) && float.IsFinite(p.X) && float.IsFinite(p.Y))
                    Icons.Add(new MapIcon(p, IconKind.GreenChest));
            }
        }
        ReadStructures(f);
        // Landmark cell, always drawn by the client.
        if (_mem.Read<uint>(f + F_LandmarkX, out var lx) && _mem.Read<uint>(f + F_LandmarkY, out var ly) && lx < FieldCells && ly < FieldCells)
            Icons.Add(new MapIcon(new Vector2((lx + 0.5f) * 600f, (ly + 0.5f) * 600f), IconKind.Landmark));
        // Spring lake while unused.
        if (_mem.Read<byte>(S + S_Spring, out var spring) && spring != 2 && _mem.Read<byte>(S + S_SpringReady, out var ready) && ready != 0
            && _mem.Read<Vector2>(S + S_SpringPos, out var sp) && float.IsFinite(sp.X) && float.IsFinite(sp.Y))
            Icons.Add(new MapIcon(sp, IconKind.Lake));
    }

    // Fails closed: any unreadable or odd record leaves StructuresValid false, so the game's own minimap stays.
    private void ReadStructures(nint f)
    {
        Structures.Clear();
        StructuresValid = false;
        if (!ReadFieldPalette(f))
        {
            StructureStatus = "palette unreadable";
            return;
        }
        if (!ReadSet(f + F_SetA, f + F_SetALen, false) || !ReadSet(f + F_SetB, f + F_SetBLen, true))
            return;
        StructuresValid = true;
        StructureStatus = $"{Structures.Count} structures";
    }

    private bool ReadFieldPalette(nint f)
    {
        if (!_mem.Read<nint>(f + F_Pal, out var pal) || !_mem.Read<long>(f + F_PalLen, out var n) || pal == 0 || n is < 1 or > 256)
            return false;
        var bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(_fieldPal.AsSpan(0, (int)n));
        if (_mem.ReadBytes(pal, bytes) != bytes.Length)
            return false;
        if (_fieldPalCount != n)
            _shapes.Clear();
        _fieldPalCount = (int)n;
        return true;
    }

    private bool ReadSet(nint ptrAt, nint lenAt, bool setB)
    {
        if (!_mem.Read<nint>(ptrAt, out var ptr) || !_mem.Read<long>(lenAt, out var len) || len is < 0 or > MaxStructures)
        {
            StructureStatus = $"set {(setB ? 'B' : 'A')} unreadable";
            return false;
        }
        if (len == 0)
            return true;
        if (ptr == 0)
        {
            StructureStatus = $"set {(setB ? 'B' : 'A')} null";
            return false;
        }
        var size = (int)len * FieldStructures.RecordSize;
        if (_recBuf.Length < size)
            _recBuf = new byte[size];
        var buf = _recBuf.AsSpan(0, size);
        if (_mem.ReadBytes(ptr, buf) != size)
        {
            StructureStatus = $"set {(setB ? 'B' : 'A')} unreadable";
            return false;
        }
        for (var i = 0; i < len; i++)
        {
            switch (FieldStructures.TryParse(buf.Slice(i * FieldStructures.RecordSize, FieldStructures.RecordSize), setB, out var icon))
            {
                case FieldStructures.Parse.Ok:
                    Structures.Add(icon);
                    break;
                case FieldStructures.Parse.Bad:
                    StructureStatus = $"set {(setB ? 'B' : 'A')} record {i} out of range";
                    Structures.Clear();
                    return false;
            }
        }
        return true;
    }

    /// <summary>Writes the current minimap texture and palette into dir for offline comparison.</summary>
    public string DumpTexture(string dir)
    {
        try
        {
            return DumpTextureCore(dir);
        }
        catch (Exception ex)
        {
            return $"save failed: {ex.Message}";
        }
    }

    private string DumpTextureCore(string dir)
    {
        nint tex, pal;
        long texLen, palLen;
        if (Scene == Scene.Dungeon && R != 0)
        {
            if (!_mem.Read<nint>(R + R_Tex, out tex) || !_mem.Read<long>(R + R_TexLen, out texLen)
                || !_mem.Read<nint>(R + R_Pal, out pal) || !_mem.Read<long>(R + R_PalLen, out palLen))
                return "read failed";
        }
        else if (Scene == Scene.Field)
        {
            var f = S + S_Field;
            if (!_mem.Read<nint>(f + F_Tex, out tex) || !_mem.Read<long>(f + F_TexLen, out texLen)
                || !_mem.Read<nint>(f + F_Pal, out pal) || !_mem.Read<long>(f + F_PalLen, out palLen))
                return "read failed";
        }
        else
        {
            return "not in a field or dungeon";
        }
        if (texLen != 0x10000 || palLen is <= 0 or > 1024)
            return $"unexpected sizes (texture {texLen}, palette {palLen})";
        var t = new byte[texLen];
        var p = new byte[palLen * 4];
        if (_mem.ReadBytes(tex, t) != t.Length || _mem.ReadBytes(pal, p) != p.Length)
            return "read failed";
        Directory.CreateDirectory(dir);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var name = $"{Scene.ToString().ToLowerInvariant()}-{stamp}";
        File.WriteAllBytes(Path.Combine(dir, name + ".tex"), t);
        File.WriteAllBytes(Path.Combine(dir, name + ".pal"), p);
        return $"saved {name}.tex/.pal";
    }
}
