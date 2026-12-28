using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Altinn.App.Core.Models.Layout.Components;

/// <summary>
/// Reads JSON <c>null</c> as a default <see cref="ImmutableArray{T}"/>, the same as a missing property, so that a
/// constructor taking an <see cref="ImmutableArray{T}"/> decides what both mean.
/// </summary>
internal sealed class NullAsDefaultImmutableArrayConverter<T> : JsonConverter<ImmutableArray<T>>
{
    public override bool HandleNull => true;

    public override ImmutableArray<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return default;
        }

        return JsonSerializer.Deserialize<ImmutableArray<T>>(ref reader, options);
    }

    public override void Write(Utf8JsonWriter writer, ImmutableArray<T> value, JsonSerializerOptions options)
    {
        if (value.IsDefault)
        {
            writer.WriteNullValue();
            return;
        }

        JsonSerializer.Serialize(writer, value, options);
    }
}
