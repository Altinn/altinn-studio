using System.Text.Json;
using Altinn.App.Core.Exceptions;
using Altinn.App.Core.Models.Expressions;

namespace Altinn.App.Core.Internal.Expressions;

/// <summary>
/// Custom exception for <see cref="ExpressionEvaluator" /> to throw when expressions contain type errors.
/// </summary>
public class ExpressionEvaluatorTypeErrorException : AltinnException
{
    /// <summary>
    /// The message with the values of the expression in it, which can be what a user has answered. Do not log it.
    /// </summary>
    public string Details { get; }

    /// <inheritdoc />
    public ExpressionEvaluatorTypeErrorException(string msg)
        : this(msg, details: msg) { }

    /// <summary>
    /// Create an exception with a message that has no values, since messages are logged.
    /// </summary>
    /// <param name="msg">the message</param>
    /// <param name="details">the message with the values</param>
    internal ExpressionEvaluatorTypeErrorException(string msg, string details)
        : base(msg)
    {
        Details = details;
    }

    /// <summary>
    /// Create an exception with the types of the args in the message, and their json representation in the details.
    /// </summary>
    /// <param name="msg">the message</param>
    /// <param name="method">the method name</param>
    /// <param name="args">the list of evaluated arguments</param>
    /// <param name="details">the message with the values, when it needs some of its own</param>
    internal ExpressionEvaluatorTypeErrorException(
        string msg,
        ExpressionFunction method,
        ExpressionValue[] args,
        string? details = null
    )
        : this(
            Describe(msg, method, args.Select(TypeOf)),
            Describe(details ?? msg, method, args.Select(a => a.ToString()))
        ) { }

    /// <summary>
    /// The type of the value. True and false are types of their own in JSON, but would be the answer here.
    /// </summary>
    internal static string TypeOf(ExpressionValue value) =>
        value.ValueKind is JsonValueKind.True or JsonValueKind.False ? "Boolean" : value.ValueKind.ToString();

    private static string Describe(string msg, ExpressionFunction method, IEnumerable<string> args) =>
        $"Type error in expression: {msg} with args: [\"{method}\" {string.Join(", ", args)}]";

    /// <inheritdoc />
    public ExpressionEvaluatorTypeErrorException(string msg, Exception innerException)
        : base(msg, innerException)
    {
        Details = msg;
    }
}
