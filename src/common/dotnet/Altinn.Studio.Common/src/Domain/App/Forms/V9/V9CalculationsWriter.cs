using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Writes what a v9 app reads of a calculation file into an <see cref="AppFileEdit"/>. Everything it does not change
/// stays as written.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V9CalculationsWriter
{
    private readonly AppFileEdit _edit;

    /// <summary>A writer into the changes of one document.</summary>
    public V9CalculationsWriter(AppFileEdit edit)
    {
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        _edit = edit;
    }

    /// <summary>
    /// Writes the calculations of the file as the list a v9 app reads, each with the field it sets. Every calculation
    /// written as a property of an object is given, in order, and becomes an item with what it has written in it. A
    /// file without calculations gets an empty list.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The calculations given are not those of the document, in its order, or a field is blank.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The calculations are written as neither an object nor nothing, or one of them writes its field more than once.
    /// </exception>
    public void SetCalculations(ValueList<(CalculationEntry Calculation, string Field)> calculations)
    {
        var document = (FormsCalculationsDocument)_edit.Document;
        ValueList<CalculationEntry> written = document.Calculations;
        if (calculations.Count != written.Count)
        {
            throw new ArgumentException(
                "Every calculation of the document is given, in its order.",
                nameof(calculations)
            );
        }

        NanoJsonValue list = document.CalculationsValue;
        if (list.Type == NanoJsonType.Undefined)
        {
            _edit.Json.Add(document.Root, FormsCalculationsDocument.CalculationsName, "[]");
            return;
        }

        if (list.Type != NanoJsonType.Object || document.Problems.Count > 0)
        {
            throw new InvalidOperationException("The calculations are not written as an object.");
        }

        for (int index = 0; index < calculations.Count; index++)
        {
            var (calculation, field) = calculations[index];
            SerializationCompat.ThrowIfNull(calculation, nameof(calculations));
            SerializationCompat.ThrowIfNull(field, nameof(calculations));
            if (!ReferenceEquals(calculation, written[index]))
            {
                throw new ArgumentException(
                    "Every calculation of the document is given, in its order.",
                    nameof(calculations)
                );
            }

            if (field.Trim().Length == 0)
            {
                throw new ArgumentException("A v9 app needs a field that is not blank.", nameof(calculations));
            }

            SetField(calculation, field);
        }

        _edit.Json.ToList(list);
    }

    /// <summary>Appends a calculation for <paramref name="field"/> to a v9 calculation list.</summary>
    /// <exception cref="ArgumentException">The field is blank.</exception>
    /// <exception cref="InvalidOperationException">The calculations are not written as a list.</exception>
    public void AddCalculation(string field, FormsExpression expression)
    {
        SerializationCompat.ThrowIfNull(field, nameof(field));
        SerializationCompat.ThrowIfNull(expression, nameof(expression));
        if (field.Trim().Length == 0)
        {
            throw new ArgumentException("A v9 app needs a field that is not blank.", nameof(field));
        }

        var document = (FormsCalculationsDocument)_edit.Document;
        NanoJsonValue list = document.CalculationsValue;
        if (list.Type != NanoJsonType.Array || document.Problems.Count > 0)
        {
            throw new InvalidOperationException("The calculations are not written as a list.");
        }

        string entry =
            "{\n  \""
            + V9CalculationsParser.FieldName
            + "\": "
            + NanoJsonEdit.Quote(field)
            + ",\n  \""
            + V9CalculationsParser.ExpressionName
            + "\": "
            + expression.ToJson()
            + "\n}";
        _edit.Json.AddItem(list, entry);
    }

    // The field goes first, where a person reads it as the name the calculation had.
    private void SetField(CalculationEntry calculation, string field)
    {
        const string name = V9CalculationsParser.FieldName;
        switch (AppFileJson.Find(calculation.Node, name, out NanoJsonProperty property))
        {
            case 0:
                _edit.Json.AddFirst(calculation.Node, name, NanoJsonEdit.Quote(field));
                break;
            case 1:
                _edit.Json.Replace(property.Value, NanoJsonEdit.Quote(field));
                break;
            default:
                throw new InvalidOperationException($"'{name}' is written more than once.");
        }
    }
}
