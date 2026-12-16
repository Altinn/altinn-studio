using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// An MSBuild file as it is written, such as the app's <c>.csproj</c>, <c>Directory.Build.props</c> or
/// <c>Directory.Packages.props</c>. It knows where the properties and items are written and nothing of what they mean:
/// <see cref="ProjectFile"/> gives what they say, and <see cref="ProjectFileWriter"/> changes them through
/// <see cref="Edit"/>.
/// </summary>
/// <remarks>
/// MSBuild reads the file, not the app library, so it has no version. Names of elements are read in any case, as
/// MSBuild reads the names of properties and items, and in any namespace.
/// </remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class ProjectFileDocument : IAppDocument
{
    internal const string PropertyGroup = "PropertyGroup";
    internal const string ItemGroup = "ItemGroup";

    private readonly XmlSource _xml;

    private ProjectFileDocument(TextContent content, XmlSource xml)
    {
        Content = content;
        _xml = xml;
        var properties = new List<XmlSourceElement>();
        var packageReferences = new List<XmlSourceElement>();
        var packageVersions = new List<XmlSourceElement>();
        var projectReferences = new List<XmlSourceElement>();
        var usings = new List<XmlSourceElement>();
        foreach (XmlSourceElement group in xml.Root.Children)
        {
            ImportsFiles |= Is(group, "Import") || Is(group, "ImportGroup");
            if (Is(group, PropertyGroup))
            {
                properties.AddRange(group.Children);
            }
            else if (Is(group, ItemGroup))
            {
                foreach (XmlSourceElement item in group.Children)
                {
                    List<XmlSourceElement>? items =
                        Is(item, "PackageReference") ? packageReferences
                        : Is(item, "PackageVersion") ? packageVersions
                        : Is(item, "ProjectReference") ? projectReferences
                        : Is(item, "Using") ? usings
                        : null;
                    items?.Add(item);
                }
            }
        }

        Properties = [.. properties];
        PackageReferences = [.. packageReferences];
        PackageVersions = [.. packageVersions];
        ProjectReferences = [.. projectReferences];
        Usings = [.. usings];
    }

    /// <summary>The text of the file.</summary>
    public TextContent Content { get; }

    /// <summary>
    /// The properties of the file's property groups, each a place to read from and to write to, in the order they are
    /// written. A property in a <c>Choose</c> or a target is not one of them.
    /// </summary>
    internal ValueList<XmlSourceElement> Properties { get; }

    /// <summary>The <c>PackageReference</c> items of the file's item groups, in the order they are written.</summary>
    internal ValueList<XmlSourceElement> PackageReferences { get; }

    /// <summary>
    /// The <c>PackageVersion</c> items of central package management, in the order they are written.
    /// </summary>
    internal ValueList<XmlSourceElement> PackageVersions { get; }

    /// <summary>The <c>ProjectReference</c> items of the file's item groups, in the order they are written.</summary>
    internal ValueList<XmlSourceElement> ProjectReferences { get; }

    /// <summary>
    /// The <c>Using</c> items of the file's item groups, which the SDK makes global <c>using</c> directives of, in the
    /// order they are written.
    /// </summary>
    internal ValueList<XmlSourceElement> Usings { get; }

    /// <summary>MSBuild reads a file of any shape that is XML, so nothing keeps the document from its parts.</summary>
    public ValueList<AppFileProblem> Problems { get; } = [];

    // Whether the file has an Import, which can set properties and items that the document does not hold.
    internal bool ImportsFiles { get; }

    internal XmlSourceElement Root => _xml.Root;

    /// <summary>Parses the bytes of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        ReadOnlySpan<byte> utf8,
        [NotNullWhen(true)] out ProjectFileDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        if (TextContent.TryDecode(utf8, out TextContent? content))
        {
            return TryParse(content, out document, out error);
        }

        document = null;
        error = new AppFileError.NotUtf8();
        return false;
    }

    /// <summary>
    /// Parses the text of the file, or says why nothing in it can be read. A document type declaration is read past,
    /// as MSBuild reads past it.
    /// </summary>
    public static bool TryParse(
        TextContent content,
        [NotNullWhen(true)] out ProjectFileDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        SerializationCompat.ThrowIfNull(content, nameof(content));
        if (XmlSource.TryRead(content.Value, ignoreDocumentType: true, out XmlSource? xml, out XmlReadError problem))
        {
            document = new ProjectFileDocument(content, xml);
            error = null;
            return true;
        }

        document = null;
        error = new AppFileError.NotXml(new TextPosition(problem.Line, problem.Column), problem.Message);
        return false;
    }

    /// <summary>Starts a set of changes to the file, for one or more writers.</summary>
    public AppFileEdit Edit() => new(this, Content, _xml);

    internal static bool Is(XmlSourceElement element, string localName) =>
        string.Equals(element.LocalName, localName, StringComparison.OrdinalIgnoreCase);

    // Whether a condition decides if an element applies.
    internal static bool HasCondition(XmlSourceElement element)
    {
        foreach (XmlSourceAttribute attribute in element.Attributes)
        {
            if (string.Equals(attribute.LocalName, "Condition", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
