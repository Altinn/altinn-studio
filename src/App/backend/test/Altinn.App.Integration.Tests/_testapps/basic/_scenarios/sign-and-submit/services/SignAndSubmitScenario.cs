using System.Collections.Generic;
using System.Threading.Tasks;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Auth;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Altinn.App.Integration.Tests.Scenarios.SignAndSubmit;

/// <summary>
/// Refuses the form when property1 is "invalid", so a test can make a sign and submit fail validation.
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

/// <summary>
/// A validator that checks who submits, as an app does when only the person who fills in the form may sign it. It
/// refuses a caller that is not an end user, but only when property1 is "signer-check", so other tests are unaffected.
/// </summary>
public sealed class RefuseUnlessTheCallerIsTheUser(IAuthenticationContext authenticationContext) : IFormDataValidator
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
        Authenticated caller = authenticationContext.Current;
        if (model.property1 == "signer-check" && caller is not Authenticated.User)
        {
            issues.Add(
                new ValidationIssue
                {
                    Field = "property1",
                    Severity = ValidationIssueSeverity.Error,
                    Description = $"validated as {caller.GetType().Name}",
                    Code = "caller-is-not-the-user",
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
        services.AddTransient<IFormDataValidator, RefuseInvalidProperty1>();
        services.AddTransient<IFormDataValidator, RefuseUnlessTheCallerIsTheUser>();
    }
}
