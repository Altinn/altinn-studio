using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Altinn.App.Core.Models.Immutable.Utils;

/// <summary>
/// What the JSON converters of <see cref="ImmutableKeyedList{TKey,TValue}"/> read an array into: the items keyed by
/// their public <c>Id</c> property, which every keyed list of the application metadata uses, compared ordinally when
/// the key is a string.
/// </summary>
internal static class ImmutableKeyedListJson
{
    public static ImmutableKeyedList<TKey, TValue> FromItems<TKey, TValue>(IEnumerable<TValue> items)
        where TKey : notnull
    {
        var id =
            typeof(TValue).GetProperty("Id", BindingFlags.Instance | BindingFlags.Public) is { } property
            && property.PropertyType == typeof(TKey)
                ? property
                : throw new JsonException(
                    $"An ImmutableKeyedList of {typeof(TValue).Name} can only be read from JSON when the items have a "
                        + $"public {typeof(TKey).Name} Id."
                );
        var comparer = typeof(TKey) == typeof(string) ? (IEqualityComparer<TKey>)StringComparer.Ordinal : null;
        try
        {
            // ! The key is checked for null when the list is created
            return ImmutableKeyedList.Create(items, item => (TKey)id.GetValue(item)!, comparer);
        }
        catch (ArgumentException e)
        {
            throw new JsonException(e.Message, e);
        }
    }
}

/// <summary>
/// Reads and writes an <see cref="ImmutableKeyedList{TKey,TValue}"/> with System.Text.Json as a JSON array of the
/// items, in order.
/// </summary>
internal sealed class ImmutableKeyedListJsonConverterFactory : JsonConverterFactory
{
    /// <inheritdoc />
    public override bool CanConvert(Type typeToConvert) =>
        typeToConvert.IsGenericType && typeToConvert.GetGenericTypeDefinition() == typeof(ImmutableKeyedList<,>);

    /// <inheritdoc />
    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        var converterType = typeof(Converter<,>).MakeGenericType(typeToConvert.GetGenericArguments());
        // ! Converter has a public parameterless constructor, so Activator returns an instance
        return (JsonConverter)Activator.CreateInstance(converterType)!;
    }

    private sealed class Converter<TKey, TValue> : JsonConverter<ImmutableKeyedList<TKey, TValue>>
        where TKey : notnull
    {
        public override ImmutableKeyedList<TKey, TValue>? Read(
            ref Utf8JsonReader reader,
            Type typeToConvert,
            JsonSerializerOptions options
        ) =>
            JsonSerializer.Deserialize<List<TValue>>(ref reader, options) is { } items
                ? ImmutableKeyedListJson.FromItems<TKey, TValue>(items)
                : null;

        public override void Write(
            Utf8JsonWriter writer,
            ImmutableKeyedList<TKey, TValue> value,
            JsonSerializerOptions options
        ) => JsonSerializer.Serialize(writer, value.Items, options);
    }
}

/// <summary>
/// Reads and writes an <see cref="ImmutableKeyedList{TKey,TValue}"/> with Newtonsoft.Json as a JSON array of the
/// items, in order.
/// </summary>
internal sealed class ImmutableKeyedListNewtonsoftConverter : Newtonsoft.Json.JsonConverter
{
    // ! The methods are declared below
    private static readonly MethodInfo _read = typeof(ImmutableKeyedListNewtonsoftConverter).GetMethod(
        nameof(Read),
        BindingFlags.NonPublic | BindingFlags.Static
    )!;

    // ! The methods are declared below
    private static readonly MethodInfo _write = typeof(ImmutableKeyedListNewtonsoftConverter).GetMethod(
        nameof(Write),
        BindingFlags.NonPublic | BindingFlags.Static
    )!;

    /// <inheritdoc />
    public override bool CanConvert(Type objectType) =>
        objectType.IsGenericType && objectType.GetGenericTypeDefinition() == typeof(ImmutableKeyedList<,>);

    /// <inheritdoc />
    public override object? ReadJson(
        Newtonsoft.Json.JsonReader reader,
        Type objectType,
        object? existingValue,
        Newtonsoft.Json.JsonSerializer serializer
    )
    {
        try
        {
            return _read.MakeGenericMethod(objectType.GetGenericArguments()).Invoke(null, [reader, serializer]);
        }
        catch (TargetInvocationException e) when (e.InnerException is JsonException inner)
        {
            throw new Newtonsoft.Json.JsonSerializationException(inner.Message, inner);
        }
    }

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

    private static ImmutableKeyedList<TKey, TValue>? Read<TKey, TValue>(
        Newtonsoft.Json.JsonReader reader,
        Newtonsoft.Json.JsonSerializer serializer
    )
        where TKey : notnull =>
        serializer.Deserialize<List<TValue>>(reader) is { } items
            ? ImmutableKeyedListJson.FromItems<TKey, TValue>(items)
            : null;

    private static void Write<TKey, TValue>(
        Newtonsoft.Json.JsonWriter writer,
        ImmutableKeyedList<TKey, TValue> value,
        Newtonsoft.Json.JsonSerializer serializer
    )
        where TKey : notnull => serializer.Serialize(writer, value.Items.ToArray());
}
