public enum CraftingJobResult
{
    Good,
    MidIce,
    MidGlass,
    MidIceGlass,
    MidWrongMenu,
    Bad,
    Over,
    Under
}

// Graph editor port order/labels for crafting nodes.
// Port 0=Good, 1=Bad match the indices already saved in existing graph assets;
// ports 2-5 are Mid results and 6-7 are Over/Under.
public static class CraftingJobResultPorts
{
    public static readonly CraftingJobResult[] Order =
    {
        CraftingJobResult.Good,
        CraftingJobResult.Bad,
        CraftingJobResult.MidIce,
        CraftingJobResult.MidGlass,
        CraftingJobResult.MidIceGlass,
        CraftingJobResult.MidWrongMenu,
        CraftingJobResult.Over,
        CraftingJobResult.Under,
    };

    public static string Label(CraftingJobResult result) => result switch
    {
        CraftingJobResult.Good         => "Good",
        CraftingJobResult.Bad          => "Bad",
        CraftingJobResult.MidIce       => "Mid-Ice",
        CraftingJobResult.MidGlass     => "Mid-Glass",
        CraftingJobResult.MidIceGlass  => "Mid-Ice+Glass",
        CraftingJobResult.MidWrongMenu => "Mid-WrongMenu",
        CraftingJobResult.Over         => "Over",
        CraftingJobResult.Under        => "Under",
        _                               => result.ToString()
    };
}
