namespace SkyrimTogetherLauncher.Services.Fomod;

/// <summary>
/// How "required" a plugin (option) is, per FOMOD's typeDescriptor/defaultType. Only the
/// static defaultType is read - conditional dependency patterns between plugins are not
/// evaluated, so a plugin's type never changes based on other selections.
/// </summary>
public enum FomodPluginType
{
    Required,
    Optional,
    Recommended,
    NotUsable,
    CouldBeUsable,
}

/// <summary>How many plugins in a group the user may/must pick.</summary>
public enum FomodGroupSelectionMode
{
    SelectAtLeastOne,
    SelectAtMostOne,
    SelectExactlyOne,
    SelectAll,
    SelectAny,
}

/// <summary>
/// One &lt;file&gt; or &lt;folder&gt; entry from a plugin's (or the package's) file list.
/// Source/Destination are both relative - Source to the archive's package root (the folder
/// that directly contains "fomod/"), Destination to the game's Data\ folder.
/// </summary>
public sealed class FomodFileEntry
{
    public required string Source { get; init; }
    public required string Destination { get; init; }
    public bool IsFolder { get; init; }
}

public sealed class FomodPlugin
{
    public required string Name { get; init; }
    public string Description { get; init; } = string.Empty;
    public string? Image { get; init; }
    public FomodPluginType Type { get; init; } = FomodPluginType.Optional;
    public List<FomodFileEntry> Files { get; init; } = new();

    /// <summary>Selected by default when a step's choices don't need to be shown to the user.</summary>
    public bool IsDefaultSelected => Type is FomodPluginType.Required or FomodPluginType.Recommended;
}

public sealed class FomodGroup
{
    public required string Name { get; init; }
    public FomodGroupSelectionMode SelectionMode { get; init; } = FomodGroupSelectionMode.SelectAny;
    public List<FomodPlugin> Plugins { get; init; } = new();

    /// <summary>
    /// True if the user picking differently would actually change what gets installed -
    /// a single Required plugin, or an empty group, needs no dialog.
    /// </summary>
    public bool HasRealChoice => SelectionMode switch
    {
        FomodGroupSelectionMode.SelectAll => false,
        FomodGroupSelectionMode.SelectAny => Plugins.Any(p => p.Type is not FomodPluginType.Required and not FomodPluginType.NotUsable),
        _ => Plugins.Count(p => p.Type is not FomodPluginType.NotUsable) > 1,
    };
}

public sealed class FomodInstallStep
{
    public required string Name { get; init; }
    public List<FomodGroup> Groups { get; init; } = new();

    public bool HasRealChoice => Groups.Any(g => g.HasRealChoice);
}

public sealed class FomodPackage
{
    public string ModuleName { get; init; } = string.Empty;
    public string? ModuleImage { get; init; }

    /// <summary>Always installed, regardless of any step's choices.</summary>
    public List<FomodFileEntry> RequiredFiles { get; init; } = new();
    public List<FomodInstallStep> InstallSteps { get; init; } = new();

    public bool HasAnyRealChoice => InstallSteps.Any(s => s.HasRealChoice);
}

public static class FomodSelectionDefaults
{
    /// <summary>
    /// The plugin(s) a group would end up with if nobody ever saw a dialog: Required/Recommended
    /// plugins for toggle-style groups, otherwise whichever single plugin best satisfies the
    /// group's selection rule. Used both to skip the dialog entirely when nothing in the package
    /// needs a real choice, and to seed the dialog's initial selection when it is shown.
    /// </summary>
    public static IEnumerable<FomodPlugin> GetDefaultSelection(FomodGroup group)
    {
        var usable = group.Plugins.Where(p => p.Type != FomodPluginType.NotUsable).ToList();

        return group.SelectionMode switch
        {
            FomodGroupSelectionMode.SelectAll => usable,
            FomodGroupSelectionMode.SelectAny => usable.Where(p => p.IsDefaultSelected),
            _ => PickOne(usable) is { } chosen ? new[] { chosen } : Array.Empty<FomodPlugin>(),
        };
    }

    private static FomodPlugin? PickOne(List<FomodPlugin> usable) =>
        usable.FirstOrDefault(p => p.Type == FomodPluginType.Required)
        ?? usable.FirstOrDefault(p => p.Type == FomodPluginType.Recommended)
        ?? usable.FirstOrDefault(p => p.Type == FomodPluginType.CouldBeUsable)
        ?? usable.FirstOrDefault();
}
