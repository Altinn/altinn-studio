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
        var (model, repeatedModel) = AppFileJson.ReadProperty(logic, "classRef");
        var (create, repeatedCreate) = AppFileJson.ReadProperty(logic, "autoCreate");
        var (shadow, repeatedShadow) = AppFileJson.ReadProperty(logic, "shadowFields");
        var (target, repeatedTarget) = AppFileJson.ReadProperty(shadow, "saveToDataType");

        ClassRef = model.TryGetString(out var name) ? name : null;
        AutoCreate = create.TryGetBool(out var enabled) && enabled;
        SaveShadowFieldsTo = target.TryGetString(out var id) ? id : null;
        IsInvalid =
            repeated
            || repeatedModel
            || repeatedCreate
            || repeatedShadow
            || repeatedTarget
            || logic.Type is not (NanoJsonType.Object or NanoJsonType.Null)
            || model.Type is not (NanoJsonType.Undefined or NanoJsonType.Null or NanoJsonType.String)
            || create.Type is not (NanoJsonType.Undefined or NanoJsonType.Null or NanoJsonType.Boolean)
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
}
