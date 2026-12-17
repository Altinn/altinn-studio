using System;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Parses the calculations of a <see cref="FormsCalculationsDocument"/> as a v8 app reads them: an object keyed by
/// the field each one sets.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V8CalculationsParser
{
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
        [NotNullWhen(true)] out string? value,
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

        if (!calculation.TryGetExpression(exactCase: true, out _, out problem))
            return false;
        value = calculation.Name;
        return true;
    }
}
