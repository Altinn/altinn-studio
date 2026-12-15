using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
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
internal sealed partial class ProjectFileRewriter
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
            Package: "Altinn.App.Clients.Fiks",
            RelPath: new[]
            {
                "src",
                "App",
                "backend",
                "src",
                "Altinn.App.Clients.Fiks",
                "Altinn.App.Clients.Fiks.csproj",
            }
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
    private readonly string _projectFilePath;
    private readonly byte[] _originalBytes;

    /// <summary>Capture the project once so the proposal describes the exact bytes that were read.</summary>
    public ProjectFileRewriter(string projectFilePath)
    {
        _projectFilePath = projectFilePath;
        _originalBytes = File.ReadAllBytes(projectFilePath);
        using var stream = new MemoryStream(_originalBytes, writable: false);
        _originalDoc = XDocument.Load(stream);
        _doc = new XDocument(_originalDoc);
    }

    /// <summary>
    /// The Altinn.App packages that are released together, at one version.
    /// </summary>
    internal static readonly string[] AppPackages =
    [
        FormsAppLibrary.ApiPackageName,
        FormsAppLibrary.CorePackageName,
        "Altinn.App.Clients.Fiks",
    ];

    /// <summary>
    /// The suffix pull request builds of the Altinn.App packages carry, as in <c>Altinn.App.Api.Experimental</c>.
    /// </summary>
    internal const string ExperimentalSuffix = FormsAppLibrary.ExperimentalSuffix;

    /// <summary>
    /// The released name of an Altinn.App package, for its own name or the name its pull request builds carry.
    /// </summary>
    internal static string? AppPackageName(string? packageId) =>
        AppPackages.FirstOrDefault(name =>
            string.Equals(packageId, name, StringComparison.OrdinalIgnoreCase)
            || string.Equals(packageId, name + ExperimentalSuffix, StringComparison.OrdinalIgnoreCase)
        );

    /// <summary>
    /// The pull request builds that apply under conditions that can hold together with a released reference's, other
    /// than the same ones. Moved to the released package, each would leave two references to it, which restore refuses.
    /// </summary>
    internal IReadOnlyList<string> PullRequestBuildsOverlappingReleasedReferences() =>
        AppPackageReferences()
            .Where(package =>
                package.Attribute("Include")?.Value is { } include
                && AppPackageName(include) is { } name
                && !string.Equals(include, name, StringComparison.OrdinalIgnoreCase)
                && (GetPackageReferenceElement(name) ?? []).Any(released =>
                    EffectiveCondition(released) != EffectiveCondition(package)
                    && !Exclusive(EffectiveCondition(released), EffectiveCondition(package))
                )
            )
            .Select(package => package.Attribute("Include")?.Value ?? "")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// The pull request builds the last <see cref="Upgrade"/> moved to the released package, with the versions they had.
    /// </summary>
    public IReadOnlyList<PullRequestBuild> PullRequestBuilds { get; private set; } = [];

    /// <summary>
    /// Update app package references and the framework together. Every Altinn.App package moves to the target version,
    /// and a pull request build (<c>Altinn.App.Api.Experimental</c>) moves to the released package of that name.
    /// </summary>
    public ValueList<PackageVersionEdit> Upgrade(
        string targetVersion,
        string targetFramework,
        bool preserveNewerPackageVersions = false
    )
    {
        var target = SemanticVersion.Parse(targetVersion);
        var changes = new List<PackageVersionEdit>();
        var replaced = new List<(string Package, string? Version, List<string> LeftOut, XElement Into)>();
        foreach (var package in AppPackageReferences().ToList())
        {
            var include = package.Attribute("Include")?.Value.Trim() ?? "";
            var name = AppPackageName(include) ?? include;
            if (!string.Equals(include, name, StringComparison.OrdinalIgnoreCase))
            {
                // A pull request build's version does not exist for the released package, so it always moves. Where a
                // released reference applies under the same conditions, the two become one, as restore allows one
                // reference to a package.
                if (
                    GetPackageReferenceElement(name)
                        ?.FirstOrDefault(released => EffectiveCondition(released) == EffectiveCondition(package)) is
                    { } same
                )
                {
                    replaced.Add((include, VersionOf(package), MoveMetadata(package, same), same));
                    package.Remove();
                    continue;
                }

                replaced.Add((include, VersionOf(package), [], package));
                changes.Add(new PackageVersionEdit(include, VersionOf(package) ?? "", targetVersion));
                package.SetAttributeValue("Include", name);
                SetVersion(package, targetVersion);
                continue;
            }

            var previous = VersionOf(package);
            if (
                SetVersion(
                    package,
                    targetVersion,
                    keep: value =>
                        value == targetVersion
                        || preserveNewerPackageVersions && PinnedVersion(value) is { } version && version >= target
                )
            )
                changes.Add(new PackageVersionEdit(name, previous ?? "", targetVersion));
        }

        IgnoreWarnings("1591", "1998"); // Require xml doc and await in async methods

        SetTargetFramework(targetFramework);
        PullRequestBuilds = replaced
            .Select(r => new PullRequestBuild(r.Package, r.Version, r.LeftOut, VersionOf(r.Into)))
            .ToList();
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
            if (!ConvertiblePackageReferences(packageName).Any())
                continue;
            var project = Path.Combine(repoRoot, Path.Combine(relativePath));
            if (!File.Exists(project))
                return new MissingProject(packageName, project);
        }
        return null;
    }

    internal sealed record MissingProject(string PackageId, string ProjectPath);

    /// <summary>
    /// Metadata, such as <c>Aliases</c>, of a reference that the last <see cref="ConvertToProjectReferences"/> joined to
    /// another under the same conditions, which that one sets to another value and is left out.
    /// </summary>
    public IReadOnlyList<string> LeftOutMetadata { get; private set; } = [];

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
        var projectDir = Path.GetDirectoryName(destinationProject ?? _projectFilePath);
        if (projectDir == null)
        {
            throw new InvalidOperationException($"Could not determine directory for project file: {_projectFilePath}");
        }

        var leftOut = new List<string>();
        foreach (var (packageName, relPath) in _packagesInfo)
        {
            var relativePath = Path.GetRelativePath(projectDir, Path.Combine(repoRoot, Path.Combine(relPath)));

            // Each reference takes the package reference's place, so it applies under the same conditions.
            var converted = new Dictionary<string, XElement>(StringComparer.Ordinal);
            foreach (var package in ConvertiblePackageReferences(packageName).ToList())
            {
                if (converted.TryGetValue(EffectiveCondition(package), out var existing))
                {
                    leftOut.AddRange(
                        MoveMetadata(package, existing, IsReferenceMetadata)
                            .Select(item => $"{package.Attribute("Include")?.Value} {item}")
                    );
                }
                else
                {
                    var projectReference = new XElement("ProjectReference", new XAttribute("Include", relativePath));
                    if (package.Attribute("Condition") is { } condition)
                        projectReference.Add(new XAttribute("Condition", condition.Value));
                    foreach (var attribute in package.Attributes().Where(a => IsReferenceMetadata(a.Name.LocalName)))
                        projectReference.Add(new XAttribute(attribute));
                    foreach (var element in package.Elements().Where(e => IsReferenceMetadata(e.Name.LocalName)))
                        projectReference.Add(new XElement(element));
                    package.AddBeforeSelf(projectReference);
                    converted[EffectiveCondition(package)] = projectReference;
                }

                package.Remove();
            }
        }

        LeftOutMetadata = leftOut;
        SetTargetFramework(targetFramework);
        return null;
    }

    /// <summary>Metadata of a package reference that a project reference reads the same way.</summary>
    private static bool IsReferenceMetadata(string name) =>
        name is "Aliases" or "PrivateAssets" or "IncludeAssets" or "ExcludeAssets";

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

    /// <summary>A pull request build of an Altinn.App package the project referenced.</summary>
    /// <param name="LeftOut">
    /// Metadata of the pull request build that the released reference it was merged into sets to another value.
    /// </param>
    /// <param name="ReleasedVersion">The version of the released reference that took its place.</param>
    internal sealed record PullRequestBuild(
        string Package,
        string? Version,
        IReadOnlyList<string> LeftOut,
        string? ReleasedVersion
    );

    /// <summary>The version a package reference names, as a <c>Version</c> attribute or element.</summary>
    internal static string? VersionOf(XElement package) =>
        AltinnPackageReferences.VersionAttribute(package)?.Value ?? package.Element("Version")?.Value;

    /// <summary>The one version a reference's version gives, as in <c>9.1.0</c> or <c>[9.1.0]</c>, or null.</summary>
    private static SemanticVersion? PinnedVersion(string value) =>
        FormsAppLibrary.TryParse(new PackageReference(FormsAppLibrary.ApiPackageName, value), out var library)
            ? library.SemanticVersion
            : null;

    /// <summary>
    /// Sets the version everywhere the reference names it: the attribute and every element, including those under a
    /// condition of their own.
    /// </summary>
    /// <param name="keep">A version to leave as it is, such as one newer than <paramref name="version"/>.</param>
    /// <returns>Whether it set any.</returns>
    private static bool SetVersion(XElement package, string version, Func<string, bool>? keep = null)
    {
        var set = false;
        if (AltinnPackageReferences.VersionAttribute(package) is { } attribute && keep?.Invoke(attribute.Value) != true)
        {
            attribute.SetValue(version);
            set = true;
        }
        foreach (var element in package.Elements("Version").Where(element => keep?.Invoke(element.Value) != true))
        {
            element.SetValue(version);
            set = true;
        }
        return set;
    }

    /// <summary>
    /// Moves a reference's metadata, such as <c>PrivateAssets</c>, onto another reference to the same package, where
    /// that one does not set it. Metadata under a condition of its own moves beside the other reference's when the two
    /// conditions cannot hold at once, as with two values of one property.
    /// </summary>
    /// <returns>The metadata the other reference sets to another value where both apply, which is left out.</returns>
    private static List<string> MoveMetadata(XElement from, XElement to, Func<string, bool>? only = null)
    {
        var existing = MetadataOf(to);
        var leftOut = new List<string>();
        foreach (var item in MetadataOf(from).Where(item => only?.Invoke(item.Name) ?? true))
        {
            var set = existing.Where(other => string.Equals(other.Name, item.Name, StringComparison.OrdinalIgnoreCase));
            if (set.Any(other => other.Condition == item.Condition && other.Value == item.Value))
                continue;
            if (set.Any(other => !Exclusive(other.Condition, item.Condition)))
            {
                leftOut.Add(
                    item.Condition is null ? $"{item.Name}={item.Value}" : $"{item.Name}[{item.Condition}]={item.Value}"
                );
                continue;
            }

            // Where the moved aliases apply, the other reference had none of its own, so its types were in the global
            // namespace. They stay there beside the moved aliases.
            var value = IsAliases(item.Name) && !NamesGlobal(item.Value) ? "global," + item.Value : item.Value;
            if (item.Source is XAttribute attribute)
                to.SetAttributeValue(attribute.Name, value);
            else
                to.Add(new XElement(((XElement)item.Source).Name, ((XElement)item.Source).Attributes(), value));
        }

        return leftOut;
    }

    private static bool IsAliases(string name) => string.Equals(name, "Aliases", StringComparison.OrdinalIgnoreCase);

    private static bool NamesGlobal(string aliases) =>
        aliases.Split(',').Any(alias => string.Equals(alias.Trim(), "global", StringComparison.Ordinal));

    private static List<(string Name, string? Condition, string Value, XObject Source)> MetadataOf(XElement package) =>
        package
            .Attributes()
            .Where(a =>
                !a.Name.LocalName.Equals("Version", StringComparison.OrdinalIgnoreCase)
                && a.Name.LocalName is not ("Include" or "Condition")
            )
            .Select(a => (a.Name.LocalName, (string?)null, a.Value.Trim(), (XObject)a))
            .Concat(
                package
                    .Elements()
                    .Where(e => e.Name.LocalName != "Version")
                    .Select(e => (e.Name.LocalName, e.Attribute("Condition")?.Value.Trim(), e.Value.Trim(), (XObject)e))
            )
            .ToList();

    [GeneratedRegex(
        @"^'\$\((?<property>\w+)\)'\s*(?<operator>==|!=)\s*'(?<value>[^'$@%]*)'$",
        RegexOptions.None,
        matchTimeoutMilliseconds: 1000
    )]
    private static partial Regex PropertyEquals();

    /// <summary>
    /// Whether the two conditions cannot hold at once: each compares the same property to a literal value, both with
    /// <c>==</c> to two values, or one with <c>==</c> and the other with <c>!=</c> to the same value. A value that names a
    /// property, item or metadata can expand to the other one, and MSBuild compares two numbers or versions by value, so
    /// <c>1</c> and <c>01</c> are one value.
    /// </summary>
    private static bool Exclusive(string? first, string? second)
    {
        if (
            first is null
            || second is null
            || PropertyEquals().Match(first) is not { Success: true } a
            || PropertyEquals().Match(second) is not { Success: true } b
            || !string.Equals(
                a.Groups["property"].Value,
                b.Groups["property"].Value,
                StringComparison.OrdinalIgnoreCase
            )
        )
            return false;

        var sameValue = string.Equals(
            a.Groups["value"].Value,
            b.Groups["value"].Value,
            StringComparison.OrdinalIgnoreCase
        );
        return (a.Groups["operator"].Value, b.Groups["operator"].Value) switch
        {
            ("==", "==") => !sameValue
                && !(NumberOrVersion(a.Groups["value"].Value) && NumberOrVersion(b.Groups["value"].Value)),
            ("==", "!=") or ("!=", "==") => sameValue,
            _ => false,
        };
    }

    private static bool NumberOrVersion(string value) =>
        double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out _)
        || value.Trim().StartsWith("0x", StringComparison.OrdinalIgnoreCase)
        || Version.TryParse(value.Trim(), out _);

    /// <summary>The conditions on a reference and the elements around it, which decide when it applies.</summary>
    private static string EffectiveCondition(XElement element) =>
        string.Join(
            " and ",
            element.AncestorsAndSelf().Select(e => e.Attribute("Condition")?.Value.Trim()).OfType<string>().Reverse()
        );

    private IEnumerable<XElement> AppPackageReferences() =>
        (_doc.Root?.Elements("ItemGroup").Elements("PackageReference") ?? []).Where(x =>
            AppPackageName(x.Attribute("Include")?.Value) is not null
        );

    /// <summary>
    /// The references to <paramref name="packageName"/>, and to its pull request builds when it is an Altinn.App
    /// package.
    /// </summary>
    private IEnumerable<XElement> ConvertiblePackageReferences(string packageName) =>
        (GetPackageReferenceElement(packageName) ?? []).Concat(
            AppPackages.Contains(packageName, StringComparer.Ordinal)
                ? GetPackageReferenceElement(packageName + ExperimentalSuffix) ?? []
                : []
        );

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
        return [WorkspaceEdit.Replace(_projectFilePath, _originalBytes, buffer.ToArray())];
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
