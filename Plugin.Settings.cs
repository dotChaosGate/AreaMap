using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using ChaosGate;

namespace AreaMap;

// Settings page. ImGui IDs come from the labels, so every label on the page is unique.
public sealed partial class Plugin
{
    public void DrawSettings()
    {
        DrawStatusLine();

        var enabled = _config.Enabled;
        if (Ui.Checkbox("Enabled", ref enabled)) { _config.Enabled = enabled; QueueSave(); }

        Ui.SeparatorText("Toggle");
        var follow = _config.FollowGameMap;
        if (Ui.Checkbox("Use the game's minimap toggle", ref follow)) { _config.FollowGameMap = follow; _shown = false; _capturing = false; QueueSave(); }
        Tip("The big map shows when you turn the game's minimap off with R3. Where the game ignores R3, R3 toggles the map.");
        if (follow)
        {
            var withKey = _config.KeyWithGameToggle;
            if (Ui.Checkbox("Also use a key", ref withKey)) { _config.KeyWithGameToggle = withKey; _capturing = false; QueueSave(); }
            var startBig = _config.StartWithBigMap;
            if (Ui.Checkbox("Start with the big map", ref startBig)) { _config.StartWithBigMap = startBig; _areaSeen = -1; QueueSave(); }
            Tip("Each new area opens on the big map. Press R3 for the game's minimap; it then stays on for that map type.");
        }
        if (!follow || _config.KeyWithGameToggle)
        {
            Ui.AlignTextToFramePadding();
            Ui.Text($"Key: {KeyName(_config.ToggleKey)}");
            Ui.SameLine();
            if (_capturing)
                Ui.TextColored(Colors.Accent, "press a key (Esc cancels)");
            else if (Ui.SmallButton("Set"))
                _capturing = true;
            var hold = _config.HoldToShow;
            if (Ui.Checkbox("Hold to show", ref hold)) { _config.HoldToShow = hold; _shown = false; QueueSave(); }
            var swallow = _config.SwallowKey;
            if (Ui.Checkbox("Hide key from game", ref swallow)) { _config.SwallowKey = swallow; QueueSave(); }
        }
        var chat = _config.HideWhileChatOpen;
        if (Ui.Checkbox("Hide while chatting", ref chat)) { _config.HideWhileChatOpen = chat; QueueSave(); }

        Ui.SeparatorText("Big map");
        Ui.Checkbox("Preview", ref _previewInSettings);
        SliderSave("Size", () => _config.SizePercent, v => _config.SizePercent = v, 10f, 100f, "%.0f%%");
        SliderSave("Offset X", () => _config.OffsetX, v => _config.OffsetX = v, -50f, 50f, "%.0f%%");
        SliderSave("Offset Y", () => _config.OffsetY, v => _config.OffsetY = v, -50f, 50f, "%.0f%%");
        if (Ui.SmallButton("Centre"))
        {
            _config.OffsetX = 0f;
            _config.OffsetY = 0f;
            QueueSave();
        }
        SliderSave("Zoom", () => _config.Zoom, v => _config.Zoom = v, 0.25f, 4f, "%.2f");
        SliderSave("Opacity", () => _config.Opacity, v => _config.Opacity = v, 0.05f, 1f, "%.2f");
        var frame = _config.ShowFrame;
        if (Ui.Checkbox("Frame", ref frame)) { _config.ShowFrame = frame; QueueSave(); }

        Ui.SeparatorText("Minimap");
        var mini = _config.MinimapEnabled;
        if (Ui.Checkbox("Enabled##minimap", ref mini)) { _config.MinimapEnabled = mini; QueueSave(); }
        Tip("Shown while the game's minimap is on.");
        SliderSave("Size##minimap", () => _config.MinimapSize, v => _config.MinimapSize = v, 6f, 30f, "%.0f%%");
        Tip("Percent of screen width.");
        SliderSave("Zoom##minimap", () => _config.MinimapZoom, v => _config.MinimapZoom = v, 1f, 4f, "%.2f");
        SliderSave("Dungeon view##minimap", () => _config.MinimapDungeonCells, v => _config.MinimapDungeonCells = v, 16f, 80f, "%.0f cells");
        Tip("Cells across at zoom 1. The game's own minimap shows 80.");
        var mapCol = _config.MinimapMapColours;
        if (Ui.Checkbox("Map colours##minimap", ref mapCol)) { _config.MinimapMapColours = mapCol; QueueSave(); }
        Tip("Dungeons in the big map's colours.");
        SliderSave("Opacity##minimap", () => _config.MinimapOpacity, v => _config.MinimapOpacity = v, 0.1f, 1f, "%.2f");
        SliderSave("Border##minimap", () => _config.MinimapBorder, v => _config.MinimapBorder = v, 25f, 100f, "%.0f%%");
        if (Ui.SmallButton("Reset position"))
        {
            _config.MinimapX = Config.MinimapDefaultX;
            _config.MinimapY = Config.MinimapDefaultY;
            _minimapPlaced = true;
            QueueSave();
        }
        var hideGame = _config.HideGameMinimap;
        if (Ui.Checkbox("Hide game minimap", ref hideGame)) { _config.HideGameMinimap = hideGame; QueueSave(); }
        if (_miniPatch != null && _miniPatch.Status.Contains("could not"))
            Ui.TextColored(Colors.Warn, _miniPatch.Status);

        Ui.SeparatorText("On the map");
        var label = _config.ShowLabel;
        if (Ui.Checkbox("Map name", ref label)) { _config.ShowLabel = label; QueueSave(); }
        Tip("Floor number in dungeons.");
        SliderSave("Arrow size", () => _config.ArrowSize, v => _config.ArrowSize = v, 4f, 30f, "%.0f");
        var icons = _config.ShowIcons;
        if (Ui.Checkbox("Icons", ref icons)) { _config.ShowIcons = icons; QueueSave(); }
        var style = _config.IconStyle;
        if (Ui.Combo("Icon style", ref style, IconStyles)) { _config.IconStyle = style; Icons.NewStyle = style == 1; Icons.ArtStyle = style == 2; QueueSave(); }
        Tip("New: redrawn stairs, chests and portals. Pictures: pictures for chests, stairs, portals and town places; anything without one uses Classic.");
        if (_config.IconStyle == 2 && _artStatus.Length > 0)
            Ui.TextDisabled(_artStatus);
        SliderSave("Icon size", () => _config.IconSize, v => _config.IconSize = v, 4f, 24f, "%.0f");
        var words = _config.StairWords;
        if (Ui.Checkbox("Stairs text", ref words)) { _config.StairWords = words; QueueSave(); }
        Tip("Off: stairs show only the arrow or picture, on the map and the minimap.");
        var party = _config.ShowParty;
        if (Ui.Checkbox("Party members", ref party)) { _config.ShowParty = party; QueueSave(); }
        var others = _config.ShowOtherPlayers;
        if (Ui.Checkbox("Other players", ref others)) { _config.ShowOtherPlayers = others; QueueSave(); }
        Tip("Fields and dungeons only.");
        if (Ui.TreeNode("Legend"))
        {
            Ui.BulletText("Blue chest: any chest the game marks. Green: closed green chest. Red: key chest (Fairy Tracer only).");
            Ui.BulletText(_config.IconStyle == 2 ? "Yellow ring: Magic Portal (fields: after a Fairy's Orb)." : "Gold ring: Magic Portal (fields: after a Fairy's Orb).");
            Ui.BulletText(_config.IconStyle == 2
                ? "Stairs: up and down pictures. Onion-shaped spirit: Spring of Myst. Shrine gate: dungeon entrance."
                : "UP / DOWN: stairs. Onion-shaped spirit: Spring of Myst. Gateway with a red marker: dungeon entrance.");
            Ui.BulletText("Red cells: room exits.");
            Ui.BulletText("Town icons mark the shops, storage and the Chaos Gate.");
            Ui.BulletText("Arrows: party in the game's party colours, other players blue.");
            Ui.BulletText("Only what the game's minimap shows, in dungeon rooms you have explored.");
            Ui.TreePop();
        }

        Ui.SeparatorText("Dungeons");
        SliderSave("View width##dungeon", () => _config.DungeonViewCells, v => _config.DungeonViewCells = v, 20f, 200f, "%.0f cells");
        var fill = _config.FillCells;
        if (Ui.Checkbox("Fill explored", ref fill)) { _config.FillCells = fill; QueueSave(); }
        Ui.SameLine();
        var outline = _config.Outline;
        if (Ui.Checkbox("Outline", ref outline)) { _config.Outline = outline; QueueSave(); }
        Ui.SameLine();
        var passages = _config.EmphasisePassages;
        if (Ui.Checkbox("Bold exits", ref passages)) { _config.EmphasisePassages = passages; QueueSave(); }
        SliderSave("Outline width", () => _config.LineThickness, v => _config.LineThickness = v, 0.5f, 6f, "%.1f");
        var gameCol = _config.UseGameColours;
        if (Ui.Checkbox("Game colours", ref gameCol)) { _config.UseGameColours = gameCol; QueueSave(); }

        Ui.SeparatorText("Fields");
        var overall = _config.FieldOverall;
        if (Ui.Checkbox("Overall map", ref overall)) { _config.FieldOverall = overall; QueueSave(); }
        Tip("The whole field around you.");
        if (!overall)
            SliderSave("View width##field", () => _config.FieldViewCells, v => _config.FieldViewCells = v, 10f, 80f, "%.0f cells");
        var wrap = _config.FieldWrap;
        if (Ui.Checkbox("Wrap around", ref wrap)) { _config.FieldWrap = wrap; QueueSave(); }
        var lv = (float)_config.ContourLevels;
        if (Ui.SliderFloat("Terrain lines", ref lv, 2f, 16f, "%.0f")) { _config.ContourLevels = (int)MathF.Round(lv); QueueSave(); }
        SliderSave("Terrain line width", () => _config.FieldLineWidth, v => _config.FieldLineWidth = v, 0.5f, 6f, "%.1f");

        Ui.SeparatorText("Towns");
        if (_iso == null && _isoSearched)
            Ui.TextColored(Colors.Warn, _isoCandidates > 1 ? "The disc image is not the one the game uses." : "No disc image in the Iso folder: towns show icons only.");
        else if (_town is { Ok: false } || _townFailed >= 0)
            Ui.TextColored(Colors.Warn, "The town map could not be read from the disc image.");
        SliderSave("View width##town", () => _config.TownViewUnits, v => _config.TownViewUnits = v, 3000f, 20000f, "%.0f");
        SliderSave("Wall width", () => _config.TownWallWidth, v => _config.TownWallWidth = v, 0.5f, 6f, "%.1f");
        var tf = _config.TownFloors;
        if (Ui.Checkbox("Shade walkable ground", ref tf)) { _config.TownFloors = tf; QueueSave(); }

        if (Ui.CollapsingHeader("Colours"))
        {
            ColorSave("Room outline", _config.OutlineColor);
            ColorSave("Room floor", _config.FloorColor);
            ColorSave("Exits", _config.Special2Color);
            ColorSave("Floor type 3", _config.Special3Color);
            ColorSave("Floor type 4", _config.Special4Color);
            ColorSave("Low ground lines", _config.ContourLowColor);
            ColorSave("High ground lines", _config.ContourHighColor);
            ColorSave("Town walls", _config.TownWallColor);
            ColorSave("Town ground", _config.TownFloorColor);
            if (Ui.SmallButton("Reset colours"))
            {
                _config.ResetColours();
                QueueSave();
            }
        }

        if (Ui.CollapsingHeader("Developer"))
        {
            var diag = _config.DiagnosticWindow;
            if (Ui.Checkbox("Readout window", ref diag)) { _config.DiagnosticWindow = diag; QueueSave(); }
            var log = _config.LogChanges;
            if (Ui.Checkbox("Log map changes", ref log)) { _config.LogChanges = log; QueueSave(); }
            if (Ui.SmallButton("Re-arm"))
                _src.Rearm();
            if (_miniPatch != null)
                Ui.TextDisabled(_miniPatch.Status);
            Ui.Separator();
            DiagnosticBody();
        }
    }

    // Shown only when there is no map to draw; a working map needs no status line.
    private void DrawStatusLine()
    {
        if (_layout.Status.Length > 0)
        {
            Ui.TextColored(Colors.Warn, _layout.Status);
            return;
        }
        if (_src.Scene != Scene.None && _src.Slot >= 0)
            return;
        if (_src.CantRead)
        {
            Ui.TextColored(Colors.Warn, "Map data can't be read on this system.");
            return;
        }
        var watch = _src.Slot < 0 ? $"  ({_src.WatchStatus})" : "";
        var text = _src.Scene == Scene.None ? "No field, dungeon or town right now" : $"Map data: {_src.Scene}";
        Ui.TextColored(_src.Scene == Scene.None ? Colors.Warn : Colors.Dim, $"{text}{watch}");
    }

    private static readonly string[] IconStyles = { "Classic", "New", "Pictures" };

    private static void Tip(string text)
    {
        if (Ui.IsItemHovered())
            Ui.SetTooltip(text);
    }

    private void SliderSave(string label, Func<float> get, Action<float> set, float min, float max, string fmt)
    {
        var v = get();
        if (Ui.SliderFloat(label, ref v, min, max, fmt))
        {
            set(v);
            QueueSave();
        }
    }

    private void ColorSave(string label, float[] c)
    {
        if (c.Length < 4)
            return;
        var v = new Vector4(c[0], c[1], c[2], c[3]);
        if (Ui.ColorEdit(label, ref v, true))
        {
            c[0] = v.X; c[1] = v.Y; c[2] = v.Z; c[3] = v.W;
            QueueSave();
        }
    }

    private static bool IsRefusedKey(int vk) =>
        vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or 0x0D or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5;

    [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint code, uint mapType);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetKeyNameTextW(int lParam, StringBuilder buf, int size);

    private static string KeyName(int vk)
    {
        var scan = MapVirtualKeyW((uint)vk, 0);
        var extended = vk is 0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28 or 0x2D or 0x2E or 0x6F or 0x90;
        var lp = (int)(scan << 16) | (extended ? 1 << 24 : 0);
        var sb = new StringBuilder(64);
        return GetKeyNameTextW(lp, sb, sb.Capacity) > 0 ? sb.ToString() : $"key 0x{vk:X2}";
    }
}
