namespace AreaMap;

/// <summary>What the corner is doing this frame, as far as hiding the game's minimap goes.</summary>
internal enum HideMode
{
    // Hiding not wanted (minimap or hide setting off, plugin disabled): release and start over.
    Off,
    // Corner shown in a mode the patch covers.
    Show,
    // Big map up (game minimap switched off, or R3 while the game locks its toggle): no corner map, so the game's stays hidden.
    Hold,
    // Corner briefly away (chat, settings preview, a mode the patch does not cover): release, but come back at once.
    Suspend,
}

/// <summary>Decides per frame whether the game's minimap is hidden. Pure, so it can be tested without the game.</summary>
internal sealed class MinimapGate
{
    public const double FirstWait = 0.2, SlowWait = 1.0, StaleAfter = 0.3, FlapWindow = 10.0;
    public const int FlapLimit = 3;

    private int _scene = int.MinValue;
    private bool _earned;
    private double _lastGood = double.NegativeInfinity, _goodSince = double.PositiveInfinity;
    // Times the hide was lost to stale or unclean data in this scene; more than FlapLimit within FlapWindow slows the next hide.
    private readonly Queue<double> _losses = new();
    private bool _slow;

    public bool Slow => _slow;

    /// <summary>wanted: minimap and hide setting on in a known scene; corner: the corner map is drawn; hold: big map up.</summary>
    public static HideMode ModeFor(bool wanted, bool corner, bool hold) =>
        !wanted ? HideMode.Off : corner ? HideMode.Show : hold ? HideMode.Hold : HideMode.Suspend;

    /// <summary>Field data covers what the game's minimap draws: terrain lines, plus the structure sprites in Default (mode 0).</summary>
    public static bool FieldClean(bool grid, bool lines, uint mode, bool structures) => grid && lines && (mode == 1 || structures);

    public bool Update(int scene, HideMode mode, bool clean, double now)
    {
        if (scene != _scene || mode == HideMode.Off)
        {
            Reset();
            _scene = mode == HideMode.Off ? int.MinValue : scene;
            if (mode == HideMode.Off)
                return false;
        }
        if (clean)
        {
            // A gap (stall, or frames slower than StaleAfter) counts as lost data even when the next frame is clean.
            var gap = now - _lastGood > StaleAfter;
            if (gap && _earned)
                Lose(now);
            if (gap || double.IsPositiveInfinity(_goodSince))
                _goodSince = now;
            _lastGood = now;
        }
        else if (!_earned)
        {
            // The wait needs an unbroken run of clean frames.
            _goodSince = double.PositiveInfinity;
        }
        var fresh = now - _lastGood <= StaleAfter;
        if (!fresh && _earned)
            Lose(now);
        if (!_earned && fresh && now - _goodSince >= (_slow ? SlowWait : FirstWait))
            _earned = true;
        return mode is HideMode.Show or HideMode.Hold && _earned && fresh;
    }

    /// <summary>A game menu hides the map: an earned hide stays, and the menu's time counts as clean so closing it needs no new wait.</summary>
    public bool Freeze(int scene, double now)
    {
        if (scene != _scene || !_earned)
            return false;
        _lastGood = now;
        return true;
    }

    private void Lose(double now)
    {
        _earned = false;
        _losses.Enqueue(now);
        while (_losses.Count > 0 && now - _losses.Peek() > FlapWindow)
            _losses.Dequeue();
        if (_losses.Count > FlapLimit)
            _slow = true;
    }

    public void Reset()
    {
        _earned = false;
        _slow = false;
        _losses.Clear();
        _lastGood = double.NegativeInfinity;
        _goodSince = double.PositiveInfinity;
    }
}
