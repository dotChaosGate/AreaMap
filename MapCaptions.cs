namespace AreaMap;

internal static class MapCaptions
{
    // By client town number n: T+0x7C80 holds n + 1, the minimap model index is n below 4 and 4 for n = 5; n = 4 has no standard minimap.
    private static readonly string[] Towns = { "Mac Anu", "Dun Loireag", "Carmina Gadelica", "Fort Ouph", "Lia Fail", "Net Slum" };

    /// <summary>Town name when the area word and the model index agree, otherwise null.</summary>
    public static string? TownName(int area, int modelIndex)
    {
        var n = area - 1;
        if (n is < 0 or > 5 || n == 4)
            return null;
        return modelIndex == (n < 4 ? n : 4) ? Towns[n] : null;
    }

    // Style 8/9 is the surface floor in front of a dungeon (Spring in place of the UP stairs), not a basement.
    public static string Floor(int floor, int style) =>
        (style & 0xFE) == 8 ? $"~{floor + 1}F~" : $"~B{floor + 1}F~";
}
