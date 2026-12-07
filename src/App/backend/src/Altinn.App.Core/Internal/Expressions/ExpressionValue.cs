using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Altinn.App.Core.Internal.Expressions;

/// <summary>
/// Discriminated union for the JSON types that can be arguments and result of expressions
/// </summary>
[JsonConverter(typeof(ExpressionTypeUnionConverter))]
[DebuggerDisplay("{ToStringForText(),nq}")]
public readonly struct ExpressionValue : IEquatable<ExpressionValue>
{
    private readonly string? _stringValue = null;
    private string _stringValueNotNull => _stringValue ?? throw new UnreachableException("String value is null");

    // double is a value type where nullable takes extra space, and we only read it when it should be set
    private readonly double _numberValue = 0;

    /// <summary>
    /// Constructor for Undefined value (structs require a public parameterless constructor)
    /// </summary>
    public ExpressionValue()
        : this(JsonValueKind.Undefined) { }

    private ExpressionValue(JsonValueKind valueKind)
    {
        ValueKind = valueKind;
    }

    /// <summary>
    /// Convenient accessor for NULL value
    /// </summary>
    public static ExpressionValue Null => new(JsonValueKind.Null);

    /// <summary>
    /// Convenient accessor for true value
    /// </summary>
    public static ExpressionValue True => new(JsonValueKind.True);

    /// <summary>
    /// Convenient accessor for false value
    /// </summary>
    public static ExpressionValue False => new(JsonValueKind.False);

    /// <summary>
    /// Convenient accessor for undefined value
    /// </summary>
    public static ExpressionValue Undefined => new(JsonValueKind.Undefined);

    private ExpressionValue(bool? value)
    {
        if (value.HasValue)
        {
            ValueKind = value.Value ? JsonValueKind.True : JsonValueKind.False;
        }
        else
        {
            ValueKind = JsonValueKind.Null;
        }
    }

    private ExpressionValue(double? value)
    {
        if (value.HasValue)
        {
            ValueKind = JsonValueKind.Number;
            _numberValue = value.Value;
        }
        else
        {
            ValueKind = JsonValueKind.Null;
        }
    }

    private ExpressionValue(string? value)
    {
        ValueKind = value is null ? JsonValueKind.Null : JsonValueKind.String;
        _stringValue = value;
    }

    /// <summary>From a JsonNode</summary>
    private ExpressionValue(JsonNode? value)
    {
        if (value is null)
        {
            ValueKind = JsonValueKind.Null;
            return;
        }

        ValueKind = value.GetValueKind();
        switch (ValueKind)
        {
            case JsonValueKind.String:
                _stringValue = value.GetValue<string>();
                break;
            case JsonValueKind.Number:
                _numberValue = value.GetValue<double>();
                break;
            case JsonValueKind.Array:
            case JsonValueKind.Object:
                _stringValue = JsonSerializer.Serialize(value);
                break;
            case JsonValueKind.True:
            case JsonValueKind.False:
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                break;
        }
    }

    private ExpressionValue(JsonElement value)
    {
        ValueKind = value.ValueKind;
        switch (ValueKind)
        {
            case JsonValueKind.String:
                _stringValue = value.GetString();
                break;
            case JsonValueKind.Number:
                _numberValue = value.GetDouble();
                break;
            case JsonValueKind.True:
            case JsonValueKind.False:
                break;
            case JsonValueKind.Array:
            case JsonValueKind.Object:
                _stringValue = value.GetRawText();
                break;
        }
    }

    /// <summary>
    /// Convert a nullable boolean to ExpressionValue
    /// </summary>
    public static implicit operator ExpressionValue(bool? value) => new(value);

    /// <summary>
    /// Convert a nullable double to ExpressionValue
    /// </summary>
    public static implicit operator ExpressionValue(double? value) => new(value);

    /// <summary>
    /// Convert a nullable string to ExpressionValue
    /// </summary>
    public static implicit operator ExpressionValue(string? value) => new(value);

    /// <summary>
    /// Convert a JsonNode to ExpressionValue
    /// </summary>
    public static implicit operator ExpressionValue(JsonNode value) => new(value);

    /// <summary>
    /// Convert a JsonElement to ExpressionValue
    /// </summary>
    public static implicit operator ExpressionValue(JsonElement value) => new(value);

    /// <summary>
    /// Convert any of the supported CLR types to an expressionTypeUnion
    /// </summary>
    public static ExpressionValue FromObject(object? value)
    {
        return value switch
        {
            ExpressionValue expressionValue => expressionValue,
            null => Null,
            bool boolValue => boolValue,
            string stringValue => stringValue,
            float numberValue => numberValue,
            double numberValue => numberValue,
            byte numberValue => numberValue,
            sbyte numberValue => numberValue,
            short numberValue => numberValue,
            ushort numberValue => numberValue,
            int numberValue => numberValue,
            uint numberValue => numberValue,
            long numberValue => numberValue,
            ulong numberValue => numberValue,
            decimal numberValue => (double?)numberValue, // expressions uses double which needs an explicit cast
            DateTime dateTimeValue => JsonSerializer
                .Serialize(dateTimeValue, _unsafeSerializerOptionsForSerializingDates)
                .Trim(
                    '"'
                ) // Trim quotes to match the string representation
            ,
            DateTimeOffset dateTimeOffsetValue => JsonSerializer
                .Serialize(dateTimeOffsetValue, _unsafeSerializerOptionsForSerializingDates)
                .Trim(
                    '"'
                ) // Trim quotes to match the string representation
            ,
            TimeSpan timeSpanValue => JsonSerializer
                .Serialize(timeSpanValue, _unsafeSerializerOptionsForSerializingDates)
                .Trim(
                    '"'
                ) // Trim quotes to match the string representation
            ,
            TimeOnly timeOnlyValue => JsonSerializer
                .Serialize(timeOnlyValue, _unsafeSerializerOptionsForSerializingDates)
                .Trim(
                    '"'
                ) // Trim quotes to match the string representation
            ,
            DateOnly dateOnlyValue => JsonSerializer
                .Serialize(dateOnlyValue, _unsafeSerializerOptionsForSerializingDates)
                .Trim(
                    '"'
                ) // Trim quotes to match the string representation
            ,
            BigInteger bigInteger => bigInteger.ToString(CultureInfo.InvariantCulture),
            JsonNode jsonNode => jsonNode,
            // Fallback to whatever JsonSerializer does
            _ => JsonSerializer.SerializeToElement(value),
        };
    }

    /// <summary>
    /// Convert the value to the relevant CLR type
    /// </summary>
    [Obsolete(
        "ToObject is not type safe and should be avoided. Use the type-specific properties or TryDeserialize<T> instead.",
        error: false
    )]
    public object? ToObject() =>
        ValueKind switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => String,
            JsonValueKind.Number => Number,
            _ => throw new InvalidOperationException("Invalid value kind"),
        };

    /// <summary>
    /// Get the type of json value this represents
    /// </summary>
    public JsonValueKind ValueKind { get; }

    /// <summary>
    /// Get the value as a boolean (or throw if it isn't a boolean ValueKind)
    /// </summary>
    public bool Bool =>
        ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new InvalidCastException(
                $"The .Bool property can't be used on an expression value that represent a {ValueKind}"
            ),
        };

    /// <summary>
    /// Get the value as a string (or throw if it isn't a string ValueKind)
    /// </summary>
    public string String
    {
        get
        {
            ThrowIfNotOfKind(JsonValueKind.String, nameof(String));
            return _stringValueNotNull;
        }
    }

    /// <summary>
    /// Get the value as a number (or throw if it isn't a number ValueKind)
    /// </summary>
    public double Number
    {
        get
        {
            ThrowIfNotOfKind(JsonValueKind.Number, nameof(Number));
            return _numberValue;
        }
    }

    /// <summary>
    /// Get the value as an object (or throw if it isn't an object ValueKind)
    /// </summary>
    public JsonNode? JsonNode =>
        ValueKind switch
        {
            JsonValueKind.Undefined => null,
            JsonValueKind.Object => JsonObject,
            JsonValueKind.Array => JsonArray,
            JsonValueKind.String => _stringValue,
            JsonValueKind.Number => _numberValue,
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null => null,
            _ => throw new UnreachableException($"Invalid value kind"),
        };

    /// <summary>
    /// Get the value as a dictionary (or throw if it isn't an object ValueKind)
    /// </summary>
    public JsonObject JsonObject
    {
        get
        {
            ThrowIfNotOfKind(JsonValueKind.Object, nameof(JsonObject));
            return JsonNode.Parse(_stringValueNotNull)?.AsObject()
                ?? throw new UnreachableException("JsonObject value is null when ValueKind is Object");
        }
    }

    /// <summary>Get the value as an array (or throw if it isn't an array ValueKind)</summary>
    public JsonArray JsonArray
    {
        get
        {
            ThrowIfNotOfKind(JsonValueKind.Array, nameof(JsonArray));
            return JsonNode.Parse(_stringValueNotNull)?.AsArray()
                ?? throw new UnreachableException("JsonArray value is null when ValueKind is Array");
        }
    }

    /// <summary>
    /// Get the value as a JsonElement
    /// </summary>
    public JsonElement JsonElement =>
        ValueKind switch
        {
            JsonValueKind.Object or JsonValueKind.Array => ParseAndCloneJsonElement(
                _stringValue ?? throw new UnreachableException("_stringValue is null when ValueKind is Object or Array")
            ),
            JsonValueKind.String => JsonSerializer.SerializeToElement(_stringValue),
            JsonValueKind.Number => JsonSerializer.SerializeToElement(_numberValue),
            JsonValueKind.True => JsonSerializer.SerializeToElement(true),
            JsonValueKind.False => JsonSerializer.SerializeToElement(false),
            JsonValueKind.Null => JsonSerializer.SerializeToElement((object?)null),
            JsonValueKind.Undefined => default,
            _ => throw new InvalidOperationException(
                $"The .JsonElement property can't be used on an expression value that represent a {ValueKind}"
            ),
        };

    private static JsonElement ParseAndCloneJsonElement(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    /// <summary>
    /// Get the value as it would be serialized to JSON
    /// </summary>
    public override string ToString() =>
        ValueKind switch
        {
            JsonValueKind.Null => "null",
            JsonValueKind.Undefined => "undefined",
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.String => JsonSerializer.Serialize(String, _unsafeSerializerOptionsForSerializingDates),
            JsonValueKind.Number => Number.ToString(CultureInfo.InvariantCulture),
            JsonValueKind.Object or JsonValueKind.Array => _stringValueNotNull,
            _ => throw new InvalidOperationException($"Invalid value kind {ValueKind}"),
        };

    /// <summary>
    /// Converts the current instance of <see cref="ExpressionValue"/> to its string representation
    /// suitable for text-based contexts.
    /// </summary>
    /// <returns>
    /// A string representation of the value. Returns "true" for boolean true, "false" for boolean false,
    /// the string content for string values, the numeric value as a string for number values, or an empty string for null.
    /// </returns>
    public string? ToStringForText() =>
        ValueKind switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.String => String, // Unquoted
            _ => ToString(),
        };

    /// <summary>
    /// Get the value as a string that can be used for equality comparisons in ["equals"] expressions.
    ///
    /// Has special handling for strings that are "true", "false", or "null" to make them equal to the primitive types
    /// </summary>
    /// <returns></returns>
    /// <exception cref="NotImplementedException"></exception>
    public string? ToStringForEquals() =>
        ValueKind switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.Undefined => null,
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.String => String switch
            {
                // Case-insensitive: any casing of "true" compares equal to true
                { } sValue when sValue.Equals("true", StringComparison.OrdinalIgnoreCase) => "true",
                { } sValue when sValue.Equals("false", StringComparison.OrdinalIgnoreCase) => "false",
                { } sValue when sValue.Equals("null", StringComparison.OrdinalIgnoreCase) => null,
                { } sValue => sValue,
            },
            JsonValueKind.Number => Number.ToString(CultureInfo.InvariantCulture),
            JsonValueKind.Object => JsonSerializer.Serialize(this),
            JsonValueKind.Array => JsonSerializer.Serialize(this),
            _ => throw new NotImplementedException($"ToStringForEquals not implemented for {ValueKind}"),
        };

    /// <inheritdoc />
    public bool Equals(ExpressionValue other)
    {
        throw new NotImplementedException("Equals is not used for ExpressionValue");
        // First compare value kinds
        // if (_valueKind != other._valueKind)
        //     return false;

        // // Then compare actual values based on the kind
        // return _valueKind switch
        // {
        //     JsonValueKind.Null => true, // All null values are equal
        //     JsonValueKind.True => true, // All true values are equal
        //     JsonValueKind.False => true, // All false values are equal
        //     JsonValueKind.String => _stringValue == other._stringValue,
        //     // ReSharper disable once CompareOfFloatsByEqualityOperator
        //     JsonValueKind.Number => _numberValue == other._numberValue,
        //     // JsonValueKind.Object =>
        //     // JsonValueKind.Array =>
        //     _ => throw new InvalidOperationException("Invalid value kind"),
        // };
    }

    /// <inheritdoc />
    public override bool Equals(object? obj)
    {
        return obj is ExpressionValue other && Equals(other);
    }

    /// <inheritdoc />
    public override int GetHashCode()
    {
        throw new NotImplementedException("GetHashCode is not implemented for ExpressionValue");
        // return ValueKind switch
        // {
        //     JsonValueKind.Null => 0,
        //     JsonValueKind.True => 1,
        //     JsonValueKind.False => 0,
        //     JsonValueKind.String => _stringValue?.GetHashCode() ?? 0,
        //     JsonValueKind.Number => _numberValue.GetHashCode(),
        //     // JsonValueKind.Object =>
        //     // JsonValueKind.Array =>
        //     _ => throw new InvalidOperationException("Invalid value kind"),
        // };
    }

    /// <summary>
    /// Ensure that the == operator uses Equals
    /// </summary>
    public static bool operator ==(ExpressionValue left, ExpressionValue right)
    {
        return left.Equals(right);
    }

    /// <summary>
    /// Ensure that the != operator uses Equals
    /// </summary>
    public static bool operator !=(ExpressionValue left, ExpressionValue right)
    {
        return !(left == right);
    }

    private static readonly JsonSerializerOptions _unsafeSerializerOptionsForSerializingDates = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// Convert the value to nullable boolean using loose conversion rules
    /// </summary>
    /// <remarks>
    /// Loose conversion rules:
    ///     * Undefined is null
    ///     * Null is false
    ///     * "true" is true and "false" is false, in lowercase only, as in the frontend
    ///     * "1" is true
    ///     * "0" is false
    ///     * 1 is true
    ///     * 0 is false
    ///     * Anything else is null
    /// </remarks>
    public bool? ToBoolLoose()
    {
        return ValueKind switch
        {
            JsonValueKind.Null => false,
            JsonValueKind.Undefined => null,
            JsonValueKind.True => true,
            JsonValueKind.False => false,

            JsonValueKind.String => String switch
            {
                "true" => true,
                "false" => false,
                "1" => true,
                "0" => false,
                _ => ExpressionEvaluator.ParseNumber(String, throwException: false) switch
                {
                    1 => true,
                    0 => false,
                    _ => null,
                },
            },
            JsonValueKind.Number => Number switch
            {
                1 => true,
                0 => false,
                _ => null,
            },
            _ => null,
        };
    }

    /// <summary>
    /// Convert the ExpressionValue to the requested type T using normal JSON deserialization rules
    /// </summary>
    /// <remarks>
    /// A scalar converts with the rules the expression functions use for an argument of that type: a number is parsed
    /// from a string as <see cref="ExpressionEvaluator.ParseNumber"/> does (so "123" and " 123 " to int, but not a
    /// boolean), a bool as <see cref="ToBoolLoose"/> does ("true", "1" and 1 to true, but not "TRUE" or 2), and a number
    /// or a bool is its JSON text as a string. A number that is not an integer is refused for an integer type, and a
    /// list of scalars is converted item by item with the same rules.
    /// </remarks>
    /// <param name="result">The result (null or default if unsuccessful), but note that null might also be a valid result</param>
    /// <typeparam name="T">The type to convert to</typeparam>
    /// <returns>Whether the conversion was successful</returns>
    public bool TryDeserialize<T>(out T? result)
    {
        var type = typeof(T);
        if (TryDeserialize(type, out var rawResult))
        {
            result = rawResult is T typedResult ? typedResult : default;
            return true;
        }

        result = default;
        return false;
    }

    /// <summary>
    /// Convert the ExpressionValue to the requested type T using normal JSON deserialization rules
    /// </summary>
    /// <remarks>
    /// A scalar converts with the rules the expression functions use for an argument of that type: a number is parsed
    /// from a string as <see cref="ExpressionEvaluator.ParseNumber"/> does (so "123" and " 123 " to int, but not a
    /// boolean), a bool as <see cref="ToBoolLoose"/> does ("true", "1" and 1 to true, but not "TRUE" or 2), and a number
    /// or a bool is its JSON text as a string. A number that is not an integer is refused for an integer type, and a
    /// list of scalars is converted item by item with the same rules.
    /// </remarks>
    /// <param name="result">The result (null or default if unsuccessful), but note that null might also be a valid result</param>
    /// <param name="type">The type to convert to</param>
    /// <returns>Whether the conversion was successful</returns>
    public bool TryDeserialize(Type type, out object? result)
    {
        if (type == typeof(object))
        {
            result = ValueKind switch
            {
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.String => String,
                JsonValueKind.Number => Number,
                JsonValueKind.Object => JsonElement,
                JsonValueKind.Array => JsonElement,
                _ => throw new InvalidOperationException("Invalid value kind"),
            };
            return true;
        }
        // Value types can be Nullable<T>, so assign underlyingType accordingly
        Type underlyingType;
        if (type.IsValueType)
        {
            if (Nullable.GetUnderlyingType(type) is not { } getUnderlyingType)
            {
                // Null or undefined can't be converted to non-nullable value types
                // so handle this special case early
                if (ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                {
                    result = null;
                    return false;
                }

                underlyingType = type;
            }
            else
            {
                underlyingType = getUnderlyingType;
            }
        }
        else
        {
            underlyingType = type;
        }

        // Fast path for primitive types
        switch (ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                result = null;
                return true;
            case JsonValueKind.False or JsonValueKind.True when underlyingType == typeof(bool):
                result = Bool;
                return true;
            // A boolean is not a number, as PrepareNumericArg refuses one
            case JsonValueKind.False or JsonValueKind.True when IsSupportedNumericType(underlyingType):
                result = null;
                return false;
            // A boolean is "true" or "false" as text, as ToStringForEquals gives it
            case JsonValueKind.False or JsonValueKind.True when underlyingType == typeof(string):
                result = Bool ? "true" : "false";
                return true;
            case JsonValueKind.Number when IsSupportedNumericType(underlyingType):
                return TryConvertNumber(Number, underlyingType, out result);
            case JsonValueKind.Number when underlyingType == typeof(string) && double.IsFinite(Number):
                result = Number.ToString(CultureInfo.InvariantCulture);
                return true;
            case JsonValueKind.String when underlyingType == typeof(string):
                result = String;
                return true;
            // A number in a string is parsed as the expression functions parse a numeric argument
            case JsonValueKind.String when IsSupportedNumericType(underlyingType):
            {
                var parsedNumber = ExpressionEvaluator.ParseNumber(String, throwException: false);
                if (parsedNumber.HasValue)
                {
                    return TryConvertNumber(parsedNumber.Value, underlyingType, out result);
                }

                result = null;
                return false;
            }
            // A list of scalars is converted item by item with the rules above, and refused if any item is refused
            case JsonValueKind.Array when GetScalarListElementType(type) is { } elementType:
                return TryDeserializeScalarList(type, elementType, out result);
            case JsonValueKind.Array:
            case JsonValueKind.Object:
                try
                {
                    // For complex types we serialize the expressionValue to json
                    // and then deserialize to the target type.
                    // This allows us to leverage the normal JSON deserialization rules and also handle cases where the
                    // ValueKind doesn't exactly match the target type (e.g., deserialize a JsonObject to a Dictionary<string, object> or similar)
                    var json = JsonSerializer.SerializeToUtf8Bytes(this);
                    result = JsonSerializer.Deserialize(json, type);
                    return true;
                }
                catch (JsonException)
                {
                    result = null;
                    return false;
                }
                catch (NotSupportedException)
                {
                    result = null;
                    return false;
                }
        }

        // A number or a string is a bool as the expression functions read a boolean argument:
        // 1, 0, "1", "0", and "true" or "false" in lowercase
        if (underlyingType == typeof(bool))
        {
            bool? boolValue = ToBoolLoose();
            // type is non-nullable bool but value is null
            if (boolValue is null && type == typeof(bool))
            {
                result = false; // default to false and indicate failure
                return false;
            }

            if (boolValue is null)
            {
                result = null;
                return false;
            }

            result = boolValue.Value;
            return true;
        }

        if (ValueKind == JsonValueKind.String)
        {
            // Fallback to JSON deserialization when the fast path fails (i.e., deserialize string to DateTime or similar)
            try
            {
                var json = JsonSerializer.Serialize(String, _unsafeSerializerOptionsForSerializingDates); // Wrap in quotes to ensure it's deserialized as a string (e.g., for DateTime)
                result = JsonSerializer.Deserialize(json, type);
                return true;
            }
            catch (JsonException)
            {
                result = null;
                return false;
            }
            catch (NotSupportedException)
            {
                result = null;
                return false;
            }
        }

        result = null;
        return false;
    }

    /// <summary>
    /// Converts through the shortest text that reads back to the same double, so that 0.3 becomes 0.3m and not the
    /// decimal expansion of its binary value, 0.2999999999999999888977697537m, which the conversion in .NET gives.
    /// This is the value the frontend stores, and the value the backend reads back from the saved JSON.
    /// </summary>
    internal static decimal DoubleToDecimal(double value)
    {
        if (!double.IsFinite(value))
        {
            throw new OverflowException($"{value} cannot be represented as a decimal");
        }

        Span<char> text = stackalloc char[32];
        value.TryFormat(text, out int length, provider: CultureInfo.InvariantCulture);
        return decimal.Parse(text[..length], NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Converts a number to a numeric type. A number that is not an integer is refused for an integer type instead of
    /// being rounded, and a number outside the range of the type is refused.
    /// </summary>
    private static bool TryConvertNumber(double number, Type numericType, out object? result)
    {
        // NaN, which dividing by zero gives, is not a value JSON can hold, so no type of field takes it
        if (!double.IsFinite(number) || (IsIntegerType(numericType) && !double.IsInteger(number)))
        {
            result = null;
            return false;
        }

        try
        {
            result =
                numericType == typeof(decimal)
                    ? DoubleToDecimal(number)
                    : Convert.ChangeType(number, numericType, CultureInfo.InvariantCulture);
            return true;
        }
        catch (OverflowException)
        {
            result = null;
            return false;
        }
    }

    /// <summary>
    /// The item type of a list or array of scalars (strings and value types, such as numbers and booleans) that a
    /// <see cref="List{T}"/> can be assigned to, or null for other types.
    /// </summary>
    private static Type? GetScalarListElementType(Type type)
    {
        Type? elementType;
        if (type.IsArray)
        {
            elementType = type.GetArrayRank() == 1 ? type.GetElementType() : null;
        }
        else if (type.IsGenericType && type.GetGenericArguments() is [var genericArgument])
        {
            elementType = type.IsAssignableFrom(typeof(List<>).MakeGenericType(genericArgument))
                ? genericArgument
                : null;
        }
        else
        {
            elementType = null;
        }

        return elementType is not null && (elementType == typeof(string) || elementType.IsValueType)
            ? elementType
            : null;
    }

    private bool TryDeserializeScalarList(Type type, Type elementType, out object? result)
    {
        var items =
            Activator.CreateInstance(typeof(List<>).MakeGenericType(elementType)) as System.Collections.IList
            ?? throw new UnreachableException("List<T> implements IList");
        foreach (var item in JsonElement.EnumerateArray())
        {
            if (!new ExpressionValue(item).TryDeserialize(elementType, out var convertedItem))
            {
                result = null;
                return false;
            }

            items.Add(convertedItem);
        }

        if (type.IsArray)
        {
            var array = Array.CreateInstance(elementType, items.Count);
            items.CopyTo(array, 0);
            result = array;
        }
        else
        {
            result = items;
        }

        return true;
    }

    private static bool IsIntegerType(Type type)
    {
        return type == typeof(int)
            || type == typeof(long)
            || type == typeof(short)
            || type == typeof(byte)
            || type == typeof(uint)
            || type == typeof(ulong)
            || type == typeof(ushort)
            || type == typeof(sbyte);
    }

    private static bool IsSupportedNumericType(Type type)
    {
        // TODO: consider supporting enums as numeric types as well, but currently we
        // don't use C# enums in datamodels, so it isn't very urgent.
        return type == typeof(double)
            || type == typeof(int)
            || type == typeof(float)
            || type == typeof(decimal)
            || type == typeof(long)
            || type == typeof(short)
            || type == typeof(byte)
            || type == typeof(uint)
            || type == typeof(ulong)
            || type == typeof(ushort)
            || type == typeof(sbyte);
    }

    private void ThrowIfNotOfKind(JsonValueKind jsonValueKind, string accessorName)
    {
        if (ValueKind != jsonValueKind)
            throw new InvalidCastException(
                $"The .{accessorName} property can't be used on an expression value that represent a {ValueKind}"
            );
    }

    /// <summary>
    /// Utility to initialize an ExpressionValue from a json string.
    /// </summary>
    public static ExpressionValue FromJsonString(string jsonString)
    {
        // We could initialize directly with the json string, but parsing ensures that whitespace and tracing commas are consistent
        // A more light weight verification that don't transcode the string to UTF8 would be nice.
        using var doc = JsonDocument.Parse(jsonString);
        return new(doc.RootElement);
    }

    internal void WriteJson(Utf8JsonWriter writer)
    {
        switch (ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                writer.WriteNullValue();
                break;
            case JsonValueKind.True:
                writer.WriteBooleanValue(true);
                break;
            case JsonValueKind.False:
                writer.WriteBooleanValue(false);
                break;
            case JsonValueKind.String:
                writer.WriteStringValue(_stringValueNotNull);
                break;
            case JsonValueKind.Number when !double.IsFinite(_numberValue):
                // JSON has no NaN. The frontend writes it as null too.
                writer.WriteNullValue();
                break;
            case JsonValueKind.Number:
                writer.WriteNumberValue(_numberValue);
                break;
            case JsonValueKind.Object:
            case JsonValueKind.Array:
                // WriteRawValue would ignore the indentation of the outer writer,
                // so pay for a parse to write the value token by token
                JsonSerializer.Serialize(writer, JsonElement);
                break;
            default:
                throw new JsonException();
        }
    }
}

/// <summary>
/// JsonTypeUnion should serialize as the json value it represents, and the properties can't be accessed directly anyway
/// </summary>
internal class ExpressionTypeUnionConverter : JsonConverter<ExpressionValue>
{
    /// <inheritdoc />
    public override ExpressionValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.True:
                return true;
            case JsonTokenType.False:
                return false;
            case JsonTokenType.String:
                return reader.GetString();
            case JsonTokenType.Number:
                return reader.GetDouble();
            case JsonTokenType.Null:
                return ExpressionValue.Null;
            case JsonTokenType.StartObject:
            case JsonTokenType.StartArray:
                using (var doc = JsonDocument.ParseValue(ref reader))
                    return doc.RootElement;
            default:
                throw new JsonException();
        }
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, ExpressionValue value, JsonSerializerOptions options) =>
        value.WriteJson(writer);
}
