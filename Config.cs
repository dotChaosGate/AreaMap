namespace AreaMap;

public sealed class Config
{
    public const int CurrentVersion = 9;
    // 0 when the file has no Version key, so every migration runs.
    public int Version { get; set; }
    public bool Enabled { get; set; } = true;
    // Show the big map while the game's own minimap is switched off (its minimap toggle, R3 on a pad).
    public bool FollowGameMap { get; set; } = true;
    // With FollowGameMap: the keyboard key also toggles the big map.
    public bool KeyWithGameToggle { get; set; } = false;
    // With FollowGameMap: each new area starts with the game's minimap off, so the big map shows.
    public bool StartWithBigMap { get; set; } = false;
    public int ToggleKey { get; set; } = 0x09;
    public bool HoldToShow { get; set; } = false;
    // Off: the game still receives the toggle key.
    public bool SwallowKey { get; set; } = false;
    public bool HideWhileChatOpen { get; set; } = true;

    public float SizePercent { get; set; } = 70f;

    // Corner minimap, shown while the game's own minimap is on. Size in percent of the screen width,
    // position of its top-left corner in percent of the screen.
    public const float MinimapDefaultX = 2.5f, MinimapDefaultY = 3.5f;
    public bool MinimapEnabled { get; set; } = true;
    public float MinimapSize { get; set; } = 14f;
    public float MinimapOpacity { get; set; } = 0.9f;
    // Frame thickness in percent of the default; thinner only.
    public float MinimapBorder { get; set; } = 100f;
    public float MinimapZoom { get; set; } = 1f;
    // Dungeon cells across the corner view at zoom 1; the game's own minimap window shows 80, too small for 1-cell corridors.
    public float MinimapDungeonCells { get; set; } = 32f;
    // Corner view in the big map's colours instead of the muted default look.
    public bool MinimapMapColours { get; set; } = false;
    public float MinimapX { get; set; } = MinimapDefaultX;
    public float MinimapY { get; set; } = MinimapDefaultY;
    public bool HideGameMinimap { get; set; } = true;

    public float OffsetX { get; set; } = 0f;
    public float OffsetY { get; set; } = 0f;
    public float Zoom { get; set; } = 1f;
    public float Opacity { get; set; } = 0.75f;
    // Dungeon room outline and passage border.
    public float LineThickness { get; set; } = 2f;
    public float FieldLineWidth { get; set; } = 2f;
    public float TownWallWidth { get; set; } = 2f;
    public float ArrowSize { get; set; } = 10f;
    public bool FillCells { get; set; } = true;
    public bool Outline { get; set; } = true;
    public bool ShowFrame { get; set; } = false;
    public bool ShowLabel { get; set; } = true;

    // Cells across the map square at zoom 1. Dungeon cells are 300 units, field cells 600.
    public float DungeonViewCells { get; set; } = 70f;
    public float FieldViewCells { get; set; } = 40f;
    // Whole field around the player, as the game's Overall Map; off uses FieldViewCells.
    public bool FieldOverall { get; set; } = true;
    public int ContourLevels { get; set; } = 6;
    public float[] ContourLowColor { get; set; } = { 0.80f, 0.74f, 0.58f, 0.35f };
    public float[] ContourHighColor { get; set; } = { 1f, 0.95f, 0.82f, 0.95f };
    public float TownViewUnits { get; set; } = 9000f;
    public bool TownFloors { get; set; } = true;
    public float[] TownWallColor { get; set; } = { 1f, 0.93f, 0.76f, 0.95f };
    public float[] TownFloorColor { get; set; } = { 0.80f, 0.74f, 0.58f, 0.16f };

    public bool DiagnosticWindow { get; set; } = false;
    public bool LogChanges { get; set; } = false;

    // RGBA; Vector4 has fields only, which the config serializer skips.
    public float[] OutlineColor { get; set; } = { 0.55f, 0.85f, 1f, 1f };
    public float[] FloorColor { get; set; } = { 0.2f, 0.45f, 0.6f, 0.35f };
    public float[] Special2Color { get; set; } = { 0.95f, 0.32f, 0.25f, 0.95f };
    public bool EmphasisePassages { get; set; } = true;
    // Dungeon rooms in the client's runtime palette.
    public bool UseGameColours { get; set; } = false;
    public bool ShowIcons { get; set; } = true;
    public bool ShowParty { get; set; } = true;
    // Fields and dungeons only; towns show party members, as the game does.
    public bool ShowOtherPlayers { get; set; } = true;
    public float IconSize { get; set; } = 11f;
    // 0 Classic, 1 New, 2 Pictures.
    public int IconStyle { get; set; } = 2;
    // Art map file used instead of the plugin's pictures; a relative path is read from the config folder.
    public string? ArtMap { get; set; }
    public bool StairWords { get; set; } = true;
    public bool FieldWrap { get; set; } = true;
    public float[] Special3Color { get; set; } = { 0.3f, 0.5f, 0.95f, 0.45f };
    public float[] Special4Color { get; set; } = { 0.85f, 0.65f, 0.3f, 0.45f };

    public void FillMissing()
    {
        var d = new Config();
        if (Version < 2)
        {
            // Raster value 2 marks passages; they get the brighter default colour.
            Special2Color = d.Special2Color;
            EmphasisePassages = true;
        }
        if (Version < 3)
            FollowGameMap = true;
        if (Version < 7 && IconSize <= 7f)
            IconSize = 11f;
        if (Version < 4)
        {
            FieldOverall = true;
            FieldWrap = true;
        }
        if (Version < 8)
        {
            // LineThickness held both widths.
            FieldLineWidth = LineThickness;
            TownWallWidth = LineThickness;
            LogChanges = false;
        }
        Version = CurrentVersion;
        static float Clamp(float v, float lo, float hi, float def) => float.IsFinite(v) ? Math.Clamp(v, lo, hi) : def;
        IconStyle = Math.Clamp(IconStyle, 0, 2);
        MinimapSize = Clamp(MinimapSize, 6f, 30f, d.MinimapSize);
        MinimapOpacity = Clamp(MinimapOpacity, 0.1f, 1f, d.MinimapOpacity);
        MinimapBorder = Clamp(MinimapBorder, 25f, 100f, d.MinimapBorder);
        // Below 1 the corner would show more than the game's minimap window.
        MinimapZoom = Clamp(MinimapZoom, 1f, 4f, d.MinimapZoom);
        MinimapDungeonCells = Clamp(MinimapDungeonCells, 16f, 80f, d.MinimapDungeonCells);
        MinimapX = Clamp(MinimapX, 0f, 100f, d.MinimapX);
        MinimapY = Clamp(MinimapY, 0f, 100f, d.MinimapY);
        static float[] Fix(float[]? v, float[] def) => v is { Length: >= 4 } ? v : def;
        OutlineColor = Fix(OutlineColor, d.OutlineColor);
        FloorColor = Fix(FloorColor, d.FloorColor);
        Special2Color = Fix(Special2Color, d.Special2Color);
        Special3Color = Fix(Special3Color, d.Special3Color);
        Special4Color = Fix(Special4Color, d.Special4Color);
        ContourLowColor = Fix(ContourLowColor, d.ContourLowColor);
        ContourHighColor = Fix(ContourHighColor, d.ContourHighColor);
        TownWallColor = Fix(TownWallColor, d.TownWallColor);
        TownFloorColor = Fix(TownFloorColor, d.TownFloorColor);
    }

    public void ResetColours()
    {
        var d = new Config();
        OutlineColor = d.OutlineColor;
        FloorColor = d.FloorColor;
        Special2Color = d.Special2Color;
        Special3Color = d.Special3Color;
        Special4Color = d.Special4Color;
        ContourLowColor = d.ContourLowColor;
        ContourHighColor = d.ContourHighColor;
        TownWallColor = d.TownWallColor;
        TownFloorColor = d.TownFloorColor;
    }
}
