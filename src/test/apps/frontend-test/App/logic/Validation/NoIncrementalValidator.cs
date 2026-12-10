using Altinn.App.Core.Features;
using Altinn.App.Core.Models.Validation;
using Altinn.App.Models;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.logic.Validation;

/// <summary>
/// Stands in for a slow validator, such as a register lookup, which runs only on submit and not on save. Rejects the
/// middle name "invalid".
/// </summary>
public class NoIncrementalValidator : IFormDataValidator
{
    private const string MiddleNameField =
        "NyttNavn-grp-9313.NyttNavn-grp-9314.PersonMellomnavnNytt-datadef-34759.value";

    public string DataType => "ServiceModel-test";

    public bool NoIncrementalValidation => true;

    public bool HasRelevantChanges(object current, object previous) => true;

    public Task<List<ValidationIssue>> ValidateFormData(
        Instance instance,
        DataElement dataElement,
        object data,
        string? language
    )
    {
        var middleName = ((Skjema)data)
            .NyttNavngrp9313
            ?.NyttNavngrp9314
            ?.PersonMellomnavnNyttdatadef34759
            ?.value;
        List<ValidationIssue> issues = [];
        if (middleName == "invalid")
        {
            issues.Add(
                new ValidationIssue
                {
                    Field = MiddleNameField,
                    Description = "invalid er ikke en gyldig verdi (fra NoIncremental-validator)",
                    Severity = ValidationIssueSeverity.Error,
                }
            );
        }
        return Task.FromResult(issues);
    }
}
