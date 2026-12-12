using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>The metadata a task uses to create and save form data.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class DataTypeAppLogic
{
    internal DataTypeAppLogic(NanoJsonValue logic, bool repeated)
    {
        bool invalid = repeated || logic.Type is not (NanoJsonType.Object or NanoJsonType.Null);
        var model = Read(logic, "classRef", ref invalid);
        var create = Read(logic, "autoCreate", ref invalid);
        var shadow = Read(logic, "shadowFields", ref invalid);
        var target = Read(shadow, "saveToDataType", ref invalid);

        ClassRef = model.TryGetString(out var name) ? name : null;
        AutoCreate = create.TryGetBool(out var enabled) && enabled;
        SaveShadowFieldsTo = target.TryGetString(out var id) ? id : null;
        IsInvalid =
            invalid
            || model.Type is not (NanoJsonType.Undefined or NanoJsonType.Null or NanoJsonType.String)
            || create.Type is not (NanoJsonType.Undefined or NanoJsonType.Boolean)
            || shadow.Type is not (NanoJsonType.Undefined or NanoJsonType.Null or NanoJsonType.Object)
            || target.Type is not (NanoJsonType.Undefined or NanoJsonType.Null or NanoJsonType.String);
    }

    /// <summary>The declared form model class.</summary>
    public string? ClassRef { get; }

    /// <summary>Whether the app explicitly requests creation of an element when its task starts.</summary>
    public bool AutoCreate { get; }

    /// <summary>The data type receiving the shadow fields, when configured.</summary>
    public string? SaveShadowFieldsTo { get; }

    /// <summary>Whether one of these settings has multiple declarations or an unexpected shape.</summary>
    public bool IsInvalid { get; }

    private static NanoJsonValue Read(NanoJsonValue parent, string name, ref bool invalid)
    {
        NanoJsonValue value = default;
        foreach (var property in parent.EnumerateObject())
        {
            if (property.IsPropertyNameIgnoreCase(name.AsSpan()))
            {
                invalid |= value.Type != NanoJsonType.Undefined;
                value = property.Value;
            }
        }
        return value;
    }
}
