using System.Collections.Generic;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>What a <see cref="VsCodeLaunchDocument"/> says: the program paths its configurations launch.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class VsCodeLaunch
{
    private VsCodeLaunch(VsCodeLaunchDocument document)
    {
        var programs = new List<VsCodeLaunchProgram>(document.Programs.Count);
        foreach (VsCodeLaunchProgramEntry entry in document.Programs)
        {
            programs.Add(new VsCodeLaunchProgram(entry, entry.Value));
        }

        Programs = [.. programs];
    }

    /// <summary>The <c>program</c> paths declared in the launch configuration, in order.</summary>
    public ValueList<VsCodeLaunchProgram> Programs { get; }

    /// <summary>What a document says.</summary>
    public static VsCodeLaunch Read(VsCodeLaunchDocument document)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        return new VsCodeLaunch(document);
    }
}

/// <summary>
/// A <c>program</c> path read from a <see cref="VsCodeLaunchDocument"/>. Only <see cref="VsCodeLaunch"/> creates one.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record VsCodeLaunchProgram
{
    internal VsCodeLaunchProgram(VsCodeLaunchProgramEntry entry, string path)
    {
        Entry = entry;
        Path = path;
    }

    /// <summary>The place in the document this program path was read from.</summary>
    public VsCodeLaunchProgramEntry Entry { get; }

    /// <summary>The program path string, such as <c>${workspaceFolder}/App/bin/Debug/net8.0/Altinn.App.dll</c>.</summary>
    public string Path { get; }
}
