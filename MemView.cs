using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ChaosGate;

namespace AreaMap;

/// <summary>One bulk read of a block. Reads inside the bytes it got come from the copy; anything else is read from the
/// game on its own, so a short read gives the same results as single reads.</summary>
internal readonly ref struct MemView
{
    private readonly GameMemory _mem;
    private readonly nint _addr;
    private readonly ReadOnlySpan<byte> _data;

    public MemView(GameMemory mem, nint addr, Span<byte> buffer)
    {
        _mem = mem;
        _addr = addr;
        _data = buffer[..Math.Clamp(mem.ReadBytes(addr, buffer), 0, buffer.Length)];
    }

    public bool Read<T>(nint at, out T value) where T : unmanaged
    {
        var off = (long)at - _addr;
        if (off >= 0 && off + Unsafe.SizeOf<T>() <= _data.Length)
        {
            value = MemoryMarshal.Read<T>(_data[(int)off..]);
            return true;
        }
        return _mem.Read(at, out value);
    }

    public int ReadBytes(nint at, Span<byte> dest)
    {
        var off = (long)at - _addr;
        if (!dest.IsEmpty && off >= 0 && off + dest.Length <= _data.Length)
        {
            _data.Slice((int)off, dest.Length).CopyTo(dest);
            return dest.Length;
        }
        return _mem.ReadBytes(at, dest);
    }
}
