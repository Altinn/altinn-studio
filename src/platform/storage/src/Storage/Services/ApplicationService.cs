#nullable disable

using System;
using System.Threading.Tasks;
using Altinn.Platform.Storage.Helpers;
using Altinn.Platform.Storage.Interface.Models;
using Altinn.Platform.Storage.Models;
using Altinn.Platform.Storage.Repository;
using Microsoft.AspNetCore.Mvc;

namespace Altinn.Platform.Storage.Services;

/// <summary>
/// Service class with business logic related to applications.
/// </summary>
public class ApplicationService : IApplicationService
{
    private readonly IApplicationRepository _applicationRepository;

    /// <summary>
    /// Initializes a new instance of the <see cref="ApplicationService"/> class.
    /// </summary>
    public ApplicationService(IApplicationRepository applicationRepository)
    {
        _applicationRepository = applicationRepository;
    }

    /// <inheritdoc/>
    public (bool IsValid, ServiceError ServiceError) ValidateDataTypeForApp(
        Application application,
        string dataType,
        string currentTask
    )
    {
        if (application.DataTypes.Exists(e => e.Id == dataType && IsAllowedInTask(e, currentTask)))
        {
            return (true, null);
        }

        return (
            false,
            new ServiceError(
                405,
                $"DataType {dataType} is not declared in application metadata for app {application.Id}"
            )
        );
    }

    /// <inheritdoc/>
    public async Task<(Application Application, ProblemDetails Problem)> GetApplicationOrErrorAsync(
        string appId
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appId);

        string org = appId.Split("/")[0];
        Application appInfo = await _applicationRepository.FindOne(appId, org);

        return appInfo is null
            ? (null, InstanceProblems.ApplicationNotFound(appId))
            : (appInfo, null);
    }

    private static bool IsAllowedInTask(DataType dataType, string task)
    {
        if (dataType.TaskIds is not null)
        {
            return dataType.TaskIds.Count == 0 || dataType.TaskIds.Contains(task);
        }

        // v8 apps upload taskId instead of taskIds.
#pragma warning disable CS0618 // Type or member is obsolete
        return string.IsNullOrEmpty(dataType.TaskId) || dataType.TaskId == task;
#pragma warning restore CS0618 // Type or member is obsolete
    }
}
