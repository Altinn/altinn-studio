using System.Collections.Generic;
using System.Linq;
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

/// <summary>Records the tasks whose task-end hooks ran, so a test can tell a refused transition from a started one.</summary>
internal sealed class EndedTasksProbe : IEndpointConfigurator, IOnTaskEndingHandler
{
    private readonly object _gate = new();
    private readonly List<string> _endedTasks = [];

    public void ConfigureEndpoints(WebApplication app)
    {
        app.MapPost(
            "/test/task-validation/reset",
            () =>
            {
                lock (_gate)
                    _endedTasks.Clear();
                return Results.Ok();
            }
        );
        app.MapGet(
            "/test/task-validation/ended-tasks",
            () =>
            {
                lock (_gate)
                    return Results.Ok(_endedTasks.ToArray());
            }
        );
    }

    public bool ShouldRunForTask(string taskId) => true;

    public Task<HandlerResult> Execute(OnTaskEndingContext context)
    {
        lock (_gate)
            _endedTasks.Add(context.TaskId);
        return Task.FromResult(HandlerResult.Success());
    }
}

/// <summary>Refuses Task_1 while property1 is empty.</summary>
internal sealed class Property1RequiredValidator : IValidator
{
    public string TaskId => "Task_1";

    public async Task<List<ValidationIssue>> Validate(
        IInstanceDataAccessor dataAccessor,
        string taskId,
        string? language
    )
    {
        DataElement element = dataAccessor.Instance.Data.Single(dataElement => dataElement.DataType == "model");
        var formData = await dataAccessor.GetFormDataWrapper(element);
        if (formData.Get("property1") is string { Length: > 0 })
        {
            return [];
        }

        return
        [
            new ValidationIssue
            {
                Severity = ValidationIssueSeverity.Error,
                Code = "property1-required",
                Description = "property1-required",
                DataElementId = element.Id,
                Field = "property1",
            },
        ];
    }

    public Task<bool> HasRelevantChanges(
        IInstanceDataAccessor dataAccessor,
        string taskId,
        DataElementChanges changes
    ) => Task.FromResult(true);
}

public static class ServiceRegistration
{
    public static void RegisterServices(IServiceCollection services)
    {
        services.AddSingleton<EndedTasksProbe>();
        services.AddSingleton<IEndpointConfigurator>(sp => sp.GetRequiredService<EndedTasksProbe>());
        services.AddSingleton<IOnTaskEndingHandler>(sp => sp.GetRequiredService<EndedTasksProbe>());
        services.AddTransient<IValidator, Property1RequiredValidator>();
    }
}
