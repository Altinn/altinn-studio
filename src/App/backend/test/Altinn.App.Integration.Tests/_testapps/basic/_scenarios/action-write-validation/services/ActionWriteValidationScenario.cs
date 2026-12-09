using System.Collections.Generic;
using System.Threading.Tasks;
using Altinn.App.Core.Features;
using Altinn.App.Core.Models.UserAction;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Altinn.App.Integration.Tests.Scenarios.ActionWriteValidation;

/// <summary>
/// The action of process/next with "write": stamps the form and the instance's data values through the data mutator.
/// </summary>
public sealed class StampingWriteAction : IUserAction
{
    public string Id => "write";

    public async Task<UserActionResult> HandleAction(UserActionContext context)
    {
        DataElement form = context.DataMutator.Instance.Data.Find(d => d.DataType == "model");
        var model = (Altinn.App.Models.model.model)await context.DataMutator.GetFormData(form);
        model.property2 = "stamped by the action";
        context.DataMutator.Instance.DataValues ??= new Dictionary<string, string>();
        context.DataMutator.Instance.DataValues["stamped"] = "yes";
        return UserActionResult.SuccessResult();
    }
}

/// <summary>
/// Refuses the form when property1 is "invalid", so a test can make a transition fail validation.
/// </summary>
public sealed class RefuseInvalidProperty1 : IFormDataValidator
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
        return Task.FromResult(issues);
    }
}

public static class ServiceRegistration
{
    public static void RegisterServices(IServiceCollection services)
    {
        services.AddTransient<IUserAction, StampingWriteAction>();
        services.AddTransient<IFormDataValidator, RefuseInvalidProperty1>();
    }
}
