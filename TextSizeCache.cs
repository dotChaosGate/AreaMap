using System.Numerics;
using ChaosGate;

namespace AreaMap;

/// <summary>CalcTextSize results for one font by (text, size). A probe string is measured once per frame; when it measures
/// differently (UI size or font change) every stored size is dropped.</summary>
internal sealed class TextSizeCache
{
    private const string Probe = "Ag09/W";
    private const int MaxEntries = 512;

    private readonly Font _font;
    private readonly Dictionary<(string Text, float Size), Vector2> _sizes = new();
    private Vector2 _probe = new(-1f);
    private bool _probed;

    public TextSizeCache(Font font) => _font = font;

    public void NewFrame() => _probed = false;

    public Vector2 Get(string text, float size)
    {
        if (!_probed)
        {
            _probed = true;
            var p = Measure(Probe, 0f);
            if (p != _probe)
            {
                _probe = p;
                _sizes.Clear();
            }
        }
        if (_sizes.TryGetValue((text, size), out var s))
            return s;
        if (_sizes.Count >= MaxEntries)
            _sizes.Clear();
        return _sizes[(text, size)] = Measure(text, size);
    }

    private Vector2 Measure(string text, float size)
    {
        Ui.PushFont(_font, size);
        try { return Ui.CalcTextSize(text); }
        finally { Ui.PopFont(); }
    }
}
