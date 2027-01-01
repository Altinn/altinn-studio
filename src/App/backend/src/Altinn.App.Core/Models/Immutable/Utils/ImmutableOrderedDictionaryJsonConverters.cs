using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Altinn.App.Core.Models.Immutable.Utils;

/// <summary>
/// Reads and writes an <see cref="ImmutableOrderedDictionary{TKey,TValue}"/> with System.Text.Json as the JSON
/// object a <see cref="Dictionary{TKey,TValue}"/> would be, keeping the order of the properties.
/// </summary>
internal sealed class ImmutableOrderedDictionaryJsonConverterFactory : JsonConverterFactory
{
    /// <inheritdoc />
    public override bool CanConvert(Type typeToConvert) =>
        typeToConvert.IsGenericType
        && typeToConvert.GetGenericTypeDefinition() == typeof(ImmutableOrderedDictionary<,>);

    /// <inheritdoc />
    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        var converterType = typeof(Converter<,>).MakeGenericType(typeToConvert.GetGenericArguments());
        // ! Converter has a public parameterless constructor, so Activator returns an instance
        return (JsonConverter)Activator.CreateInstance(converterType)!;
    }

    private sealed class Converter<TKey, TValue> : JsonConverter<ImmutableOrderedDictionary<TKey, TValue>>
        where TKey : notnull
    {
        public override ImmutableOrderedDictionary<TKey, TValue>? Read(
            ref Utf8JsonReader reader,
            Type typeToConvert,
            JsonSerializerOptions options
        ) => JsonSerializer.Deserialize<Dictionary<TKey, TValue>>(ref reader, options)?.ToImmutableOrderedDictionary();

        public override void Write(
            Utf8JsonWriter writer,
            ImmutableOrderedDictionary<TKey, TValue> value,
            JsonSerializerOptions options
        ) =>
            // Declared as the interface, so the built-in dictionary converter writes it, not this one
            JsonSerializer.Serialize<IReadOnlyDictionary<TKey, TValue>>(writer, value, options);
    }
}

/// <summary>
/// Reads and writes an <see cref="ImmutableOrderedDictionary{TKey,TValue}"/> with Newtonsoft.Json as the JSON object
/// a <see cref="Dictionary{TKey,TValue}"/> would be, keeping the order of the properties.
/// </summary>
internal sealed class ImmutableOrderedDictionaryNewtonsoftConverter : Newtonsoft.Json.JsonConverter
{
    // ! The methods are declared below
    private static readonly MethodInfo _read = typeof(ImmutableOrderedDictionaryNewtonsoftConverter).GetMethod(
        nameof(Read),
        BindingFlags.NonPublic | BindingFlags.Static
    )!;

    // ! The methods are declared below
    private static readonly MethodInfo _write = typeof(ImmutableOrderedDictionaryNewtonsoftConverter).GetMethod(
        nameof(Write),
        BindingFlags.NonPublic | BindingFlags.Static
    )!;

    /// <inheritdoc />
    public override bool CanConvert(Type objectType) =>
        objectType.IsGenericType && objectType.GetGenericTypeDefinition() == typeof(ImmutableOrderedDictionary<,>);

    /// <inheritdoc />
    public override object? ReadJson(
        Newtonsoft.Json.JsonReader reader,
        Type objectType,
        object? existingValue,
        Newtonsoft.Json.JsonSerializer serializer
    ) => _read.MakeGenericMethod(objectType.GetGenericArguments()).Invoke(null, [reader, serializer]);

    /// <inheritdoc />
    public override void WriteJson(
        Newtonsoft.Json.JsonWriter writer,
        object? value,
        Newtonsoft.Json.JsonSerializer serializer
    )
    {
        if (value is null)
        {
            writer.WriteNull();
            return;
        }

        _write.MakeGenericMethod(value.GetType().GetGenericArguments()).Invoke(null, [writer, value, serializer]);
    }

    private static ImmutableOrderedDictionary<TKey, TValue>? Read<TKey, TValue>(
        Newtonsoft.Json.JsonReader reader,
        Newtonsoft.Json.JsonSerializer serializer
    )
        where TKey : notnull =>
        serializer.Deserialize<Dictionary<TKey, TValue>>(reader)?.ToImmutableOrderedDictionary();

    private static void Write<TKey, TValue>(
        Newtonsoft.Json.JsonWriter writer,
        ImmutableOrderedDictionary<TKey, TValue> value,
        Newtonsoft.Json.JsonSerializer serializer
    )
        where TKey : notnull => serializer.Serialize(writer, value.ToDictionary());
}
