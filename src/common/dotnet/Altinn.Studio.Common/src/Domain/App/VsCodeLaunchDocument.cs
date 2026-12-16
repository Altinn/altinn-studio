using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// A VS Code launch configuration (<c>.vscode/launch.json</c>) as it is written, with comments and trailing commas.
/// It knows where the <c>program</c> paths of launch configurations are written and nothing of what they mean:
/// <see cref="VsCodeLaunch"/> gives what they say, and <see cref="VsCodeLaunchWriter"/> changes them through
/// <see cref="Edit"/>.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class VsCodeLaunchDocument : IAppDocument
{
    private const string ConfigurationsName = "configurations";
    private const string ProgramName = "program";

    private readonly JsonObjectFile _file;

    private VsCodeLaunchDocument(JsonObjectFile file)
    {
        _file = file;
        var problems = new List<AppFileProblem>();
        var programs = new List<VsCodeLaunchProgramEntry>();
        using var lines = new TextLines(Content.Value);

        CollectPrograms(file.Root, lines, programs);

        int count = Find(file.Root, ConfigurationsName, out NanoJsonProperty written);
        if (count > 1)
        {
            problems.Add(
                new AppFileProblem(AppFileProblemKind.Repeated, "/" + ConfigurationsName, file.Range(written.Value))
            );
        }
        else if (count == 1 && written.Value.Type == NanoJsonType.Array)
        {
            foreach (NanoJsonValue configuration in written.Value.EnumerateArray())
            {
                if (configuration.Type != NanoJsonType.Object)
                {
                    continue;
                }

                CollectPrograms(configuration, lines, programs);
                foreach (NanoJsonProperty property in configuration.EnumerateObject())
                {
                    if (
                        property.Value.Type == NanoJsonType.Object
                        && (
                            property.IsPropertyName("windows".AsSpan())
                            || property.IsPropertyName("osx".AsSpan())
                            || property.IsPropertyName("linux".AsSpan())
                        )
                    )
                    {
                        CollectPrograms(property.Value, lines, programs);
                    }
                }
            }
        }
        else if (count == 1 && written.Value.Type != NanoJsonType.Null)
        {
            problems.Add(
                new AppFileProblem(AppFileProblemKind.WrongType, "/" + ConfigurationsName, file.Range(written.Value))
            );
        }

        Programs = [.. programs];
        Problems = [.. problems];
    }

    /// <summary>The text of the file.</summary>
    public TextContent Content => _file.Content;

    /// <summary>The <c>program</c> string properties in the file, in the order they are written.</summary>
    public ValueList<VsCodeLaunchProgramEntry> Programs { get; }

    /// <summary>
    /// What kept the document from finding its parts: <c>configurations</c> written twice, or not written as an array.
    /// </summary>
    public ValueList<AppFileProblem> Problems { get; }

    /// <summary>Parses the bytes of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        ReadOnlySpan<byte> utf8,
        [NotNullWhen(true)] out VsCodeLaunchDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        document = JsonObjectFile.TryRead(utf8, out JsonObjectFile? file, out error)
            ? new VsCodeLaunchDocument(file)
            : null;
        return document is not null;
    }

    /// <summary>Parses the text of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        TextContent content,
        [NotNullWhen(true)] out VsCodeLaunchDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        document = JsonObjectFile.TryRead(content, out JsonObjectFile? file, out error)
            ? new VsCodeLaunchDocument(file)
            : null;
        return document is not null;
    }

    /// <summary>Starts a set of changes to the file, for one or more writers.</summary>
    public AppFileEdit Edit() => new(this, Content);

    private void CollectPrograms(NanoJsonValue container, TextLines lines, List<VsCodeLaunchProgramEntry> programs)
    {
        foreach (NanoJsonProperty property in container.EnumerateObject())
        {
            if (property.IsPropertyName(ProgramName.AsSpan()) && property.Value.TryGetString(out string? value))
            {
                programs.Add(
                    new VsCodeLaunchProgramEntry(
                        this,
                        property.Value,
                        value,
                        lines.Range(property.Value.Start, property.Value.End)
                    )
                );
            }
        }
    }

    private static int Find(NanoJsonValue container, string name, out NanoJsonProperty last)
    {
        last = default;
        if (container.Type != NanoJsonType.Object)
        {
            return 0;
        }

        int count = 0;
        foreach (NanoJsonProperty property in container.EnumerateObject())
        {
            if (property.IsPropertyName(name.AsSpan()))
            {
                last = property;
                count++;
            }
        }

        return count;
    }
}

/// <summary>
/// One <c>program</c> string value in a <see cref="VsCodeLaunchDocument"/>: a place to read from and write to.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class VsCodeLaunchProgramEntry
{
    internal VsCodeLaunchProgramEntry(
        VsCodeLaunchDocument document,
        NanoJsonValue valueNode,
        string value,
        TextRange range
    )
    {
        Document = document;
        ValueNode = valueNode;
        Value = value;
        Range = range;
    }

    /// <summary>Where the program value is written.</summary>
    public TextRange Range { get; }

    internal VsCodeLaunchDocument Document { get; }

    internal NanoJsonValue ValueNode { get; }

    internal string Value { get; }
}
