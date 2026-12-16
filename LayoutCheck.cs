using ChaosGate;

namespace AreaMap;

/// <summary>Compares the scene and player-table offsets with displacements inside client code that uses them.
/// Until every check passes, nothing that reads or patches the game runs.</summary>
internal sealed class LayoutCheck
{
    internal const string Changed = "This game version changed the map layout. Area Map is off until it is updated.";

    // (signature id, pattern, offset in the match, value size, value the code uses).
    internal static readonly (string Id, string Pattern, int At, int Size, int Want)[] Checks =
    {
        ("areamap-layout-townpos", TownPosSig, 5, 4, GameSource.T_Heading),
        ("areamap-layout-townpos", TownPosSig, 22, 4, GameSource.T_Pos),
        ("areamap-layout-townpeers", TownPeersSig, 12, 4, Players.T_Peers),
        ("areamap-layout-townpeers", TownPeersSig, 19, 4, Players.T_Peers + Players.TableMask),
        ("areamap-layout-scenepos", ScenePosSig, 10, 4, GameSource.S_Pos),
        ("areamap-layout-avatars", AvatarsSig, 17, 4, Players.S_Avatars),
        ("areamap-layout-avatars", AvatarsSig, 24, 4, Players.S_Avatars + Players.TableMask),
        ("areamap-layout-avatarpose", AvatarPoseSig, 10, 4, Players.AvatarStride),
        ("areamap-layout-avatarpose", AvatarPoseSig, 103, 1, Players.AvatarPose - Players.AvatarStride),
        ("areamap-layout-peers", PeersSig, 10, 4, Players.PeerStride),
        ("areamap-layout-peers", PeersSig, 18, 4, Players.PeerKey - Players.PeerStride),
        ("areamap-layout-peerpose", PeerPoseSig, 3, 4, -Players.PeerStride),
        ("areamap-layout-peerpose", PeerPoseSig, 11, 1, Players.PeerPose - Players.PeerStride),
    };

    // Town update 0x1403A1AC2: heading, then position minus the camera.
    internal const string TownPosSig = "F3 41 0F 10 BF ?? ?? ?? ?? F2 0F 10 B5 ?? ?? ?? ?? F2 41 0F 10 87 ?? ?? ?? ?? 0F 5C F0";
    // Town update 0x1403A2AD3: peer table pointer and mask.
    internal const string TownPeersSig = "48 85 F6 0F 84 ?? ?? ?? ?? 4D 8B AF ?? ?? ?? ?? 49 8B 87 ?? ?? ?? ?? 4C 01 E8";
    // Scene update 0x14022E701: the player position store.
    internal const string ScenePosSig = "48 8B 8D ?? ?? ?? ?? 48 89 8F ?? ?? ?? ?? 89 87 ?? ?? ?? ?? C7 87 ?? ?? ?? ?? 00 00 80 3F";
    // Scene update 0x140234B0A: avatar table pointer and mask.
    internal const string AvatarsSig = "48 89 BA ?? ?? ?? ?? 4C 8B 85 ?? ?? ?? ?? 49 8B 80 ?? ?? ?? ?? 49 8B 88 ?? ?? ?? ?? 48 01 C1";
    // Scene update 0x14023847E: avatar record stride, then the pose store at the record end.
    internal const string AvatarPoseSig = "41 0F BC C7 48 F7 D8 4C 69 E8 ?? ?? ?? ?? 42 8B 84 2F ?? ?? ?? ?? 89 85 ?? ?? ?? ?? 4A 8D 14 2F 48 81 C2 ?? ?? ?? ?? C6 85 ?? ?? ?? ?? 01 C6 85 ?? ?? ?? ?? 01 48 8D 8D ?? ?? ?? ?? 4C 8B 85 ?? ?? ?? ?? 44 8B 8D ?? ?? ?? ?? E8 ?? ?? ?? ?? 90 49 01 FD 8B 85 ?? ?? ?? ?? 41 89 45 ?? 48 8B 85 ?? ?? ?? ?? 49 89 45 ??";
    // Peer lookup 0x1401F839A: peer record stride and key, both from the record end.
    internal const string PeersSig = "F3 0F BC C9 48 F7 D9 48 69 C9 ?? ?? ?? ?? 4D 8B 84 0F ?? ?? ?? ??";
    // Peer lookup 0x1401F842E: record start and pose from the record end.
    internal const string PeerPoseSig = "44 8B 89 ?? ?? ?? ?? F2 0F 10 71 ?? 44 8B 41 ?? 8B 51 ??";

    private readonly PluginContext _ctx;
    private int _next;
    private double _retry;

    public bool Ok { get; private set; }
    public bool Failed { get; private set; }
    public string Status { get; private set; } = "";

    public LayoutCheck(PluginContext ctx) => _ctx = ctx;

    /// <summary>One signature per call, so start-up has no long scan.</summary>
    public void Poll()
    {
        if (Ok || Failed || _ctx.Game.Time < _retry)
            return;
        var mem = _ctx.Memory;
        if (!mem.Available)
        {
            _retry = _ctx.Game.Time + 5.0;
            Status = "Memory access is unavailable. ChaosGate needs an update.";
            return;
        }
        Status = "";
        var (id, pattern, at, size, want) = Checks[_next];
        var hit = mem.Resolve(id, pattern);
        if (hit == 0)
        {
            Fail($"{id} not found");
            return;
        }
        int got;
        bool read;
        if (size == 1)
        {
            read = mem.Read<sbyte>(hit + at, out var b);
            got = b;
        }
        else
            read = mem.Read<int>(hit + at, out got);
        if (!read)
        {
            Fail($"{id} not readable at 0x{hit + at:X}");
            return;
        }
        if (got != want)
        {
            Fail($"{id} +{at} reads 0x{got:X}, expected 0x{want:X}");
            return;
        }
        if (++_next < Checks.Length)
            return;
        Ok = true;
        _ctx.Log.Info($"map layout check passed ({Checks.Length} offsets)");
    }

    private void Fail(string why)
    {
        Failed = true;
        Status = Changed;
        _ctx.Log.Info($"Area Map is off: map layout check failed, {why}");
    }
}
