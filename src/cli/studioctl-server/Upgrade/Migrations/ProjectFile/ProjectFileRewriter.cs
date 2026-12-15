using System.Text;
using System.Xml;
using System.Xml.Linq;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using NuGetVersion = NuGet.Versioning.NuGetVersion;
using VersionRange = NuGet.Versioning.VersionRange;

namespace Altinn.Studio.Cli.Upgrade.ProjectFile;

internal sealed record PackageVersionEdit(string PackageId, string PreviousVersion, string TargetVersion);

/// <summary>
/// Edits a single project revision in memory. The caller chooses when to apply the combined edit.
/// </summary>
internal sealed class ProjectFileRewriter
{
    private static readonly (string Package, string[] RelPath)[] _packagesInfo =
    {
        (
            Package: FormsAppLibrary.CorePackageName,
            RelPath: new[] { "src", "App", "backend", "src", "Altinn.App.Core", "Altinn.App.Core.csproj" }
        ),
        (
            Package: FormsAppLibrary.ApiPackageName,
            RelPath: new[] { "src", "App", "backend", "src", "Altinn.App.Api", "Altinn.App.Api.csproj" }
        ),
        (
            Package: "Altinn.Codelists",
            RelPath: new[] { "src", "App", "codelists", "src", "Altinn.Codelists", "Altinn.Codelists.csproj" }
        ),
        (
            Package: "Altinn.FileAnalyzers",
            RelPath: new[]
            {
                "src",
                "App",
                "fileanalyzers",
                "src",
                "Altinn.FileAnalyzers",
                "Altinn.FileAnalyzers.csproj",
            }
        ),
    };

    private readonly XDocument _doc;
    private readonly XDocument _originalDoc;
    private readonly AppPath _projectPath;
    private readonly string? _projectFilePath;
    private readonly byte[] _originalBytes;

    /// <summary>Capture the project once so the proposal describes the exact bytes that were read.</summary>
    public ProjectFileRewriter(AppFile projectFile, string? destinationProjectPath = null)
    {
        _projectPath = projectFile.Path;
        _projectFilePath = destinationProjectPath;
        _originalBytes = projectFile.Bytes.ToArray();
        using var stream = new MemoryStream(_originalBytes, writable: false);
        _originalDoc = XDocument.Load(stream);
        _doc = new XDocument(_originalDoc);
    }

    public ProjectFileRewriter(UpgradeApp app)
        : this(
            app.Read(app.ProjectPath) ?? throw new FileNotFoundException("Project file not found.", app.ProjectFile),
            app.SourceProjectFile
        ) { }

    /// <summary>Opens a project file by OS path for legacy adapters and standalone tests.</summary>
    public static ProjectFileRewriter Open(string projectFilePath, out string root)
    {
        var full = Path.GetFullPath(projectFilePath);
        root = Path.GetDirectoryName(full) ?? throw new InvalidDataException("Missing project directory.");
        var fileName = AppPath.Parse(Path.GetFileName(full));
        return new ProjectFileRewriter(new AppFile(fileName, File.ReadAllBytes(full)), full);
    }

    /// <summary>Update app package references and the framework together.</summary>
    public ValueList<PackageVersionEdit> Upgrade(
        string targetVersion,
        string targetFramework,
        bool preserveNewerPackageVersions = false
    )
    {
        var target = SemanticVersion.Parse(targetVersion);
        var changes = new List<PackageVersionEdit>();
        foreach (var (package, attribute) in AltinnPackageReferences.Find(_doc))
        {
            if (attribute is null || attribute.Value == targetVersion)
                continue;
            if (
                preserveNewerPackageVersions
                && FormsAppLibrary.TryParse(new PackageReference(package, attribute.Value), out var library)
                && library.SemanticVersion is { } version
                && version >= target
            )
                continue;
            changes.Add(new PackageVersionEdit(package, attribute.Value, targetVersion));
            attribute.SetValue(targetVersion);
        }

        IgnoreWarnings("1591", "1998"); // Require xml doc and await in async methods

        SetTargetFramework(targetFramework);
        return [.. changes];
    }

    /// <summary>Removes every <c>PackageReference</c> to <paramref name="packageName"/>.</summary>
    /// <returns>Whether the project referenced the package at all, so the caller can report accurately.</returns>
    public bool RemovePackageReference(string packageName)
    {
        var packageElements = GetPackageReferenceElement(packageName);
        packageElements?.ForEach(e => e.Remove());
        return packageElements is { Count: > 0 };
    }

    /// <summary>Change the existing target framework declarations.</summary>
    public void SetTargetFramework(string targetFramework)
    {
        foreach (var element in GetTargetFrameworkElement() ?? [])
            element.SetValue(targetFramework);
    }

    /// <summary>
    /// Renames the assembly from <paramref name="from"/> to <paramref name="to"/>. The SDK derives a missing
    /// root namespace from the project file name, so changing the assembly name leaves the namespace alone.
    /// </summary>
    /// <returns>Whether the project named the assembly <paramref name="from"/>.</returns>
    public bool RenameAssembly(string from, string to)
    {
        var renamed = AssemblyNames(from);
        if (renamed.Count == 0)
            return false;

        foreach (var name in renamed)
            name.SetValue(to);
        return true;
    }

    private List<XElement> AssemblyNames(string name) =>
        _doc.Root?.Elements("PropertyGroup").Elements("AssemblyName").Where(e => e.Value.Trim() == name).ToList() ?? [];

    /// <summary>
    /// Turns on the SDK's implicit global usings (<c>ImplicitUsings=enable</c>) and adds a global
    /// <c>Using</c> item for each of <paramref name="namespaces"/>. Anything already in place is kept
    /// as is, so running this again on an upgraded project changes nothing.
    /// </summary>
    /// <returns>What was added, so the caller can report accurately.</returns>
    public ImplicitUsingsChange EnableImplicitUsings(params string[] namespaces)
    {
        var enabledImplicitUsings = EnableImplicitUsingsProperty();
        var addedNamespaces = namespaces.Where(AddGlobalUsing).ToArray();
        return new ImplicitUsingsChange(enabledImplicitUsings, addedNamespaces);
    }

    private bool EnableImplicitUsingsProperty()
    {
        var properties = _doc.Root?.Elements("PropertyGroup").Elements("ImplicitUsings").ToList() ?? [];
        if (properties.Count == 0)
        {
            var propertyGroup = _doc.Root?.Elements("PropertyGroup").FirstOrDefault();
            if (propertyGroup is null)
            {
                propertyGroup = new XElement("PropertyGroup");
                _doc.Root?.AddFirst(propertyGroup);
            }

            propertyGroup.Add(new XElement("ImplicitUsings", "enable"));
            return true;
        }

        var changed = false;
        foreach (var property in properties)
        {
            if (string.Equals(property.Value.Trim(), "enable", StringComparison.OrdinalIgnoreCase))
                continue;

            property.SetValue("enable");
            changed = true;
        }

        return changed;
    }

    private bool AddGlobalUsing(string ns)
    {
        var usings = _doc.Root?.Elements("ItemGroup").Elements("Using").ToList() ?? [];
        // An aliased or static item does not bring the namespace into scope, so it does not count.
        if (usings.Any(u => ProjectGlobalUsings.IsNamespaceImport(u) && IncludesNamespace(u, ns)))
            return false;

        // Keep global usings together: extend the item group that already declares one, otherwise
        // open a new group right after the property group that switched implicit usings on.
        var itemGroup = usings.Select(u => u.Parent).OfType<XElement>().FirstOrDefault();
        if (itemGroup is null)
        {
            itemGroup = new XElement("ItemGroup");
            var propertyGroup = _doc.Root?.Elements("PropertyGroup").Elements("ImplicitUsings").First().Parent;
            propertyGroup?.AddAfterSelf(itemGroup);
        }

        itemGroup.Add(new XElement("Using", new XAttribute("Include", ns)));
        return true;
    }

    // An Include attribute is an MSBuild item list, so "A;B" declares two global usings.
    private static bool IncludesNamespace(XElement usingItem, string ns) =>
        usingItem
            .Attribute("Include")
            ?.Value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Contains(ns, StringComparer.Ordinal)
        ?? false;

    /// <summary>The version of each <c>PackageReference</c> to <paramref name="packageName"/>, as the project writes it.</summary>
    public IReadOnlyList<string?> PackageReferenceVersions(string packageName) =>
        GetPackageReferenceElement(packageName)
            ?.Select(e => AltinnPackageReferences.VersionAttribute(e)?.Value)
            .ToList()
        ?? [];

    /// <summary>
    /// Sets the <c>Version</c> attribute of existing <c>PackageReference</c> elements for <paramref name="packageName"/>.
    /// </summary>
    public bool SetPackageReferenceVersion(string packageName, string version)
    {
        if (GetPackageReferenceElement(packageName) is not { Count: > 0 } references)
            return false;

        foreach (var reference in references)
        {
            if (AltinnPackageReferences.VersionAttribute(reference) is { } attribute)
                attribute.SetValue(version);
            else
                reference.SetAttributeValue("Version", version);
        }

        return true;
    }

    internal enum PackageRepair
    {
        Raised,
        MissingReference,
        NeedsReview,
    }

    /// <summary>
    /// Raise literal pins below the required floor. NuGet reports the resolved dependency, not
    /// which declaration supplied it. Preserve higher pins and leave indirect versions for review.
    /// </summary>
    internal PackageRepair RaisePackageVersion(string packageName, string requiredVersion)
    {
        if (GetPackageReferenceElement(packageName) is not { Count: > 0 } references)
            return PackageRepair.MissingReference;

        var floor = NuGetVersion.Parse(requiredVersion);
        var changes = new List<(XAttribute Attribute, string Replacement)>();
        foreach (var reference in references)
        {
            if (
                AltinnPackageReferences.VersionAttribute(reference) is not { } attribute
                || ParsePinnedVersion(attribute.Value) is not { } pinned
            )
                return PackageRepair.NeedsReview;
            if (pinned.Version < floor)
                changes.Add((attribute, pinned.ExactPin ? $"[{requiredVersion}]" : requiredVersion));
        }
        if (changes.Count == 0)
            return PackageRepair.NeedsReview;

        foreach (var (attribute, replacement) in changes)
            attribute.SetValue(replacement);
        return PackageRepair.Raised;
    }

    private static (NuGetVersion Version, bool ExactPin)? ParsePinnedVersion(string value)
    {
        if (NuGetVersion.TryParse(value, out var direct))
            return (direct, false);
        if (
            VersionRange.TryParse(value, out var range)
            && !range.IsFloating
            && range.HasLowerAndUpperBounds
            && range.IsMinInclusive
            && range.IsMaxInclusive
            && range.MinVersion is { } min
            && min == range.MaxVersion
        )
            return (min, true);
        return null;
    }

    /// <summary>
    /// Checks that every declared package being converted has a source project available.
    /// </summary>
    private MissingProject? FindMissingProject(string repoRoot)
    {
        foreach (var (packageName, relativePath) in _packagesInfo)
        {
            if (GetPackageReferenceElement(packageName) is not { Count: > 0 })
                continue;
            var project = Path.Combine(repoRoot, Path.Combine(relativePath));
            if (!File.Exists(project))
                return new MissingProject(packageName, project);
        }
        return null;
    }

    internal sealed record MissingProject(string PackageId, string ProjectPath);

    /// <summary>
    /// Converts package references to project references for local development.
    /// Updates the target framework in the same edit, after validating the source projects.
    /// </summary>
    public MissingProject? ConvertToProjectReferences(
        string repoRoot,
        string targetFramework,
        string? destinationProject = null
    )
    {
        if (FindMissingProject(repoRoot) is { } missing)
            return missing;

        // Relative references must resolve from the final checkout, even when editing a temporary copy.
        var targetProject = destinationProject ?? _projectFilePath;
        var projectDir = targetProject is null ? null : Path.GetDirectoryName(targetProject);
        if (projectDir == null)
        {
            throw new InvalidOperationException(
                $"Could not determine directory for project file: {_projectPath.Value}"
            );
        }

        var itemGroup = _doc.Root?.Elements("ItemGroup").FirstOrDefault(ig => ig.Elements("PackageReference").Any());

        bool createdNewItemGroup = false;
        if (itemGroup == null)
        {
            // Create a new ItemGroup if none exists
            itemGroup = new XElement("ItemGroup");
            _doc.Root?.Add(itemGroup);
            createdNewItemGroup = true;
        }

        bool addedAnyProjectReferences = false;
        foreach (var (packageName, relPath) in _packagesInfo)
        {
            // Check if package reference exists
            var packageElements = GetPackageReferenceElement(packageName);
            if (packageElements != null && packageElements.Count > 0)
            {
                // Build the full project path
                var projectPath = Path.Combine(repoRoot, Path.Combine(relPath));

                // Calculate relative path from the app project to the library project
                var relativePath = Path.GetRelativePath(projectDir, projectPath);

                // Remove package reference
                packageElements.ForEach(e => e.Remove());

                // Add project reference
                var projectReference = new XElement("ProjectReference", new XAttribute("Include", relativePath));
                itemGroup.Add(projectReference);
                addedAnyProjectReferences = true;
            }
        }

        // If we created a new ItemGroup but didn't add anything to it, remove it
        if (createdNewItemGroup && !addedAnyProjectReferences)
        {
            itemGroup.Remove();
        }

        SetTargetFramework(targetFramework);
        return null;
    }

    private void IgnoreWarnings(params string[] warnings)
    {
        var noWarn = _doc.Root?.Elements("PropertyGroup").Elements("NoWarn").ToList();
        switch (noWarn?.Count)
        {
            case 0:
                _doc.Root?.Elements("PropertyGroup")
                    .First()
                    .Add(new XElement("NoWarn", "$(NoWarn);" + string.Join(';', warnings)));
                break;

            case 1:
                var valueElement = noWarn[0];
                foreach (var warning in warnings)
                {
                    if (!valueElement.Value.Contains(warning))
                    {
                        valueElement.SetValue($"{valueElement.Value};{warning}");
                    }
                }

                break;
        }
    }

    private List<XElement>? GetTargetFrameworkElement()
    {
        return _doc.Root?.Elements("PropertyGroup").Elements("TargetFramework").ToList();
    }

    private List<XElement>? GetPackageReferenceElement(string packageName)
    {
        return _doc
            .Root?.Elements("ItemGroup")
            .Elements("PackageReference")
            .Where(x =>
                string.Equals(x.Attribute("Include")?.Value.Trim(), packageName, StringComparison.OrdinalIgnoreCase)
            )
            .ToList();
    }

    /// <summary>Return a single replacement for all changes, preserving an unchanged project byte for byte.</summary>
    public IReadOnlyList<WorkspaceEdit.WriteFile> PlanEdits(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (XNode.DeepEquals(_doc, _originalDoc))
            return [];

        var settings = new XmlWriterSettings
        {
            OmitXmlDeclaration = true,
            Indent = true,
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };
        using var buffer = new MemoryStream();
        using (var writer = XmlWriter.Create(buffer, settings))
            _doc.WriteTo(writer);
        cancellationToken.ThrowIfCancellationRequested();
        return [WorkspaceEdit.Replace(_projectPath, _originalBytes, buffer.ToArray())];
    }
}

/// <summary>
/// What <see cref="ProjectFileRewriter.EnableImplicitUsings"/> added to the project file.
/// </summary>
/// <param name="EnabledImplicitUsings">Whether <c>ImplicitUsings</c> was switched on (it was missing or disabled).</param>
/// <param name="AddedNamespaces">The namespaces that got a new global <c>Using</c> item.</param>
internal sealed record ImplicitUsingsChange(bool EnabledImplicitUsings, IReadOnlyList<string> AddedNamespaces)
{
    public bool Any => EnabledImplicitUsings || AddedNamespaces.Count > 0;
}
