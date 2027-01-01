using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Models.Expressions;
using Microsoft.Extensions.Logging;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>
/// Evaluates the expressions in layouts. As in the app, an expression that cannot be evaluated has no value, so that a
/// mistake in it does not hide what the user has seen.
/// </summary>
internal sealed class PrintExpressions(ILogger<PrintExpressions> logger)
{
    private readonly HashSet<(string? ComponentId, string Reason)> _logged = [];

    public Task<ExpressionValue> Evaluate(Expression expression, ComponentContext context) =>
        OrElse(ExpressionValue.Null, context.EvaluateExpression(expression), context);

    /// <summary>The value as a text, or null when it is empty.</summary>
    public async Task<string?> GetText(Expression expression, ComponentContext context) =>
        (await Evaluate(expression, context)).ToStringForText() is { Length: > 0 } text ? text : null;

    private async Task<T> OrElse<T>(T standard, Task<T> evaluation, ComponentContext context)
    {
        try
        {
            return await evaluation;
        }
        catch (Exception exception) when (!ServiceFailures.StopsPdf(exception))
        {
            string? id = context.Component?.Id;
            if (_logged.Add((id, exception.Message)))
            {
                logger.LogWarning(
                    exception,
                    "The PDF ignores an expression in component {altinn.layout.component.id} that cannot be evaluated",
                    id
                );
            }

            return standard;
        }
    }
}
