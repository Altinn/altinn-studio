using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Text;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// An expression of the app frontend, such as when a component is hidden: a value, or a function called with
/// expressions. The app frontend reads one as JSON, a call as a list that starts with the name of its function.
/// </summary>
/// <remarks>Two expressions are equal when they are written the same, apart from spacing.</remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract record FormsExpression
{
    private FormsExpression() { }

    /// <summary>How deep calls are nested in the expression: 0 for a value, 1 for a call of values.</summary>
    public abstract int Depth { get; }

    /// <summary>Parses a frontend expression written as JSON, such as a gateway condition expression.</summary>
    public static bool TryParse(string text, [NotNullWhen(true)] out FormsExpression? expression)
    {
        SerializationCompat.ThrowIfNull(text, nameof(text));
        using NanoJsonReader reader = AppFileJson.CreateReader(allowDuplicateKeys: false);
        if (reader.TryRead(text, out NanoJsonValue value, out _))
        {
            expression = Read(value);
            return expression is not null;
        }

        expression = null;
        return false;
    }

    /// <summary>A text.</summary>
    public sealed record Text(string Value) : FormsExpression
    {
        /// <inheritdoc/>
        public override int Depth => 0;
    }

    /// <summary>A number, as the app frontend reads one: a double.</summary>
    public sealed record Number(double Value) : FormsExpression
    {
        /// <inheritdoc/>
        public override int Depth => 0;
    }

    /// <summary><c>true</c> or <c>false</c>.</summary>
    public sealed record Bool(bool Value) : FormsExpression
    {
        /// <inheritdoc/>
        public override int Depth => 0;
    }

    /// <summary><c>null</c>.</summary>
    public sealed record Null : FormsExpression
    {
        /// <summary>The one <c>null</c>.</summary>
        public static readonly Null Value = new();

        private Null() { }

        /// <inheritdoc/>
        public override int Depth => 0;
    }

    /// <summary>A function called with expressions.</summary>
    public sealed record FunctionCall(string Function, ValueList<FormsExpression> Arguments) : FormsExpression
    {
        /// <inheritdoc/>
        public override int Depth => 1 + (Arguments.Count == 0 ? 0 : Arguments.Max(argument => argument.Depth));
    }

    // The expression a value of a file is, or null when it is not one: an object, a list that does not start with
    // the name of a function, or a list in it that does not.
    internal static FormsExpression? Read(NanoJsonValue value)
    {
        switch (value.Type)
        {
            case NanoJsonType.String:
                return new Text(value.GetString());
            case NanoJsonType.Number:
                return value.TryGetDouble(out double number) ? new Number(number) : null;
            case NanoJsonType.Boolean:
                return new Bool(value.GetBool());
            case NanoJsonType.Null:
                return Null.Value;
            case NanoJsonType.Array:
                break;
            default:
                return null;
        }

        string? function = null;
        var arguments = new FormsExpression[Math.Max(value.Count - 1, 0)];
        int index = -1;
        foreach (NanoJsonValue item in value.EnumerateArray())
        {
            if (index < 0)
            {
                if (!item.TryGetString(out string name))
                {
                    return null;
                }

                function = name;
            }
            else if (Read(item) is { } argument)
            {
                arguments[index] = argument;
            }
            else
            {
                return null;
            }

            index++;
        }

        return function is null ? null : new FunctionCall(function, new ValueList<FormsExpression>(arguments));
    }

    // The expression as JSON, on one line.
    internal string ToJson()
    {
        var json = new StringBuilder();
        Write(this, json);
        return json.ToString();
    }

    private static void Write(FormsExpression expression, StringBuilder json)
    {
        switch (expression)
        {
            case Text text:
                json.Append(NanoJsonEdit.Quote(text.Value));
                break;
            case Number number when double.IsNaN(number.Value) || double.IsInfinity(number.Value):
                throw new InvalidOperationException("JSON has no number that is not finite.");
            case Number number:
                json.Append(number.Value.ToString("R", CultureInfo.InvariantCulture));
                break;
            case Bool boolean:
                json.Append(boolean.Value ? "true" : "false");
                break;
            case Null:
                json.Append("null");
                break;
            case FunctionCall call:
                json.Append('[').Append(NanoJsonEdit.Quote(call.Function));
                foreach (FormsExpression argument in call.Arguments)
                {
                    json.Append(", ");
                    Write(argument, json);
                }

                json.Append(']');
                break;
        }
    }
}
