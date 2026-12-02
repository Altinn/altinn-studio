using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using TestApp.Shared;

namespace Altinn.App.Integration.Tests.Scenarios.TaskValidation;

public sealed record TaskValidationProbeState(int SubmitOnlyRuns, string[] EndedTasks);

internal sealed class TaskValidationProbe : IEndpointConfigurator
{
    private readonly object _gate = new();
    private int _submitOnlyRuns;
    private readonly List<string> _endedTasks = [];

    public void ConfigureEndpoints(WebApplication app)
    {
        app.MapPost(
            "/test/task-validation/reset",
            () =>
            {
                lock (_gate)
                {
                    _submitOnlyRuns = 0;
                    _endedTasks.Clear();
                }
                return Results.Ok();
            }
        );
        app.MapGet(
            "/test/task-validation/state",
            () =>
            {
                lock (_gate)
                    return Results.Ok(new TaskValidationProbeState(_submitOnlyRuns, _endedTasks.ToArray()));
            }
        );
    }

    public void RecordSubmitOnlyRun() => Interlocked.Increment(ref _submitOnlyRuns);

    public void RecordTaskEnded(string taskId)
    {
        lock (_gate)
            _endedTasks.Add(taskId);
    }
}

internal static class FormFields
{
    public static async Task<(string? Value, DataElement Element)> Read(
        IInstanceDataAccessor dataAccessor,
        string field
    )
    {
        DataElement element = dataAccessor.Instance.Data.Single(dataElement => dataElement.DataType == "model");
        var formData = await dataAccessor.GetFormDataWrapper(element);
        return (formData.Get(field) as string, element);
    }

    public static ValidationIssue Issue(
        ValidationIssueSeverity severity,
        string code,
        DataElement element,
        string field
    ) =>
        new()
        {
            Severity = severity,
            Code = code,
            Description = code,
            DataElementId = element.Id,
            Field = field,
        };
}

/// <summary>Validates as the user types: runs on every patch, as well as on process/next.</summary>
internal sealed class FormFieldsValidator : IValidator
{
    public string TaskId => "Task_1";

    public async Task<List<ValidationIssue>> Validate(
        IInstanceDataAccessor dataAccessor,
        string taskId,
        string? language
    )
    {
        var issues = new List<ValidationIssue>();
        var (property1, element) = await FormFields.Read(dataAccessor, "property1");
        if (string.IsNullOrEmpty(property1))
            issues.Add(FormFields.Issue(ValidationIssueSeverity.Error, "property1-required", element, "property1"));

        var (property2, _) = await FormFields.Read(dataAccessor, "property2");
        if (property2 is { Length: > 0 and < 3 })
            issues.Add(FormFields.Issue(ValidationIssueSeverity.Warning, "property2-short", element, "property2"));
        return issues;
    }

    public Task<bool> HasRelevantChanges(
        IInstanceDataAccessor dataAccessor,
        string taskId,
        DataElementChanges changes
    ) => Task.FromResult(true);
}

/// <summary>Runs only when the user submits, so a patch never reports it.</summary>
internal sealed class SubmitOnlyValidator(TaskValidationProbe probe) : IValidator
{
    public string TaskId => "Task_1";

    public bool NoIncrementalValidation => true;

    public async Task<List<ValidationIssue>> Validate(
        IInstanceDataAccessor dataAccessor,
        string taskId,
        string? language
    )
    {
        probe.RecordSubmitOnlyRun();
        var (property3, element) = await FormFields.Read(dataAccessor, "property3");
        return property3 == "forbidden"
            ? [FormFields.Issue(ValidationIssueSeverity.Error, "property3-forbidden", element, "property3")]
            : [];
    }

    public Task<bool> HasRelevantChanges(
        IInstanceDataAccessor dataAccessor,
        string taskId,
        DataElementChanges changes
    ) => Task.FromResult(false);
}

/// <summary>The reviewer cannot approve what the form asks to have reworked.</summary>
internal sealed class ReviewValidator : IValidator
{
    public string TaskId => "Task_2";

    public bool NoIncrementalValidation => true;

    public async Task<List<ValidationIssue>> Validate(
        IInstanceDataAccessor dataAccessor,
        string taskId,
        string? language
    )
    {
        var (property2, element) = await FormFields.Read(dataAccessor, "property2");
        return property2 == "needs-rework"
            ? [FormFields.Issue(ValidationIssueSeverity.Error, "rework-requested", element, "property2")]
            : [];
    }

    public Task<bool> HasRelevantChanges(
        IInstanceDataAccessor dataAccessor,
        string taskId,
        DataElementChanges changes
    ) => Task.FromResult(false);
}

internal sealed class TaskEndingProbe(TaskValidationProbe probe) : IOnTaskEndingHandler
{
    public bool ShouldRunForTask(string taskId) => true;

    public Task<HandlerResult> Execute(OnTaskEndingContext context)
    {
        probe.RecordTaskEnded(context.TaskId);
        return Task.FromResult(HandlerResult.Success());
    }
}

public static class ServiceRegistration
{
    public static void RegisterServices(IServiceCollection services)
    {
        services.AddSingleton<TaskValidationProbe>();
        services.AddSingleton<IEndpointConfigurator>(sp => sp.GetRequiredService<TaskValidationProbe>());
        services.AddTransient<IValidator, FormFieldsValidator>();
        services.AddTransient<IValidator, SubmitOnlyValidator>();
        services.AddTransient<IValidator, ReviewValidator>();
        services.AddTransient<IOnTaskEndingHandler, TaskEndingProbe>();
    }
}
