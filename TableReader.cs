using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ChaosGate;

namespace AreaMap;

internal delegate int ReadFn(nint addr, Span<byte> dest);

/// <summary>Reads a table of fixed-size records in chunks, so a scan costs a few reads instead of one per field.
/// A field a short chunk read did not cover is read on its own, giving the same results as single reads.</summary>
internal sealed class TableReader
{
    // Under the large object heap limit.
    private const int ChunkBytes = 64 * 1024;

    private readonly ReadFn _read;
    private readonly byte[] _buf = new byte[ChunkBytes];
    private nint _ptr;
    private int _stride;
    private long _count, _first = -1, _per;
    private int _got;

    public TableReader(GameMemory mem) : this(mem.ReadBytes) { }

    public TableReader(ReadFn read) => _read = read;

    public void Begin(nint ptr, int stride, long count)
    {
        _ptr = ptr;
        _stride = stride;
        _count = count;
        _first = -1;
        _got = 0;
    }

    private nint At(long i, int off) => _ptr + (nint)(i * _stride) + off;

    private long Offset(long i, int off)
    {
        if (_first < 0 || i < _first || i >= _first + _per)
        {
            _per = Math.Max(1, ChunkBytes / _stride);
            _first = i;
            var len = (int)Math.Min(Math.Min(_per, _count - i) * _stride, ChunkBytes);
            _got = len <= 0 ? 0 : Math.Clamp(_read(At(i, 0), _buf.AsSpan(0, len)), 0, len);
        }
        return (i - _first) * _stride + off;
    }

    /// <summary>Bytes off..off+dest.Length of record i; false when they could not be read.</summary>
    public bool Read(long i, int off, Span<byte> dest)
    {
        var at = Offset(i, off);
        if (at >= 0 && at + dest.Length <= _got)
        {
            _buf.AsSpan((int)at, dest.Length).CopyTo(dest);
            return true;
        }
        return _read(At(i, off), dest) == dest.Length;
    }

    public bool Read<T>(long i, int off, out T value) where T : unmanaged
    {
        var at = Offset(i, off);
        if (at >= 0 && at + Unsafe.SizeOf<T>() <= _got)
        {
            value = MemoryMarshal.Read<T>(_buf.AsSpan((int)at));
            return true;
        }
        Span<byte> one = stackalloc byte[Unsafe.SizeOf<T>()];
        if (_read(At(i, off), one) != one.Length)
        {
            value = default;
            return false;
        }
        value = MemoryMarshal.Read<T>(one);
        return true;
    }
}
