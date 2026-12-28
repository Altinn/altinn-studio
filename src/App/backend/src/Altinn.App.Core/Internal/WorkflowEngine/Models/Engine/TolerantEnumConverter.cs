using System.Buffers;
using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;

/// <summary>
/// Reads one of the engine's enums, and reads a value this version does not know as the enum's <c>Unknown</c> member
/// instead of failing the read.
/// </summary>
/// <remarks>
/// <para>
/// The engine deploys ahead of released apps, so it can send a value added after this version was built. A strict
/// read would fail every read of a workflow that has the value. The code that reads the enum decides what
/// <c>Unknown</c> means there: a workflow with an unknown status counts as still running, and no workflow or step with
/// one counts as failed or completed. <c>Unknown</c> is the app's own member. The wire contract test leaves it out
/// when it compares the enum with the engine's, and finds this converter by its name to do so.
/// </para>
/// <para>
/// The engine writes a value by name, unless its own build does not define the value. That happens while a deployment
/// rolls out, when an older engine pod reads a status that a newer pod wrote. The older pod then writes the number,
/// as a JSON number or as a string of digits. A number this version defines reads as its member, since the wire
/// contract test keeps the app's numbers equal to the engine's. Any other number reads as <c>Unknown</c>.
/// </para>
/// </remarks>
internal sealed class TolerantEnumConverter<TEnum> : JsonConverter<TEnum>
    where TEnum : struct, Enum
{
    private const string UnknownName = "Unknown";

    // Case-insensitive, as JsonStringEnumConverter reads.
    private static readonly FrozenDictionary<string, TEnum> _byName = Enum.GetNames<TEnum>()
        .Where(name => name != UnknownName)
        .ToFrozenDictionary(name => name, Enum.Parse<TEnum>, StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<long, TEnum> _byNumber = _byName.Values.ToFrozenDictionary(value =>
        Convert.ToInt64(value, CultureInfo.InvariantCulture)
    );

    private readonly TEnum _unknown;

    public TolerantEnumConverter()
    {
        if (!Enum.TryParse(UnknownName, ignoreCase: false, out _unknown))
        {
            throw new InvalidOperationException(
                $"{typeof(TEnum).Name} has no {UnknownName} member to read a value this version does not know as."
            );
        }
    }

    public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
            {
                string text = reader.GetString() ?? string.Empty;
                if (_byName.TryGetValue(text, out TEnum named))
                {
                    return named;
                }

                return
                    long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long number)
                    && _byNumber.TryGetValue(number, out TEnum numbered)
                    ? numbered
                    : ReadAsUnknown(text);
            }
            case JsonTokenType.Number:
            {
                return reader.TryGetInt64(out long number) && _byNumber.TryGetValue(number, out TEnum numbered)
                    ? numbered
                    : ReadAsUnknown(
                        Encoding.UTF8.GetString(
                            reader.HasValueSequence ? reader.ValueSequence.ToArray() : reader.ValueSpan
                        )
                    );
            }
            default:
                throw new JsonException(
                    $"Expected {typeof(TEnum).Name} as a string or a number, got {reader.TokenType}."
                );
        }
    }

    // Writes Unknown as its name rather than refusing it. No request body the app sends to the engine holds these
    // enums, and Swashbuckle serializes every member to describe the enum in the OpenAPI document.
    public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());

    private TEnum ReadAsUnknown(string value)
    {
        UnknownEngineValues.Shared.Record(typeof(TEnum).Name, value);
        return _unknown;
    }
}
