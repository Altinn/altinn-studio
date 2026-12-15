using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Altinn.Studio.Common.Serialization;
using static Altinn.Studio.Common.Domain.App.ProjectReferenceItems;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// What an MSBuild file, such as a <c>.csproj</c> or <c>Directory.Packages.props</c>, says in its
/// <see cref="ProjectFileDocument"/>: its properties, package references and central package versions, as written and
/// in the order they are written.
/// </summary>
/// <remarks>
/// It does not evaluate the file as MSBuild does. It ignores targets, notes only that the file imports another, and
/// notes only that a condition applies to a property or an item, so that whoever resolves the values can take such a
/// one for unknown.
/// </remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class ProjectFile
{
    // No version or target framework is longer, and a limit keeps properties that repeat each other from growing.
    private const int MaxValueLength = 4096;

    private ProjectFile(ProjectFileDocument document)
    {
        ImportsFiles = document.ImportsFiles;
        foreach (XmlSourceAttribute attribute in document.Root.Attributes)
        {
            if (Is(attribute.LocalName, "Sdk"))
            {
                Sdk = attribute.Value.Trim();
            }
        }

        var properties = new List<Property>(document.Properties.Count);
        foreach (ProjectPropertyEntry entry in document.Properties)
        {
            bool conditional =
                ProjectFileDocument.HasCondition(entry.Group) || ProjectFileDocument.HasCondition(entry.Node);
            properties.Add(new Property(entry.Node.LocalName, Text(entry.Node), conditional));
        }

        Properties = properties;
        References = new ProjectReferenceItems(Items(document.PackageReferences), Items(document.ProjectReferences));
        PackageVersions = Items(document.PackageVersions);
        var usings = new List<GlobalUsing>();
        foreach (ProjectItemEntry entry in document.Usings)
        {
            ReadUsing(entry, usings);
        }

        Usings = usings;
    }

    /// <summary>
    /// Whether the file has an <c>Import</c>, which can set properties and items that this does not read.
    /// </summary>
    public bool ImportsFiles { get; }

    /// <summary>
    /// The SDKs the <c>Project</c> element names, as written, such as <c>Microsoft.NET.Sdk.Web</c>, or <c>null</c>
    /// for a file that names none. The SDK decides which namespaces implicit usings import.
    /// </summary>
    public string? Sdk { get; }

    /// <summary>The properties the file sets, in order. A later one of the same name replaces an earlier one.</summary>
    public IReadOnlyList<Property> Properties { get; }

    /// <summary>The package and project reference declarations in this file.</summary>
    public ProjectReferenceItems References { get; }

    /// <summary>The <c>PackageVersion</c> elements of central package management, in order.</summary>
    public IReadOnlyList<Item> PackageVersions { get; }

    /// <summary>
    /// The global usings the file's <c>Using</c> items declare, in order, one for each name an item lists.
    /// </summary>
    public IReadOnlyList<GlobalUsing> Usings { get; }

    /// <summary>A property as written in the file, before the properties it refers to are resolved.</summary>
    /// <param name="Name">The name of the element.</param>
    /// <param name="Value">The text of the element.</param>
    /// <param name="Conditional">Whether a condition decides if it is set.</param>
    [SuppressMessage("Naming", "CA1716:Identifiers should not match keywords", Justification = "MSBuild's term.")]
    public sealed record Property(string Name, string Value, bool Conditional);

    /// <summary>
    /// A name in a <c>Using</c> item, which the SDK makes a <c>global using</c> directive of, before properties are
    /// resolved.
    /// </summary>
    /// <param name="Operation">What the item does.</param>
    /// <param name="Name">One of the names the item lists: a namespace, or a type when it is static.</param>
    /// <param name="Aliased">Whether the item gives it an alias, so that its types are not in scope by their names.</param>
    /// <param name="Static">Whether the item makes the members of a type, not a namespace, in scope.</param>
    /// <param name="Conditional">Whether a condition decides if the item applies, or what it says.</param>
    public sealed record GlobalUsing(Operation Operation, string Name, bool Aliased, bool Static, bool Conditional);

    /// <summary>What a document says.</summary>
    public static ProjectFile Read(ProjectFileDocument document)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        return new ProjectFile(document);
    }

    /// <summary>Parses a file's bytes, or returns <c>false</c> when it is not well-formed XML in UTF-8.</summary>
    internal static bool TryParse(ReadOnlyMemory<byte> content, [NotNullWhen(true)] out ProjectFile? file)
    {
        file = ProjectFileDocument.TryParse(content.Span, out ProjectFileDocument? document, out _)
            ? new ProjectFile(document)
            : null;
        return file is not null;
    }

    /// <summary>Parses a file's text, or returns <c>false</c> when it is not well-formed XML.</summary>
    internal static bool TryParse(string content, [NotNullWhen(true)] out ProjectFile? file)
    {
        // A host that decoded the file may have kept its byte order mark.
        file =
            TextContent.TryFrom(content.TrimStart('\uFEFF'), out TextContent? text)
            && ProjectFileDocument.TryParse(text, out ProjectFileDocument? document, out _)
                ? new ProjectFile(document)
                : null;
        return file is not null;
    }

    /// <summary>
    /// Sets the file's properties in a set of resolved ones, in order, as MSBuild does: a property gets the values
    /// that the properties it refers to have where it is set, not the ones they get later. A value is <c>null</c>
    /// when the property is set but to something unknown, which is so for one that a condition decides. Returns
    /// <c>false</c> when the budget does not cover the properties and the values they get.
    /// </summary>
    internal bool SetProperties(Dictionary<string, string?> resolved, WorkBudget budget)
    {
        foreach (Property property in Properties)
        {
            string? value = property.Conditional ? null : Expand(property.Value, resolved);
            if (!budget.Spend(1 + (value?.Length ?? 0)))
            {
                return false;
            }

            resolved[property.Name] = value;
        }

        return true;
    }

    /// <summary>
    /// Replaces each <c>$(Name)</c> in a value with the property's resolved value. Returns <c>null</c> when a
    /// property is not set or not known, when the value calls a property function, or when the result is longer
    /// than any value this model reads, since the result would then be unknown.
    /// </summary>
    internal static string? Expand(string? value, IReadOnlyDictionary<string, string?> resolved)
    {
        if (value is null || value.Length > MaxValueLength)
        {
            return null;
        }

        int start = value.IndexOf("$(", StringComparison.Ordinal);
        if (start < 0)
        {
            return value;
        }

        var result = new StringBuilder(value.Length);
        int position = 0;
        while (start >= 0)
        {
            int end = value.IndexOf(')', start);
            if (end < 0)
            {
                return null;
            }

            string name = value.Substring(start + 2, end - start - 2);
            if (
                !IsPropertyName(name)
                || !resolved.TryGetValue(name, out string? propertyValue)
                || propertyValue is null
                || result.Length + propertyValue.Length > MaxValueLength
            )
            {
                return null;
            }

            result.Append(value, position, start - position).Append(propertyValue);
            position = end + 1;
            start = value.IndexOf("$(", position, StringComparison.Ordinal);
        }

        // The text between the references counts too.
        result.Append(value, position, value.Length - position);
        return result.Length > MaxValueLength ? null : result.ToString();
    }

    private static bool IsPropertyName(string name)
    {
        if (name.Length == 0 || !(AsciiText.IsLetter(name[0]) || name[0] == '_'))
        {
            return false;
        }

        foreach (char c in name)
        {
            if (!AsciiText.IsLetterOrDigit(c) && c is not ('_' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    private static ValueList<Item> Items(ValueList<ProjectItemEntry> entries)
    {
        var items = new List<Item>(entries.Count);
        foreach (ProjectItemEntry entry in entries)
        {
            if (ReadItem(entry) is { } item)
            {
                items.Add(item);
            }
        }

        return [.. items];
    }

    // The attribute of an item that names what it includes, updates or removes, as MSBuild reads them: the last one.
    private static (Operation Operation, string Name)? Target(XmlSourceElement item)
    {
        (Operation, string)? target = null;
        foreach (XmlSourceAttribute attribute in item.Attributes)
        {
            Operation? operation =
                Is(attribute.LocalName, "Include") ? Operation.Include
                : Is(attribute.LocalName, "Update") ? Operation.Update
                : Is(attribute.LocalName, "Remove") ? Operation.Remove
                : null;
            if (operation is { } found)
            {
                target = (found, attribute.Value.Trim());
            }
        }

        return target;
    }

    // An item without a name to include, update or remove is not read.
    private static Item? ReadItem(ProjectItemEntry entry)
    {
        XmlSourceElement node = entry.Node;
        bool conditional = ProjectFileDocument.HasCondition(entry.Group);
        string? version = null;
        string? versionOverride = null;
        bool versionAttribute = false;
        foreach (XmlSourceAttribute attribute in node.Attributes)
        {
            if (Is(attribute.LocalName, "Condition"))
            {
                conditional = true;
            }
            else if (Is(attribute.LocalName, "Version"))
            {
                version = attribute.Value.Trim();
                versionAttribute = true;
            }
            else if (Is(attribute.LocalName, "VersionOverride"))
            {
                versionOverride = attribute.Value.Trim();
            }
        }

        // Metadata written as an element comes after the attributes, and so replaces what an attribute says.
        foreach (XmlSourceElement metadata in node.Children)
        {
            if (Is(metadata.LocalName, "Version"))
            {
                conditional |= ProjectFileDocument.HasCondition(metadata);
                version = Text(metadata);
                versionAttribute = false;
            }
            else if (Is(metadata.LocalName, "VersionOverride"))
            {
                conditional |= ProjectFileDocument.HasCondition(metadata);
                versionOverride = Text(metadata);
            }
        }

        return Target(node) is ({ } operation, { Length: > 0 } name)
            ? new Item(operation, name, version, versionOverride, conditional, versionAttribute)
            : null;
    }

    // A Using item lists its names as MSBuild lists items: separated by semicolons.
    private static void ReadUsing(ProjectItemEntry entry, List<GlobalUsing> usings)
    {
        if (Target(entry.Node) is not ({ } operation, { } names))
        {
            return;
        }

        XmlSourceElement node = entry.Node;
        bool conditional = ProjectFileDocument.HasCondition(entry.Group) || ProjectFileDocument.HasCondition(node);
        string? alias = null;
        string? isStatic = null;
        foreach (XmlSourceAttribute attribute in node.Attributes)
        {
            if (Is(attribute.LocalName, "Alias"))
            {
                alias = attribute.Value;
            }
            else if (Is(attribute.LocalName, "Static"))
            {
                isStatic = attribute.Value;
            }
        }

        foreach (XmlSourceElement metadata in node.Children)
        {
            if (Is(metadata.LocalName, "Alias"))
            {
                conditional |= ProjectFileDocument.HasCondition(metadata);
                alias = metadata.Text;
            }
            else if (Is(metadata.LocalName, "Static"))
            {
                conditional |= ProjectFileDocument.HasCondition(metadata);
                isStatic = metadata.Text;
            }
        }

        // The SDK writes an alias when the metadata is not empty, and a static using when it is true.
        bool aliased = alias is not null && alias.Trim().Length > 0;
        bool @static = Is(isStatic?.Trim(), "true");
        foreach (string name in names.Split(';'))
        {
            string trimmed = name.Trim();
            if (trimmed.Length > 0)
            {
                usings.Add(new GlobalUsing(operation, trimmed, aliased, @static, conditional));
            }
        }
    }

    // The text an element holds, without its child elements.
    private static string Text(XmlSourceElement element) => element.Text.Trim();

    private static bool Is(string? name, string expected) =>
        string.Equals(name, expected, StringComparison.OrdinalIgnoreCase);
}
