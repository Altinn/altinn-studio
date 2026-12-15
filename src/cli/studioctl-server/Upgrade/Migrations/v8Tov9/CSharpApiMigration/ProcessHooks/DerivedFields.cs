using System.Text.Json;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration.ProcessHooks;

/// <summary>
/// The data values and presentation texts the app's <c>applicationmetadata.json</c> derives from form fields
/// (<c>dataFields</c>, <c>presentationFields</c>), by id with the field's path. v9's mutator refuses to set them
/// directly.
/// </summary>
internal sealed record DerivedFields(
    IReadOnlyDictionary<string, string> DataFields,
    IReadOnlyDictionary<string, string> PresentationFields
)
{
    public static readonly DerivedFields None = new(
        new Dictionary<string, string>(StringComparer.Ordinal),
        new Dictionary<string, string>(StringComparer.Ordinal)
    );

    public static DerivedFields Read(JsonElement root) =>
        new(Fields(root, "dataFields"), Fields(root, "presentationFields"));

    private static Dictionary<string, string> Fields(JsonElement root, string property)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!root.TryGetProperty(property, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return fields;
        }

        foreach (var field in array.EnumerateArray())
        {
            if (
                field.ValueKind == JsonValueKind.Object
                && field.TryGetProperty("id", out var id)
                && id.ValueKind == JsonValueKind.String
                && id.GetString() is { } key
            )
            {
                fields.TryAdd(
                    key,
                    field.TryGetProperty("path", out var fieldPath) && fieldPath.ValueKind == JsonValueKind.String
                        ? fieldPath.GetString() ?? ""
                        : ""
                );
            }
        }

        return fields;
    }
}
