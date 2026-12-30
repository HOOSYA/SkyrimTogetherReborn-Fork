using System.IO;
using System.Xml.Linq;

namespace SkyrimTogetherLauncher.Services.Fomod;

/// <summary>
/// Parses a FOMOD "fomod/ModuleConfig.xml" into a <see cref="FomodPackage"/>. Supports the
/// common subset of the format: moduleName/moduleImage, requiredInstallFiles, installSteps
/// with optionalFileGroups/group/plugins, and each plugin's files/folders and type. Does not
/// evaluate conditional file installs or conditional dependency patterns - a plugin's type is
/// always its static defaultType (or direct &lt;type&gt;), never derived from other choices.
/// </summary>
public static class FomodParser
{
    public static FomodPackage Parse(XDocument document)
    {
        var root = document.Root;
        if (root is null)
            throw new InvalidDataException("ModuleConfig.xml пуст.");

        var moduleName = root.Element("moduleName")?.Value.Trim() ?? string.Empty;
        var moduleImage = root.Element("moduleImage")?.Attribute("path")?.Value;

        var package = new FomodPackage
        {
            ModuleName = moduleName,
            ModuleImage = moduleImage,
            RequiredFiles = ParseFileList(root.Element("requiredInstallFiles")),
        };

        var installStepsElement = root.Element("installSteps");
        if (installStepsElement is not null)
        {
            foreach (var stepElement in installStepsElement.Elements("installStep"))
                package.InstallSteps.Add(ParseInstallStep(stepElement));
        }

        return package;
    }

    private static FomodInstallStep ParseInstallStep(XElement stepElement)
    {
        var step = new FomodInstallStep { Name = stepElement.Attribute("name")?.Value ?? string.Empty };

        var groupsElement = stepElement.Element("optionalFileGroups");
        if (groupsElement is not null)
        {
            foreach (var groupElement in groupsElement.Elements("group"))
                step.Groups.Add(ParseGroup(groupElement));
        }

        return step;
    }

    private static FomodGroup ParseGroup(XElement groupElement)
    {
        var modeText = groupElement.Attribute("type")?.Value ?? "SelectAny";
        var mode = Enum.TryParse<FomodGroupSelectionMode>(modeText, true, out var parsed)
            ? parsed
            : FomodGroupSelectionMode.SelectAny;

        var group = new FomodGroup
        {
            Name = groupElement.Attribute("name")?.Value ?? string.Empty,
            SelectionMode = mode,
        };

        var pluginsElement = groupElement.Element("plugins");
        if (pluginsElement is not null)
        {
            foreach (var pluginElement in pluginsElement.Elements("plugin"))
                group.Plugins.Add(ParsePlugin(pluginElement));
        }

        return group;
    }

    private static FomodPlugin ParsePlugin(XElement pluginElement)
    {
        return new FomodPlugin
        {
            Name = pluginElement.Attribute("name")?.Value ?? string.Empty,
            Description = pluginElement.Element("description")?.Value.Trim() ?? string.Empty,
            Image = pluginElement.Element("image")?.Attribute("path")?.Value,
            Type = ParsePluginType(pluginElement.Element("typeDescriptor")),
            Files = ParseFileList(pluginElement.Element("files")),
        };
    }

    private static FomodPluginType ParsePluginType(XElement? typeDescriptor)
    {
        if (typeDescriptor is null)
            return FomodPluginType.Optional;

        // <type name="Required"/> - a fixed, unconditional type.
        var directType = typeDescriptor.Element("type")?.Attribute("name")?.Value;
        if (directType is not null)
            return ParseTypeName(directType);

        // <dependencyType><defaultType name="Optional"/><patterns>...conditional...</patterns></dependencyType>
        // Only the default is read; per-pattern overrides based on other selections are ignored.
        var defaultType = typeDescriptor.Element("dependencyType")?.Element("defaultType")?.Attribute("name")?.Value;
        return defaultType is not null ? ParseTypeName(defaultType) : FomodPluginType.Optional;
    }

    private static FomodPluginType ParseTypeName(string name) =>
        Enum.TryParse<FomodPluginType>(name, true, out var parsed) ? parsed : FomodPluginType.Optional;

    private static List<FomodFileEntry> ParseFileList(XElement? filesElement)
    {
        var result = new List<FomodFileEntry>();
        if (filesElement is null)
            return result;

        foreach (var fileElement in filesElement.Elements("file"))
            result.Add(ParseFileEntry(fileElement, isFolder: false));

        foreach (var folderElement in filesElement.Elements("folder"))
            result.Add(ParseFileEntry(folderElement, isFolder: true));

        return result;
    }

    private static FomodFileEntry ParseFileEntry(XElement element, bool isFolder)
    {
        var source = element.Attribute("source")?.Value ?? string.Empty;
        // Per the FOMOD spec, an omitted destination means "same as source".
        var destination = element.Attribute("destination")?.Value ?? source;
        return new FomodFileEntry { Source = source, Destination = destination, IsFolder = isFolder };
    }
}
