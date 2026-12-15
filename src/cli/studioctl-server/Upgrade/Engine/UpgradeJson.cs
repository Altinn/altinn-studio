using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// Shared JSON serializer options with explicit LF line endings so migrations never construct host-dependent
/// <see cref="JsonSerializerOptions"/>.
/// </summary>
internal static class UpgradeJson
{
    internal static JsonSerializerOptions Indented { get; } = new() { WriteIndented = true, NewLine = "\n" };

    internal static JsonSerializerOptions IndentedRelaxed { get; } =
        new()
        {
            WriteIndented = true,
            NewLine = "\n",
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

    internal static JsonSerializerOptions CompactRelaxed { get; } =
        new() { NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    internal static JsonSerializerOptions IndentedIgnoreNull { get; } =
        new()
        {
            WriteIndented = true,
            NewLine = "\n",
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };

    internal static JsonSerializerOptions CaseInsensitiveRead { get; } =
        new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };
}
