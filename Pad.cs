using System.Runtime.InteropServices;

namespace AreaMap;

/// <summary>Read-only XInput poll for one button's presses; the game keeps its own input.</summary>
internal sealed class Pad
{
    public const ushort RightThumb = 0x0080;

    [StructLayout(LayoutKind.Sequential)]
    private struct State
    {
        public uint Packet;
        public ushort Buttons;
        public byte LeftTrigger, RightTrigger;
        public short LX, LY, RX, RY;
    }

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static extern uint GetState(uint index, out State state);

    // Published by the scan worker; the render thread only reads the connected slot.
    private volatile int _slot = -1;
    private int _scanning;
    private double _nextScan;
    private bool _down;
    private volatile bool _broken;

    // Polling an empty slot is slow, so empty slots are scanned on a worker, at most every two seconds.
    public bool Pressed(ushort button, double now)
    {
        if (_broken)
            return false;
        var slot = _slot;
        if (slot < 0)
        {
            _down = false;
            if (now >= _nextScan && Interlocked.CompareExchange(ref _scanning, 1, 0) == 0)
            {
                _nextScan = now + 2.0;
                Task.Run(Scan);
            }
            return false;
        }
        try
        {
            if (GetState((uint)slot, out var s) != 0)
            {
                _slot = -1;
                _down = false;
                return false;
            }
            var down = (s.Buttons & button) != 0;
            var pressed = down && !_down;
            _down = down;
            return pressed;
        }
        catch (Exception)
        {
            _broken = true;
            return false;
        }
    }

    private void Scan()
    {
        try
        {
            for (uint i = 0; i < 4; i++)
                if (GetState(i, out _) == 0)
                {
                    _slot = (int)i;
                    return;
                }
        }
        catch (Exception)
        {
            _broken = true;
        }
        finally
        {
            Volatile.Write(ref _scanning, 0);
        }
    }
}
