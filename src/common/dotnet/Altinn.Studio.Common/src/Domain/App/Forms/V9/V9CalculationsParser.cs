using System;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Parses the calculations of a <see cref="FormsCalculationsDocument"/> as a v9 app reads them: a list of items that
/// each name the field they set. A v9 app checks every calculation file when it starts, and does not start when one
/// cannot be read.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V9CalculationsParser
{
    internal const string FieldName = "field";
    internal const string ExpressionName = "expression";

    private readonly FormsCalculationsDocument _document;

    /// <summary>Parses from a document.</summary>
    public V9CalculationsParser(FormsCalculationsDocument document)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        _document = document;
    }

    /// <summary>
    /// Parses that the file has its calculations as the list a v9 app reads, or says what is wrong and where. A v9
    /// app reads no file without one, and no file that has them as an object keyed by field, as v8 did.
    /// </summary>
    public bool TryParseList([NotNullWhen(false)] out AppFileProblem? problem)
    {
        NanoJsonValue calculations = _document.CalculationsValue;
        const string Path = "/" + FormsCalculationsDocument.CalculationsName;
        problem = calculations.Type switch
        {
            NanoJsonType.Undefined => new AppFileProblem(
                AppFileProblemKind.Missing,
                Path,
                _document.Range(_document.Root)
            ),
            NanoJsonType.Array when _document.Problems.Count == 0 => null,
            _ => new AppFileProblem(AppFileProblemKind.WrongType, Path, _document.Range(calculations)),
        };
        return problem is null;
    }

    /// <summary>
    /// Whether a calculation already names its field more than once, including when it is still keyed by field.
    /// v9 reads the name without regard to case.
    /// </summary>
    public static bool HasRepeatedField(CalculationEntry calculation)
    {
        SerializationCompat.ThrowIfNull(calculation, nameof(calculation));
        return calculation.Node.Type == NanoJsonType.Object && AppFileJson.Find(calculation.Node, FieldName, out _) > 1;
    }

    /// <summary>Parses one calculation as a v9 app reads it, or says what is wrong with it and where.</summary>
    public bool TryParse(
        CalculationEntry calculation,
        [NotNullWhen(true)] out V9Calculation? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        SerializationCompat.ThrowIfNull(calculation, nameof(calculation));
        if (!ReferenceEquals(calculation.Document, _document))
        {
            throw new ArgumentException(
                "The calculation is not from the document this parser reads.",
                nameof(calculation)
            );
        }

        value = null;
        if (calculation.Name is not null)
        {
            problem = new AppFileProblem(
                AppFileProblemKind.WrongType,
                "/" + FormsCalculationsDocument.CalculationsName,
                _document.Range(_document.CalculationsValue)
            );
            return false;
        }

        string path = calculation.Path;
        if (calculation.Node.Type != NanoJsonType.Object)
        {
            problem = new AppFileProblem(AppFileProblemKind.WrongType, path, calculation.Range);
            return false;
        }

        if (
            !AppFileJson.TryReadString(
                calculation.Node,
                FieldName,
                out string? field,
                out AppFileProblemKind wrong,
                out NanoJsonValue at
            )
        )
        {
            problem = new AppFileProblem(wrong, path + "/" + FieldName, _document.Range(at));
            return false;
        }

        // v9 needs a field that is not blank.
        if (field is null || field.Trim().Length == 0)
        {
            problem = field is null
                ? new AppFileProblem(AppFileProblemKind.Missing, path + "/" + FieldName, calculation.Range)
                : new AppFileProblem(AppFileProblemKind.WrongType, path + "/" + FieldName, _document.Range(at));
            return false;
        }

        int count = AppFileJson.Find(calculation.Node, ExpressionName, out NanoJsonProperty expression);
        if (count != 1 || expression.Value.Type == NanoJsonType.Null)
        {
            problem = new AppFileProblem(
                count > 1 ? AppFileProblemKind.Repeated : AppFileProblemKind.Missing,
                path + "/" + ExpressionName,
                count == 0 ? calculation.Range : _document.Range(expression.Value)
            );
            return false;
        }

        if (FormsExpression.Read(expression.Value) is not { } parsed)
        {
            problem = new AppFileProblem(
                AppFileProblemKind.WrongType,
                path + "/" + ExpressionName,
                _document.Range(expression.Value)
            );
            return false;
        }

        value = new V9Calculation(field, parsed);
        problem = null;
        return true;
    }
}

/// <summary>A calculation of a v9 app: valid, as <see cref="V9CalculationsParser"/> gave it.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V9Calculation
{
    internal V9Calculation(string field, FormsExpression expression)
    {
        Field = field;
        Expression = expression;
    }

    /// <summary>The field of the data model it sets, which is never blank.</summary>
    public string Field { get; }

    /// <summary>The expression that computes the value of <see cref="Field"/>.</summary>
    public FormsExpression Expression { get; }
}
