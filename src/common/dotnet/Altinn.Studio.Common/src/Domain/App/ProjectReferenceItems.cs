using System;
using System.Diagnostics.CodeAnalysis;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>Reference declarations in one MSBuild file before properties, conditions or package management apply.</summary>
/// <param name="Packages">The <c>PackageReference</c> items in declaration order.</param>
/// <param name="Projects">The <c>ProjectReference</c> items in declaration order.</param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record ProjectReferenceItems(
    ValueList<ProjectReferenceItems.Item> Packages,
    ValueList<ProjectReferenceItems.Item> Projects
)
{
    /// <summary>
    /// Parses the package and project reference declarations from an MSBuild file such as
    /// <c>.csproj</c> or <c>Directory.Build.props</c>, returning <c>false</c> when the bytes are
    /// not well-formed XML.
    /// </summary>
    public static bool TryParse(ReadOnlyMemory<byte> content, [NotNullWhen(true)] out ProjectReferenceItems? items)
    {
        if (ProjectFile.TryParse(content, out var file))
        {
            items = file.References;
            return true;
        }

        items = null;
        return false;
    }

    /// <summary>What an item element does to the items of its kind.</summary>
    public enum Operation
    {
        /// <summary><c>Include</c> adds an item.</summary>
        Include,

        /// <summary><c>Update</c> changes an item that an earlier element included.</summary>
        Update,

        /// <summary><c>Remove</c> takes an item away.</summary>
        Remove,
    }

    /// <summary>A package or project item as written in the file, before properties are resolved.</summary>
    /// <param name="Operation">What the element does.</param>
    /// <param name="Name">
    /// What <c>Include</c>, <c>Update</c> or <c>Remove</c> names: a package ID, or the path of a project.
    /// </param>
    /// <param name="Version">
    /// The <c>Version</c> attribute or element, which is empty when the file sets it to nothing and <c>null</c> when
    /// the file does not set it. An update with an empty value clears the version, and one without leaves it.
    /// </param>
    /// <param name="VersionOverride">The <c>VersionOverride</c> attribute or element, in the same way.</param>
    /// <param name="Conditional">
    /// Whether a condition decides if the element applies, or what its version or version override is.
    /// </param>
    /// <param name="VersionAttribute">Whether <c>Version</c> comes from an attribute on this item.</param>
    public sealed record Item(
        Operation Operation,
        string Name,
        string? Version,
        string? VersionOverride,
        bool Conditional,
        bool VersionAttribute
    );
}
