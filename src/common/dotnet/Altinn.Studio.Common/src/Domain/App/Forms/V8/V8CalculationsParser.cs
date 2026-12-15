using System;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Parses the calculations of a <see cref="FormsCalculationsDocument"/> as a v8 app reads them: an object keyed by
/// the field each one sets. A calculation either parses into a valid <see cref="V8Calculation"/> or gives the problem
/// that keeps it from being one.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V8CalculationsParser
{
    internal const string ExpressionName = "expression";

    private readonly FormsCalculationsDocument _document;

    /// <summary>Parses from a document.</summary>
    public V8CalculationsParser(FormsCalculationsDocument document)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        _document = document;
    }

    /// <summary>Parses one calculation as a v8 app reads it, or says what is wrong with it and where.</summary>
    public bool TryParse(
        CalculationEntry calculation,
        [NotNullWhen(true)] out V8Calculation? value,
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
        // v8 reads no calculation of a list, as it reads calculations only as an object.
        if (calculation.Name is null)
        {
            problem = new AppFileProblem(
                AppFileProblemKind.WrongType,
                "/" + FormsCalculationsDocument.CalculationsName,
                _document.Range(_document.CalculationsValue)
            );
            return false;
        }

        // v8 stops calculating at a calculation that is neither an object nor null, and leaves out one that is null
        // or has no expression.
        if (calculation.Node.Type != NanoJsonType.Object)
        {
            problem = new AppFileProblem(
                calculation.Node.Type == NanoJsonType.Null ? AppFileProblemKind.Missing : AppFileProblemKind.WrongType,
                calculation.Path,
                calculation.Range
            );
            return false;
        }

        // v8 reads the expression by its name as written here, case and all.
        int count = 0;
        NanoJsonProperty expression = default;
        foreach (NanoJsonProperty property in calculation.Node.EnumerateObject())
        {
            if (property.IsPropertyName(ExpressionName.AsSpan()))
            {
                expression = property;
                count++;
            }
        }

        if (count != 1 || expression.Value.Type == NanoJsonType.Null)
        {
            problem = new AppFileProblem(
                count > 1 ? AppFileProblemKind.Repeated : AppFileProblemKind.Missing,
                calculation.Path + "/" + ExpressionName,
                count == 0 ? calculation.Range : _document.Range(expression.Value)
            );
            return false;
        }

        value = new V8Calculation(calculation.Name);
        problem = null;
        return true;
    }
}

/// <summary>A calculation of a v8 app: valid, as <see cref="V8CalculationsParser"/> gave it.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8Calculation
{
    internal V8Calculation(string field)
    {
        Field = field;
    }

    /// <summary>
    /// The field of the data model it sets, as the name it is written under. Empty or blank when that name is.
    /// </summary>
    public string Field { get; }
}
