using System;
using System.Collections.Generic;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Writes what MSBuild reads in a project file, into an <see cref="AppFileEdit"/>. Everything it does not change stays
/// as written. What it adds is written as the file's own elements are, in the namespace of the file.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class ProjectFileWriter
{
    private readonly AppFileEdit _edit;
    private readonly ProjectFileDocument _document;
    private readonly HashSet<XmlSourceElement> _removed = [];
    private readonly HashSet<string> _addedProjectReferences = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A writer into the changes of one document.</summary>
    public ProjectFileWriter(AppFileEdit edit)
    {
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        _edit = edit;
        _document =
            edit.Document as ProjectFileDocument
            ?? throw new ArgumentException("The changes are not to a project file.", nameof(edit));
    }

    /// <summary>
    /// Removes every <c>PackageReference</c> item that includes a package, and an item group that is left with nothing
    /// in it. Returns whether the file had one.
    /// </summary>
    /// <param name="packageId">The ID of the package, in any case, as NuGet reads it.</param>
    public bool RemovePackageReference(string packageId)
    {
        SerializationCompat.ThrowIfNull(packageId, nameof(packageId));
        return RemoveItems(
            _document.PackageReferences,
            reference => string.Equals(Include(reference), packageId, StringComparison.OrdinalIgnoreCase)
        );
    }

    /// <summary>
    /// Removes every <c>None</c> and <c>Content</c> item that includes or updates exactly one file in the project's
    /// folder, and an item group that is left with nothing in it. Returns whether the file had one.
    /// </summary>
    /// <param name="fileName">
    /// The name of the file, in any case. An item that writes it after <c>.\</c> or <c>./</c> names it too.
    /// </param>
    public bool RemoveFileItems(string fileName)
    {
        SerializationCompat.ThrowIfNull(fileName, nameof(fileName));
        return RemoveItems(_document.FileItems, item => NamesFile(item, fileName));
    }

    private bool RemoveItems(ValueList<XmlSourceElement> items, Func<XmlSourceElement, bool> matches)
    {
        var groups = new List<XmlSourceElement>();
        foreach (XmlSourceElement item in items)
        {
            if (_removed.Contains(item) || !matches(item))
            {
                continue;
            }

            _removed.Add(item);
            _edit.Xml.Remove(item);
            var group = ProjectFileDocument.Group(item);
            if (!groups.Contains(group))
            {
                groups.Add(group);
            }
        }

        foreach (XmlSourceElement group in groups)
        {
            if (HoldsNothingElse(group))
            {
                _removed.Add(group);
                _edit.Xml.Remove(group);
            }
        }

        return groups.Count > 0;
    }

    /// <summary>
    /// Sets the version of every <c>PackageReference</c> item that includes a package. An item that writes its version
    /// in a <c>Version</c> child element keeps it there, one that writes it in a <c>Version</c> attribute keeps the
    /// attribute name, and one that writes neither gets a <c>Version</c> attribute. Returns whether the file had one.
    /// </summary>
    /// <param name="packageId">The ID of the package, in any case, as NuGet reads it.</param>
    /// <param name="version">The version to write.</param>
    public bool SetPackageReferenceVersion(string packageId, string version)
    {
        SerializationCompat.ThrowIfNull(packageId, nameof(packageId));
        SerializationCompat.ThrowIfNull(version, nameof(version));
        bool found = false;
        foreach (XmlSourceElement reference in _document.PackageReferences)
        {
            if (
                _removed.Contains(reference)
                || !string.Equals(Include(reference), packageId, StringComparison.OrdinalIgnoreCase)
            )
            {
                continue;
            }

            found = true;
            SetVersion(reference, version);
        }

        return found;
    }

    /// <summary>
    /// Makes every <c>PackageReference</c> item that includes a package include another one, at a version, and keeps
    /// what else the item says. Returns whether the file had one.
    /// </summary>
    /// <param name="packageId">The ID of the package, in any case, as NuGet reads it.</param>
    /// <param name="replacementId">The ID of the package to include instead.</param>
    /// <param name="version">The version of that package, written where the item has its version.</param>
    public bool ReplacePackageReference(string packageId, string replacementId, string version)
    {
        SerializationCompat.ThrowIfNull(packageId, nameof(packageId));
        SerializationCompat.ThrowIfNull(replacementId, nameof(replacementId));
        SerializationCompat.ThrowIfNull(version, nameof(version));
        bool found = false;
        foreach (XmlSourceElement reference in _document.PackageReferences)
        {
            if (
                _removed.Contains(reference)
                || IncludeAttribute(reference) is not { } include
                || !string.Equals(include.Value.Trim(), packageId, StringComparison.OrdinalIgnoreCase)
            )
            {
                continue;
            }

            found = true;
            _edit.Xml.SetValue(include, replacementId);
            SetVersion(reference, version);
        }

        return found;
    }

    /// <summary>Replaces a property value wherever it occurs, leaving other configurations alone.</summary>
    public bool ReplacePropertyValue(string name, string oldValue, string newValue)
    {
        SerializationCompat.ThrowIfNull(name, nameof(name));
        SerializationCompat.ThrowIfNull(oldValue, nameof(oldValue));
        SerializationCompat.ThrowIfNull(newValue, nameof(newValue));
        bool replaced = false;
        foreach (XmlSourceElement property in _document.Properties)
        {
            if (
                ProjectFileDocument.Is(property, name)
                && string.Equals(property.Text.Trim(), oldValue, StringComparison.Ordinal)
            )
            {
                _edit.Xml.SetText(property, newValue);
                replaced = true;
            }
        }

        return replaced;
    }

    /// <summary>
    /// Sets a property to a value: in every property group that sets it, whatever its condition, and otherwise in the
    /// first property group without a condition, or in a new one at the start of the file.
    /// </summary>
    /// <param name="name">The name of the property, in any case, as MSBuild reads it.</param>
    /// <param name="value">The value, which is written as text.</param>
    public void SetProperty(string name, string value)
    {
        SerializationCompat.ThrowIfNull(name, nameof(name));
        SerializationCompat.ThrowIfNull(value, nameof(value));
        bool set = false;
        foreach (XmlSourceElement property in _document.Properties)
        {
            if (!ProjectFileDocument.Is(property, name))
            {
                continue;
            }

            set = true;
            if (property.Children.Count > 0 || !string.Equals(property.Text.Trim(), value, StringComparison.Ordinal))
            {
                _edit.Xml.SetText(property, value);
            }
        }

        if (set)
        {
            return;
        }

        var added = Element(name, value);
        if (FirstGroup(ProjectFileDocument.PropertyGroup) is { } group)
        {
            _edit.Xml.Append(group, added);
        }
        else
        {
            AddFirst(Element(ProjectFileDocument.PropertyGroup).With(added));
        }
    }

    /// <summary>
    /// Makes sure the file ignores compiler warning codes in <c>NoWarn</c>. Adds <c>NoWarn</c> starting with
    /// <c>$(NoWarn)</c> to the first property group without a condition when the file has none, appends missing codes
    /// when it has one, and leaves the file alone when it has more than one. Returns whether it changed anything.
    /// </summary>
    /// <param name="warningCodes">The warning codes to suppress, such as <c>1591</c> or <c>1998</c>.</param>
    public bool IgnoreWarnings(params string[] warningCodes)
    {
        SerializationCompat.ThrowIfNull(warningCodes, nameof(warningCodes));
        if (warningCodes.Length == 0)
        {
            return false;
        }

        foreach (string code in warningCodes)
        {
            SerializationCompat.ThrowIfNull(code, nameof(warningCodes));
        }

        var noWarns = new List<XmlSourceElement>();
        foreach (XmlSourceElement property in _document.Properties)
        {
            if (ProjectFileDocument.Is(property, "NoWarn"))
            {
                noWarns.Add(property);
            }
        }

        if (noWarns.Count == 0)
        {
            var added = Element("NoWarn", "$(NoWarn);" + string.Join(";", warningCodes));
            if (FirstGroup(ProjectFileDocument.PropertyGroup) is { } group)
            {
                _edit.Xml.Append(group, added);
            }
            else
            {
                AddFirst(Element(ProjectFileDocument.PropertyGroup).With(added));
            }

            return true;
        }

        if (noWarns.Count > 1)
        {
            return false;
        }

        XmlSourceElement existing = noWarns[0];
        string value = existing.Text.Trim();
        string updated = value;
        foreach (string code in warningCodes)
        {
            if (code.Length > 0 && updated.IndexOf(code, StringComparison.Ordinal) < 0)
            {
                updated = updated.Length == 0 ? code : updated + ";" + code;
            }
        }

        if (existing.Children.Count > 0 || !string.Equals(updated, value, StringComparison.Ordinal))
        {
            _edit.Xml.SetText(existing, updated);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Adds a <c>Using</c> item for a namespace, which the SDK makes a <c>global using</c> directive of. It joins the
    /// first item group without a condition that has <c>Using</c> items. Otherwise it is in a new item group after the
    /// first property group without a condition, or at the start of the file.
    /// </summary>
    public void AddGlobalUsing(string @namespace)
    {
        SerializationCompat.ThrowIfNull(@namespace, nameof(@namespace));
        var item = Element("Using").With("Include", @namespace);
        foreach (XmlSourceElement existing in _document.Usings)
        {
            var existingGroup = ProjectFileDocument.Group(existing);
            if (!ProjectFileDocument.HasCondition(existingGroup) && !_removed.Contains(existingGroup))
            {
                _edit.Xml.Append(existingGroup, item);
                return;
            }
        }

        var group = Element(ProjectFileDocument.ItemGroup).With(item);
        if (FirstGroup(ProjectFileDocument.PropertyGroup) is { } properties)
        {
            _edit.Xml.InsertAfter(properties, group);
        }
        else
        {
            AddFirst(group);
        }
    }

    /// <summary>
    /// Adds <c>ProjectReference</c> items for project paths that the file does not already include. They join the
    /// first item group without a condition that has <c>ProjectReference</c> items. Otherwise they are added together
    /// in a new item group at the end of the file. Returns whether any item was added.
    /// </summary>
    /// <param name="projectPaths">The project paths to include.</param>
    public bool AddProjectReferences(params string[] projectPaths)
    {
        SerializationCompat.ThrowIfNull(projectPaths, nameof(projectPaths));
        if (projectPaths.Length == 0)
        {
            return false;
        }

        foreach (string path in projectPaths)
        {
            SerializationCompat.ThrowIfNull(path, nameof(projectPaths));
        }

        var existing = new HashSet<string>(_addedProjectReferences, StringComparer.OrdinalIgnoreCase);
        XmlSourceElement? targetGroup = null;
        foreach (XmlSourceElement reference in _document.ProjectReferences)
        {
            if (_removed.Contains(reference))
            {
                continue;
            }

            if (Include(reference) is { Length: > 0 } include)
            {
                existing.Add(NormalizeProjectPath(include));
            }

            var currentGroup = ProjectFileDocument.Group(reference);
            if (
                targetGroup is null
                && !ProjectFileDocument.HasCondition(currentGroup)
                && !_removed.Contains(currentGroup)
            )
            {
                targetGroup = currentGroup;
            }
        }

        var toAdd = new List<string>(projectPaths.Length);
        foreach (string path in projectPaths)
        {
            string trimmed = path.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            string normalized = NormalizeProjectPath(trimmed);
            if (existing.Add(normalized))
            {
                _addedProjectReferences.Add(normalized);
                toAdd.Add(trimmed);
            }
        }

        if (toAdd.Count == 0)
        {
            return false;
        }

        if (targetGroup is not null)
        {
            foreach (string path in toAdd)
            {
                _edit.Xml.Append(targetGroup, Element("ProjectReference").With("Include", path));
            }

            return true;
        }

        var group = Element(ProjectFileDocument.ItemGroup);
        foreach (string path in toAdd)
        {
            group.With(Element("ProjectReference").With("Include", path));
        }

        _edit.Xml.Append(_document.Root, group);
        return true;
    }

    private static string NormalizeProjectPath(string path) => path.Trim().Replace('\\', '/');

    private XmlNewElement Element(string name, string? text = null) =>
        new(_document.Root.NamespaceUri, name, text: text);

    private void AddFirst(XmlNewElement element)
    {
        foreach (XmlSourceElement child in _document.Root.Children)
        {
            if (!_removed.Contains(child))
            {
                _edit.Xml.InsertBefore(child, element);
                return;
            }
        }

        _edit.Xml.Append(_document.Root, element);
    }

    private XmlSourceElement? FirstGroup(string name)
    {
        foreach (XmlSourceElement group in _document.Root.Children)
        {
            if (
                ProjectFileDocument.Is(group, name)
                && !ProjectFileDocument.HasCondition(group)
                && !_removed.Contains(group)
            )
            {
                return group;
            }
        }

        return null;
    }

    // Whether everything in a group has been removed, and nothing is written in it but whitespace: a comment keeps it.
    private bool HoldsNothingElse(XmlSourceElement group)
    {
        string text = _document.Content.Value;
        int at = group.StartTagEnd;
        foreach (XmlSourceElement child in group.Children)
        {
            if (!_removed.Contains(child) || !IsWhitespace(text, at, child.Start))
            {
                return false;
            }

            at = child.End;
        }

        return IsWhitespace(text, at, group.EndTagStart);
    }

    private static bool IsWhitespace(string text, int start, int end)
    {
        for (int i = start; i < end; i++)
        {
            if (!char.IsWhiteSpace(text[i]))
            {
                return false;
            }
        }

        return true;
    }

    private void SetVersion(XmlSourceElement reference, string version)
    {
        bool hasChild = false;
        foreach (XmlSourceElement child in reference.Children)
        {
            if (!ProjectFileDocument.Is(child, "Version"))
            {
                continue;
            }

            hasChild = true;
            if (child.Children.Count > 0 || !string.Equals(child.Text.Trim(), version, StringComparison.Ordinal))
            {
                _edit.Xml.SetText(child, version);
            }
        }

        if (hasChild)
        {
            return;
        }

        foreach (XmlSourceAttribute attribute in reference.Attributes)
        {
            if (
                attribute.NamespaceUri.Length == 0
                && string.Equals(attribute.LocalName, "Version", StringComparison.OrdinalIgnoreCase)
            )
            {
                if (!string.Equals(attribute.Value, version, StringComparison.Ordinal))
                {
                    _edit.Xml.SetValue(attribute, version);
                }

                return;
            }
        }

        _edit.Xml.AddAttribute(reference, "Version", version);
    }

    private static bool NamesFile(XmlSourceElement item, string fileName)
    {
        foreach (XmlSourceAttribute attribute in item.Attributes)
        {
            if (
                !string.Equals(attribute.LocalName, "Include", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(attribute.LocalName, "Update", StringComparison.OrdinalIgnoreCase)
            )
            {
                continue;
            }

            string name = attribute.Value.Trim();
            if (name.StartsWith(".\\", StringComparison.Ordinal) || name.StartsWith("./", StringComparison.Ordinal))
            {
                name = name.Substring(2);
            }

            if (string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string? Include(XmlSourceElement item) => IncludeAttribute(item)?.Value.Trim();

    private static XmlSourceAttribute? IncludeAttribute(XmlSourceElement item)
    {
        foreach (XmlSourceAttribute attribute in item.Attributes)
        {
            if (string.Equals(attribute.LocalName, "Include", StringComparison.OrdinalIgnoreCase))
            {
                return attribute;
            }
        }

        return null;
    }
}
