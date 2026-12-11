using System.Collections.Generic;
using System.Threading.Tasks;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Altinn.App.Integration.Tests.Scenarios.SignAndSubmit;

/// <summary>
/// Refuses property1 "invalid" and a row with a negative amount, so a test can make a sign and submit fail validation.
/// </summary>
public sealed class SignAndSubmitValidator : IFormDataValidator
{
    public string DataType => "model";

    public bool HasRelevantChanges(object current, object previous) => true;

    public Task<List<ValidationIssue>> ValidateFormData(
        Instance instance,
        DataElement dataElement,
        object data,
        string language
    )
    {
        var model = (Altinn.App.Models.model.model)data;
        List<ValidationIssue> issues = [];
        if (model.property1 == "invalid")
        {
            issues.Add(
                new ValidationIssue
                {
                    Field = "property1",
                    Severity = ValidationIssueSeverity.Error,
                    Description = "property1 is invalid",
                    Code = "invalid-property1",
                }
            );
        }

        List<Altinn.App.Models.model.line> lines = model.lines ?? [];
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].amount < 0)
            {
                issues.Add(
                    new ValidationIssue
                    {
                        Field = $"lines[{i}].amount",
                        Severity = ValidationIssueSeverity.Error,
                        Description = $"The row {lines[i].label} has a negative amount",
                        Code = "negative-amount",
                    }
                );
            }
        }

        return Task.FromResult(issues);
    }
}

public static class ServiceRegistration
{
    public static void RegisterServices(IServiceCollection services)
    {
        services.AddTransient<IFormDataValidator, SignAndSubmitValidator>();
        // The scenario's layout hides a field and a row, which only this setting removes.
        services.PostConfigure<AppSettings>(settings => settings.RemoveHiddenData = true);
    }
}
