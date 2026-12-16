using System.Numerics;
using ChaosGate;

namespace AreaMap;

/// <summary>Another player on the map: Slot 0 or 1 = party colour slot, -1 = not in the party.</summary>
public readonly record struct PlayerMark(uint Id, Vector2 World, float Heading, int Slot);

/// <summary>Reads the client's player tables the way its minimap does.</summary>
internal sealed class Players
{
    private const int TableCtrl = 0, TableMask = 8, TableItems = 0x18, MaxBuckets = 1024;
    private const int S_Avatars = 0x7450, AvatarStride = 0x2E0, AvatarPose = 0x2BC;
    private const int S_Identities = 0x74B0, IdentityStride = 0x38, IdentityId = 0x20;
    private const int T_Peers = 0x61A0, PeerStride = 0x2A0, PeerKey = 0x10, PeerPose = 0x26C;
    private const int C_PartyTag = 0xE58, C_Members = 0xE60, C_MembersLen = 0xE68, MemberStride = 0xA8, MemberKey = 0x18;
    private const int C_Listed = 0x5284, C_OwnKey = 0x5285;

    private readonly GameMemory _mem;
    private readonly List<UInt128> _members = new();
    private readonly Dictionary<uint, int> _slotById = new();
    private readonly List<PlayerMark> _scratch = new();
    private readonly List<nint> _buckets = new();
    private byte[] _ctrl = new byte[MaxBuckets];

    public List<PlayerMark> Marks { get; } = new();

    public Players(GameMemory mem) => _mem = mem;

    public void Clear() => Marks.Clear();

    public void ReadField(nint s)
    {
        _scratch.Clear();
        _slotById.Clear();
        if (ReadParty(s + 0x80, out var own))
            foreach (var b in Buckets(s + S_Identities, IdentityStride))
                if (_mem.Read<UInt128>(b, out var key) && _mem.Read<uint>(b + IdentityId, out var id) && Rank(key, own) is { } r)
                    _slotById[id] = r;
        foreach (var b in Buckets(s + S_Avatars, AvatarStride))
        {
            if (!_mem.Read<uint>(b, out var id) || !_mem.Read<Vector4>(b + AvatarPose, out var p) || !Finite(p))
                continue;
            _scratch.Add(new PlayerMark(id, new Vector2(p.X, p.Y), p.W, _slotById.TryGetValue(id, out var slot) ? slot : -1));
        }
        Publish(s + S_Avatars);
    }

    public void ReadTown(nint t)
    {
        _scratch.Clear();
        if (ReadParty(t, out var own))
            foreach (var b in Buckets(t + T_Peers, PeerStride))
            {
                if (!_mem.Read<uint>(b, out var id) || !_mem.Read<UInt128>(b + PeerKey, out var key) || Rank(key, own) is not { } slot
                    || !_mem.Read<Vector4>(b + PeerPose, out var p) || !Finite(p))
                    continue;
                _scratch.Add(new PlayerMark(id, new Vector2(p.X, p.Y), p.W, slot));
            }
        Publish(t + T_Peers);
    }

    // Keeps the last good frame when the table moved during the read (rehash).
    private (nint, ulong, ulong) _before;

    private void Publish(nint table)
    {
        if (Header(table) != _before)
            return;
        _scratch.Sort((a, b) => a.Slot.CompareTo(b.Slot));
        Marks.Clear();
        Marks.AddRange(_scratch);
    }

    private (nint, ulong, ulong) Header(nint table) =>
        (_mem.Read<nint>(table + TableCtrl, out var c) ? c : 0, _mem.Read<ulong>(table + TableMask, out var m) ? m : 0,
         _mem.Read<ulong>(table + TableItems, out var n) ? n : 0);

    // Reuses one list; callers must not nest iterations.
    private List<nint> Buckets(nint table, int stride)
    {
        var list = _buckets;
        list.Clear();
        _before = Header(table);
        var (ctrl, mask, items) = _before;
        var n = mask + 1;
        if (ctrl == 0 || items == 0 || (n & (n - 1)) != 0 || n > MaxBuckets || items > n)
            return list;
        if (_mem.ReadBytes(ctrl, _ctrl.AsSpan(0, (int)n)) != (int)n)
            return list;
        for (var i = 0; i < (int)n; i++)
            if ((_ctrl[i] & 0x80) == 0)
                list.Add(ctrl - (i + 1) * stride);
        return list;
    }

    private bool ReadParty(nint ctx, out UInt128 own)
    {
        own = default;
        _members.Clear();
        if (!_mem.Read<uint>(ctx, out var tag) || tag == 2 || !_mem.Read<byte>(ctx + C_Listed, out var listed) || listed != 1
            || !_mem.Read<long>(ctx + C_PartyTag, out var party) || party == -1
            || !_mem.Read<UInt128>(ctx + C_OwnKey, out own) || !_mem.Read<nint>(ctx + C_Members, out var p)
            || !_mem.Read<ulong>(ctx + C_MembersLen, out var len) || p == 0 || len > 8)
            return false;
        for (var k = 0; k < (int)len; k++)
            if (_mem.Read<UInt128>(p + k * MemberStride + MemberKey, out var key))
                _members.Add(key);
        return _members.Count > 0;
    }

    // Colour slot = how many other members' keys sort below this one, compared byte by byte.
    private int? Rank(UInt128 key, UInt128 own)
    {
        if (key == own || !_members.Contains(key))
            return null;
        var rank = 0;
        foreach (var m in _members)
            if (m != own && Compare(m, key) < 0)
                rank++;
        return rank;
    }

    private static int Compare(UInt128 a, UInt128 b)
    {
        Span<byte> x = stackalloc byte[16], y = stackalloc byte[16];
        System.Runtime.InteropServices.MemoryMarshal.Write(x, in a);
        System.Runtime.InteropServices.MemoryMarshal.Write(y, in b);
        return x.SequenceCompareTo(y);
    }

    private static bool Finite(Vector4 p) => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.W);
}
