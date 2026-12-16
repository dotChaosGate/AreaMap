using System.Numerics;
using System.Text.Json;
using ChaosGate;

namespace AreaMap;

/// <summary>Reads Interface Link's pluginConfigs/InterfaceLink/link.json; linked while that file names this plugin.</summary>
internal sealed class StyleLink
{
    private sealed class LinkFile
    {
        public int Version { get; set; }
        public int Process { get; set; }
        public string Colour { get; set; } = "";
        public float[] Accent { get; set; } = Array.Empty<float>();
        public float[]? Background { get; set; }
        public List<string> Linked { get; set; } = new();
    }

    private readonly string _path, _self;
    private DateTime _stamp;
    private bool _retry;
    private double _next;

    public bool Linked { get; private set; }
    public Vector4 Accent { get; private set; } = Vector4.One;
    // Set only when the link follows the ChaosGate theme.
    public Vector4? Background { get; private set; }
    public string Colour { get; private set; } = "";

    public StyleLink(PluginContext ctx)
    {
        _path = Path.GetFullPath(Path.Combine(ctx.ConfigDirectory, "..", "InterfaceLink", "link.json"));
        _self = ctx.Manifest.InternalName;
    }

    /// <summary>Builds the reader for the link file's shape ahead of the first poll; any thread.</summary>
    public static void Warm() => JsonSerializer.Deserialize<LinkFile>("{}");

    public void Poll(double now)
    {
        if (now < _next)
            return;
        _next = now + 0.5;
        DateTime stamp;
        LinkFile? link = null;
        try
        {
            stamp = File.Exists(_path) ? File.GetLastWriteTimeUtc(_path) : default;
            if (stamp == _stamp && !_retry)
                return;
            if (stamp != default)
                link = JsonSerializer.Deserialize<LinkFile>(File.ReadAllText(_path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Mid-write or locked: keep the current link and read again on the next poll.
            _retry = true;
            return;
        }
        _stamp = stamp;
        _retry = false;
        Linked = false;
        // Interface Link removes the file while it is off.
        if (stamp == default)
            return;
        if (link?.Accent == null || link.Linked == null || link.Version != 1 || link.Process != Environment.ProcessId || link.Accent.Length < 3
            || !link.Linked.Contains(_self, StringComparer.OrdinalIgnoreCase))
            return;
        Accent = new Vector4(Math.Clamp(link.Accent[0], 0f, 1f), Math.Clamp(link.Accent[1], 0f, 1f), Math.Clamp(link.Accent[2], 0f, 1f), 1f);
        Colour = link.Colour ?? "";
        Background = link.Background is { Length: >= 3 } b ? new Vector4(Math.Clamp(b[0], 0f, 1f), Math.Clamp(b[1], 0f, 1f), Math.Clamp(b[2], 0f, 1f), 1f) : null;
        Linked = true;
    }
}
