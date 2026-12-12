using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// One v8 <c>taskId</c> property. Positions are zero-based UTF-16 offsets into the decoded text.
/// A range includes its first character and excludes its end.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class TaskIdDeclaration
{
    internal TaskIdDeclaration(NanoJsonProperty property, int previousEnd)
    {
        PreviousEnd = previousEnd;
        Start = property.Key.Start;
        NameEnd = property.Key.End;
        ValueStart = property.Value.Start;
        End = property.Value.End;
        Kind = property.Value.Type switch
        {
            NanoJsonType.String => TaskIdKind.String,
            NanoJsonType.Null => TaskIdKind.Null,
            _ => TaskIdKind.Invalid,
        };
        Value = property.Value.TryGetString(out var value) ? value : null;
    }

    /// <summary>The position after the previous value, or after the opening brace for the first property.</summary>
    public int PreviousEnd { get; }

    /// <summary>The opening quote of the property name.</summary>
    public int Start { get; }

    /// <summary>The position after the closing quote of the property name.</summary>
    public int NameEnd { get; }

    /// <summary>The start of the value, including the opening quote for a string.</summary>
    public int ValueStart { get; }

    /// <summary>The position after the entire value, including the closing quote for a string.</summary>
    public int End { get; }

    /// <summary>What the property holds.</summary>
    public TaskIdKind Kind { get; }

    /// <summary>The decoded string, or <c>null</c> for other kinds.</summary>
    public string? Value { get; }
}

/// <summary>What a v8 <c>taskId</c> declaration holds.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum TaskIdKind
{
    /// <summary>A task ID or the empty string.</summary>
    [SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Matches JSON terminology.")]
    String,

    /// <summary>An explicit JSON null.</summary>
    Null,

    /// <summary>A value other than a string or null.</summary>
    Invalid,
}
