using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Writes changes to a <see cref="VsCodeLaunchDocument"/> into an <see cref="AppFileEdit"/>. Everything it does not
/// change, including comments and spacing, stays as written.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class VsCodeLaunchWriter
{
    private readonly AppFileEdit _edit;
    private readonly VsCodeLaunchDocument _document;

    /// <summary>A writer into the changes of one document.</summary>
    public VsCodeLaunchWriter(AppFileEdit edit)
    {
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        _edit = edit;
        _document =
            edit.Document as VsCodeLaunchDocument
            ?? throw new ArgumentException("The changes are not to a VS Code launch configuration.", nameof(edit));
    }

    /// <summary>Sets the <c>program</c> path of a launch configuration.</summary>
    public void SetProgram(VsCodeLaunchProgramEntry program, string path)
    {
        SerializationCompat.ThrowIfNull(program, nameof(program));
        SerializationCompat.ThrowIfNull(path, nameof(path));
        if (!ReferenceEquals(program.Document, _document))
        {
            throw new ArgumentException("The program entry is not from the document being changed.", nameof(program));
        }

        _edit.Json.Replace(program.ValueNode, NanoJsonEdit.Quote(path));
    }
}
