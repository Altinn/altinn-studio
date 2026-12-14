using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.Upgrade.ProjectFile;

/// <summary>
/// Upgrade the csproj file
/// </summary>
internal sealed partial class ProjectFileRewriter
{
    private static readonly (string Package, string[] RelPath)[] _packagesInfo =
    {
        (
            Package: "Altinn.App.Core",
            RelPath: new[] { "src", "App", "backend", "src", "Altinn.App.Core", "Altinn.App.Core.csproj" }
        ),
        (
            Package: "Altinn.App.Api",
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
    private readonly string _targetVersion;
    private readonly string _targetFramework;

    /// <summary>
    /// Initializes a new instance of the <see cref="ProjectFileRewriter"/> class.
    /// </summary>
    /// <param name="projectFilePath"></param>
    /// <param name="targetVersion"></param>
    /// <param name="targetFramework"></param>
    public ProjectFileRewriter(
        string projectFilePath,
        string targetVersion = "8.0.0",
        string targetFramework = "net8.0"
    )
    {
        _projectFilePath = projectFilePath;
        _targetVersion = targetVersion;
        var xmlString = File.ReadAllText(projectFilePath);
        _doc = XDocument.Parse(xmlString);
        _originalDoc = XDocument.Parse(xmlString);
        _targetFramework = targetFramework;
    }

    /// <summary>
    /// The Altinn.App packages that are released together, at one version.
    /// </summary>
    internal static readonly string[] AppPackages = ["Altinn.App.Api", "Altinn.App.Core", "Altinn.App.Clients.Fiks"];

    /// <summary>
    /// The suffix pull request builds of the Altinn.App packages carry, as in <c>Altinn.App.Api.Experimental</c>.
    /// </summary>
    internal const string ExperimentalSuffix = ".Experimental";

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
    /// Upgrades and writes an upgraded version of the project file to disk. Every Altinn.App package moves to the
    /// target version, and a pull request build (<c>Altinn.App.Api.Experimental</c>) moves to the released package
    /// of that name.
    /// </summary>
    /// <returns>The pull request builds that were moved to the released package, with the versions they had.</returns>
    public async Task<IReadOnlyList<PullRequestBuild>> Upgrade(
        bool preserveNewerPackageVersions = false,
        CancellationToken cancellationToken = default
    )
    {
        var target = NuGetVersion.Parse(_targetVersion);
        var replaced = new List<(string Package, string? Version, List<string> LeftOut, XElement Into)>();
        foreach (var package in AppPackageReferences().ToList())
        {
            var include = package.Attribute("Include")?.Value ?? "";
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
                package.SetAttributeValue("Include", name);
                SetVersion(package, _targetVersion);
                continue;
            }

            SetVersion(
                package,
                _targetVersion,
                keep: value =>
                    preserveNewerPackageVersions
                    && PinnedPackageVersion.Parse(value) is { } version
                    && version >= target
            );
        }

        IgnoreWarnings("1591", "1998"); // Require xml doc and await in async methods

        RewriteTargetFramework();

        await Save(cancellationToken);
        return replaced.Select(r => new PullRequestBuild(r.Package, r.Version, r.LeftOut, VersionOf(r.Into))).ToList();
    }

    /// <summary>Removes every <c>PackageReference</c> to <paramref name="packageName"/>.</summary>
    /// <returns>Whether the project referenced the package at all, so the caller can report accurately.</returns>
    public async Task<bool> RemovePackageReference(string packageName)
    {
        var packageElements = GetPackageReferenceElement(packageName);
        packageElements?.ForEach(e => e.Remove());
        await Save();
        return packageElements is { Count: > 0 };
    }

    public async Task SetTargetFramework(CancellationToken cancellationToken = default)
    {
        RewriteTargetFramework();
        await Save(cancellationToken);
    }

    private void RewriteTargetFramework()
    {
        foreach (var element in GetTargetFrameworkElement() ?? [])
            element.SetValue(_targetFramework);
    }

    /// <summary>Whether the project names its assembly <paramref name="name"/>.</summary>
    public bool NamesAssembly(string name) => AssemblyNames(name).Count > 0;

    /// <summary>
    /// Renames the assembly from <paramref name="from"/> to <paramref name="to"/>. The root namespace stays: without one
    /// in the project, the SDK takes it from the project file's name, not the assembly's.
    /// </summary>
    /// <returns>Whether the project named the assembly <paramref name="from"/>.</returns>
    public async Task<bool> RenameAssembly(string from, string to)
    {
        var renamed = AssemblyNames(from);
        if (renamed.Count == 0)
            return false;

        foreach (var name in renamed)
            name.SetValue(to);
        await Save();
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
    public async Task<ImplicitUsingsChange> EnableImplicitUsings(params string[] namespaces)
    {
        var enabledImplicitUsings = EnableImplicitUsingsProperty();
        var addedNamespaces = namespaces.Where(AddGlobalUsing).ToArray();
        await Save();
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
        GetPackageReferenceElement(packageName)?.Select(e => e.Attribute("Version")?.Value).ToList() ?? [];

    /// <summary>
    /// Sets the <c>Version</c> attribute of existing <c>PackageReference</c> elements. Used to raise
    /// explicit package versions to the floors a newer Altinn.App version requires (NU1605 downgrades).
    /// Only packages already referenced explicitly are updated; the returned set is those that were
    /// found and changed, so the caller can report packages that need a manual reference added.
    /// </summary>
    /// <param name="versionsByPackage">Package id → required version.</param>
    /// <returns>The package ids that had an explicit reference and were updated.</returns>
    public async Task<IReadOnlyCollection<string>> SetPackageReferenceVersions(
        IReadOnlyDictionary<string, string> versionsByPackage
    )
    {
        var updated = new List<string>();
        foreach (var (packageName, version) in versionsByPackage)
        {
            var packageElements = GetPackageReferenceElement(packageName);
            if (packageElements is null || packageElements.Count == 0)
            {
                continue;
            }

            packageElements.ForEach(e => e.SetAttributeValue("Version", version));
            updated.Add(packageName);
        }

        await Save();
        return updated;
    }

    /// <summary>
    /// Checks that every declared package being converted has a source project available.
    /// </summary>
    private void ValidateProjectReferences(string repoRoot)
    {
        foreach (var (packageName, relativePath) in _packagesInfo)
        {
            if (!ConvertiblePackageReferences(packageName).Any())
                continue;
            var project = Path.Combine(repoRoot, Path.Combine(relativePath));
            if (!File.Exists(project))
                throw new InvalidOperationException(
                    $"Project file not found: {project}. Cannot convert {packageName} safely."
                );
        }
    }

    /// <summary>
    /// Converts package references to project references for local development.
    /// Updates the target framework in the same edit, after validating the source projects.
    /// </summary>
    /// <returns>
    /// Metadata, such as <c>Aliases</c>, of a reference that joined another under the same conditions, which that one
    /// sets to another value and is left out.
    /// </returns>
    public async Task<IReadOnlyList<string>> ConvertToProjectReferences(
        string repoRoot,
        CancellationToken cancellationToken = default
    )
    {
        ValidateProjectReferences(repoRoot);
        var leftOut = new List<string>();

        var projectDir = Path.GetDirectoryName(_projectFilePath);
        if (projectDir == null)
        {
            throw new InvalidOperationException($"Could not determine directory for project file: {_projectFilePath}");
        }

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

        RewriteTargetFramework();
        await Save(cancellationToken);
        return leftOut;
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
        package.Attribute("Version")?.Value ?? package.Element("Version")?.Value;

    /// <summary>
    /// Sets the version everywhere the reference names it: the attribute and every element, including those under a
    /// condition of their own.
    /// </summary>
    /// <param name="keep">A version to leave as it is, such as one newer than <paramref name="version"/>.</param>
    private static void SetVersion(XElement package, string version, Func<string, bool>? keep = null)
    {
        if (package.Attribute("Version") is { } attribute && keep?.Invoke(attribute.Value) != true)
            attribute.SetValue(version);
        foreach (var element in package.Elements("Version").Where(element => keep?.Invoke(element.Value) != true))
            element.SetValue(version);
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
            .Where(a => a.Name.LocalName is not ("Include" or "Version" or "Condition"))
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
            .Where(x => string.Equals(x.Attribute("Include")?.Value, packageName, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private async Task Save(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Compare the current document with the original to detect actual changes
        // This comparison ignores formatting differences and only checks semantic changes
        if (XNode.DeepEquals(_doc, _originalDoc))
        {
            return;
        }

        XmlWriterSettings xws = new XmlWriterSettings();
        xws.Async = true;
        xws.OmitXmlDeclaration = true;
        xws.Indent = true;
        xws.Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var originalBytes = await File.ReadAllBytesAsync(_projectFilePath, cancellationToken);
        try
        {
            await using XmlWriter xw = XmlWriter.Create(_projectFilePath, xws);
            await _doc.WriteToAsync(xw, cancellationToken);
            await xw.FlushAsync();
        }
        catch
        {
            // A failed or canceled write must not leave a partially rewritten project file.
            await File.WriteAllBytesAsync(_projectFilePath, originalBytes, CancellationToken.None);
            throw;
        }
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
