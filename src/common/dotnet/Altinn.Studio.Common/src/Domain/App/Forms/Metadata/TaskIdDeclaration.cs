using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// One scalar <c>taskId</c> as written. Both versions need the declaration. The v8 reader uses its
/// value to bind a task and the v9 check uses its position to report a property the app ignores.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class TaskIdDeclaration : MetadataProperty
{
    internal TaskIdDeclaration(NanoJsonProperty property, int previousEnd)
        : base(property, previousEnd)
    {
        Kind = property.Value.Type switch
        {
            NanoJsonType.String => TaskIdKind.String,
            NanoJsonType.Null => TaskIdKind.Null,
            _ => TaskIdKind.Invalid,
        };
        Value = property.Value.TryGetString(out var value) ? value : null;
    }

    /// <summary>What the property holds.</summary>
    public TaskIdKind Kind { get; }

    /// <summary>The decoded string, or <c>null</c> for other kinds.</summary>
    public string? Value { get; }
}

/// <summary>What a scalar <c>taskId</c> declaration holds.</summary>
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
