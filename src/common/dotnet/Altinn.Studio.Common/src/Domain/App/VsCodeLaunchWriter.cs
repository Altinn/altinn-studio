using System;
using System.Text;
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

    /// <summary>Replaces bounded file names in launch program paths.</summary>
    public bool ReplaceFileReference(string currentFileName, string newFileName)
    {
        SerializationCompat.ThrowIfNull(currentFileName, nameof(currentFileName));
        SerializationCompat.ThrowIfNull(newFileName, nameof(newFileName));
        if (currentFileName.Length == 0 || currentFileName == newFileName)
            return false;
        bool changed = false;
        foreach (var program in _document.Programs)
        {
            var value = program.Path;
            StringBuilder? builder = null;
            int copied = 0;
            foreach (var (at, index, end) in FileReferences.In(value, currentFileName))
            {
                // Launch paths keep the text from the search that found the first bounded name.
                if (builder is null)
                {
                    builder = new StringBuilder();
                    copied = at;
                }
                builder.Append(value, copied, index - copied).Append(newFileName);
                copied = end;
            }
            if (builder is null)
                continue;
            var updated = builder.Append(value, copied, value.Length - copied).ToString();
            if (updated == value)
                continue;
            SetProgram(program, updated);
            changed = true;
        }
        return changed;
    }
}
