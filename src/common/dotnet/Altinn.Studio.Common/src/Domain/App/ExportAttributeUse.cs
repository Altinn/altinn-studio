using System;
using System.Collections.Generic;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// An attribute in <c>.gitattributes</c> that makes <c>git archive</c> leave a file out or change it. A release is
/// read from such an archive and built from a clone of the commit, which these do not change.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum ExportAttributeKind
{
    /// <summary><c>export-ignore</c>, which leaves the file out.</summary>
    ExportIgnore,

    /// <summary><c>export-subst</c>, which replaces placeholders in the file.</summary>
    ExportSubst,
}

/// <summary>A <c>.gitattributes</c> that names an <see cref="ExportAttributeKind"/>.</summary>
/// <param name="File">The <c>.gitattributes</c>, in any folder.</param>
/// <param name="Attribute">The attribute it names.</param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record ExportAttributeUse(AppFilePath File, ExportAttributeKind Attribute)
{
    /// <summary>The attribute as the file writes it, such as <c>export-ignore</c>.</summary>
    public string Name => NameOf(Attribute);

    private static readonly ExportAttributeKind[] _kinds =
    [
        ExportAttributeKind.ExportIgnore,
        ExportAttributeKind.ExportSubst,
    ];

    /// <summary>The name of the file the reader reads these from.</summary>
    internal const string FileName = ".gitattributes";

    // Each attribute a line names in any form, as name, -name, !name or name=value, on a line that is not blank or a
    // comment. It finds more than git acts on, such as an attribute the same line unsets, and never less.
    internal static List<ExportAttributeKind> Read(string content)
    {
        var found = new List<ExportAttributeKind>();
        foreach (string line in content.Split('\n'))
        {
            string trimmed = line.TrimStart();
            if (trimmed.Length == 0 || trimmed[0] == '#')
            {
                continue;
            }

            foreach (string token in trimmed.Split([' ', '\t', '\r'], StringSplitOptions.RemoveEmptyEntries))
            {
                string name = token.TrimStart('-', '!').Split('=')[0];
                foreach (ExportAttributeKind attribute in _kinds)
                {
                    if (name == NameOf(attribute) && !found.Contains(attribute))
                    {
                        found.Add(attribute);
                    }
                }
            }
        }

        return found;
    }

    private static string NameOf(ExportAttributeKind attribute) =>
        attribute == ExportAttributeKind.ExportIgnore ? "export-ignore" : "export-subst";
}
