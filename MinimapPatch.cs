using ChaosGate;

namespace AreaMap;

/// <summary>Switches the game's own minimap drawing off, one mode at a time, while the corner minimap stands in for it.</summary>
internal sealed class MinimapPatch : IDisposable
{
    // Each site skips only the minimap's draw-list submit (client 0.1.758a). The planners, the mode bytes, alpha, reveal
    // and the town skip are all built before it, and AreaMap's hooks (field dispatcher, town function) sit upstream.
    // CallTarget: the bytes at the site must be a rel32 call to that signature's match; the call is jumped over instead.
    private sealed record SiteDef(Scene Scene, string Name, string Id, string Signature, int Offset, byte[] Original, byte[] Replacement,
        string? CallTargetId = null, string? CallTarget = null);

    private static readonly SiteDef[] Sites =
    {
        // 0x141002280 entry: void, single caller 0x140FB7E3C.
        new(Scene.Field, "field minimap", "areamap.hide.field",
            "?? 41 57 41 56 41 55 41 54 56 57 53 48 81 EC D8 00 00 00 48 8D AC 24 80 00 00 00 48 C7 45 50 FE FF FF FF 4D 85 C0 0F 84",
            0, new byte[] { 0x55 }, new byte[] { 0xC3 }),
        // 0x140FFE620 entry: void, single caller 0x140FB783E.
        new(Scene.Dungeon, "dungeon minimap", "areamap.hide.dungeon",
            "?? 41 57 41 56 41 55 41 54 56 57 53 48 81 EC ?? ?? 00 00 48 8D AC 24 80 00 00 00 44 0F 29 BD ?? ?? 00 00 44 0F 29 B5 ?? ?? 00 00 44 0F 29 AD ?? ?? 00 00 44 0F 29 A5 ?? ?? 00 00 44 0F 29 9D ?? ?? 00 00 44 0F 29 95 ?? ?? 00 00 44 0F 29 8D ?? ?? 00 00 44 0F 29 85 ?? ?? 00 00 0F 29 BD ?? ?? 00 00 0F 29 B5 ?? ?? 00 00 48 C7 85 ?? ?? 00 00 FE FF FF FF 4D 85 C0 0F 84 ?? ?? ?? ?? 4C 89 C3 49 89 D6 49 89 CC",
            0, new byte[] { 0x55 }, new byte[] { 0xC3 }),
        // 0x140FB7B83: call 0x140FB8140 (cell submit) -> jmp +3 onto the nop that follows the call.
        new(Scene.Town, "town minimap", "areamap.hide.town",
            "4C 8D 0D ?? ?? ?? ?? 4C 8D 45 D0 4C 89 F9 4C 89 E2 E8 ?? ?? ?? ?? 90",
            17, new byte[] { 0xE8 }, new byte[] { 0xEB, 0x03 }, "areamap.hide.cells",
            "?? 41 57 41 56 41 55 41 54 56 57 53 48 81 EC 88 01 00 00 48 8D AC 24 80 00 00 00 0F 29 B5 F0 00 00 00 48 C7 85 E8 00 00 00 FE FF FF FF 4C 89 45 18 48 85 D2 0F 84"),
    };

    private sealed class Site
    {
        public readonly SiteDef Def;
        public readonly string HiddenText, FailedText;
        public CodePatch? Patch;
        // Failed: retried after NextTry. Sticky: a signature is missing, so no rescans until the plugin reloads.
        public bool Failed, Sticky, Logged;
        public double NextTry;

        public Site(SiteDef def)
        {
            Def = def;
            HiddenText = $"game {def.Name} hidden";
            FailedText = $"game {def.Name} could not be hidden";
        }
    }

    private const string ShownText = "game minimap shown";
    private readonly PluginContext _ctx;
    private readonly PatchWatchdog _watch;
    private readonly Site[] _sites;
    private readonly HashSet<string> _logged = new();

    public string Status { get; private set; } = ShownText;

    public MinimapPatch(PluginContext ctx, PatchWatchdog watch)
    {
        _ctx = ctx;
        _watch = watch;
        _sites = Array.ConvertAll(Sites, static d => new Site(d));
    }

    /// <summary>Render thread, once per Draw. Hides the site of that scene and restores every other; None restores all.</summary>
    public void Update(Scene hide)
    {
        var status = ShownText;
        foreach (var s in _sites)
        {
            if (s.Def.Scene != hide)
            {
                Release(s);
                continue;
            }
            if (s.Patch is { Active: false })
            {
                // Undone by the watchdog; wait for the next clean stretch.
                s.Patch = null;
                s.NextTry = _ctx.Game.Time + 1.0;
            }
            if (s.Patch == null && !s.Sticky && _ctx.Game.Time >= s.NextTry)
            {
                s.NextTry = _ctx.Game.Time + 5.0;
                if (!_ctx.Memory.Available)
                    Fail(s, "memory services unavailable");
                else
                    Apply(_ctx.Memory, s);
            }
            status = s.Patch != null ? s.HiddenText : s.Failed || s.Sticky ? s.FailedText : ShownText;
        }
        Status = status;
    }

    private void Apply(GameMemory mem, Site s)
    {
        var d = s.Def;
        var match = mem.Resolve(d.Id, d.Signature);
        if (match == 0)
        {
            Fail(s, $"{d.Name}: signature not found, game minimap stays", sticky: true);
            return;
        }
        var at = match + d.Offset;
        Span<byte> now = stackalloc byte[5];
        if (mem.ReadBytes(at, now) != now.Length)
            return;
        var size = d.Replacement.Length;
        if (now[..size].SequenceEqual(d.Replacement))
        {
            Fail(s, $"{d.Name} already changed by another tool (0x{at:X}), left alone");
            return;
        }
        if (!now[..d.Original.Length].SequenceEqual(d.Original))
        {
            Fail(s, $"{d.Name}: unexpected bytes at 0x{at:X}, left alone");
            return;
        }
        var original = now[..size].ToArray();
        if (d.CallTarget != null)
        {
            var target = mem.Resolve(d.CallTargetId!, d.CallTarget);
            if (target == 0)
            {
                Fail(s, $"{d.Name}: call target signature not found, game minimap stays", sticky: true);
                return;
            }
            var dest = at + 5 + BitConverter.ToInt32(now[1..5]);
            if (dest != target)
            {
                Fail(s, $"{d.Name}: call at 0x{at:X} goes to 0x{dest:X}, expected 0x{target:X}; left alone");
                return;
            }
        }
        s.Patch = mem.PatchCode(at, original, d.Replacement);
        if (s.Patch == null)
        {
            Fail(s, $"could not switch the {d.Name} off (0x{at:X})");
            return;
        }
        s.Failed = false;
        _watch.Track(s.Patch);
        if (!s.Logged)
        {
            // Once per site; later hides and restores follow every mode, chat and menu flip.
            s.Logged = true;
            _ctx.Log.Info($"game {d.Name} hidden (0x{at:X})");
        }
    }

    private static void Release(Site s)
    {
        if (s.Patch != null)
        {
            s.Patch.Dispose();
            s.Patch = null;
        }
        s.Failed = false;
        s.NextTry = 0;
    }

    private void Fail(Site s, string log, bool sticky = false)
    {
        s.Failed = true;
        s.Sticky |= sticky;
        if (_logged.Add(log))
            _ctx.Log.Info(log);
    }

    public void Dispose()
    {
        foreach (var s in _sites)
        {
            s.Patch?.Dispose();
            s.Patch = null;
        }
    }
}

/// <summary>Undoes the minimap patches when Draw stops running (overlay disabled or stalled) while they stay applied.</summary>
internal sealed class PatchWatchdog : IDisposable
{
    private const long StallMs = 1000;

    private readonly PluginContext _ctx;
    private readonly object _lock = new();
    private readonly List<CodePatch> _patches = new();
    private readonly Timer _timer;
    private long _lastDraw = Environment.TickCount64;

    public PatchWatchdog(PluginContext ctx)
    {
        _ctx = ctx;
        _timer = new Timer(Tick, null, 250, 250);
    }

    /// <summary>Render thread, once per Draw.</summary>
    public void Beat() => Volatile.Write(ref _lastDraw, Environment.TickCount64);

    public void Track(CodePatch p)
    {
        lock (_lock)
        {
            _patches.RemoveAll(static x => !x.Active);
            _patches.Add(p);
        }
    }

    // CodePatch.Dispose serialises on its own lock and restores with one compare-exchange, so any thread may call it.
    private void Tick(object? state)
    {
        if (Environment.TickCount64 - Volatile.Read(ref _lastDraw) < StallMs)
            return;
        CodePatch[] list;
        lock (_lock)
        {
            if (_patches.Count == 0)
                return;
            list = _patches.ToArray();
            _patches.Clear();
        }
        var restored = 0;
        foreach (var p in list)
        {
            if (!p.Active)
                continue;
            p.Dispose();
            restored++;
        }
        if (restored > 0)
            _ctx.Log.Info($"drawing stopped; {restored} game minimap change(s) undone");
    }

    public void Dispose()
    {
        using var done = new ManualResetEvent(false);
        if (_timer.Dispose(done))
            done.WaitOne(1000);
    }
}
