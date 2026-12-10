using System;
using Altinn.Platform.Storage.Models;
using Altinn.Platform.Storage.Repository;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Altinn.Platform.Storage.Helpers;

/// <summary>
/// The problem details that the instance endpoints answer with, so that a condition has the same
/// <c>type</c> on every endpoint.
/// </summary>
internal static class InstanceProblems
{
    /// <summary>
    /// 404: the instance does not exist.
    /// </summary>
    internal static ProblemDetails InstanceNotFound(string detail) =>
        new()
        {
            Status = StatusCodes.Status404NotFound,
            Type = "instance_not_found",
            Title = "Instance not found",
            Detail = detail,
        };

    /// <summary>
    /// 404: Storage has no metadata for the application of the instance.
    /// </summary>
    internal static ProblemDetails ApplicationNotFound(string appId) =>
        new()
        {
            Status = StatusCodes.Status404NotFound,
            Type = "application_not_found",
            Title = "Application not found",
            Detail = $"Cannot find application {appId} in storage",
        };

    /// <summary>
    /// 400: the application metadata does not declare the data type.
    /// </summary>
    internal static ProblemDetails DataTypeNotDeclared() =>
        new()
        {
            Status = StatusCodes.Status400BadRequest,
            Type = "data_type_not_declared",
            Title = "Data type not declared",
            Detail = "Requested element type is not declared in application metadata",
        };

    /// <summary>
    /// 404: the instance has no data element with the id.
    /// </summary>
    internal static ProblemDetails DataElementNotFound(Guid dataElementId) =>
        DataElementNotFound($"Unable to find any data element with id: {dataElementId}.");

    /// <summary>
    /// 404: the instance has no data element with the id, or it is deleted.
    /// </summary>
    internal static ProblemDetails DataElementNotFound(string detail) =>
        new()
        {
            Status = StatusCodes.Status404NotFound,
            Type = "data_element_not_found",
            Title = "Data element not found",
            Detail = detail,
        };

    /// <summary>
    /// 409: the data element is locked, and its data type is not bound to a task.
    /// </summary>
    internal static ProblemDetails DataElementLocked(Guid dataElementId) =>
        DataElementLocked($"Data element {dataElementId} is locked and cannot be updated");

    /// <summary>
    /// 409: the data element is locked.
    /// </summary>
    internal static ProblemDetails DataElementLocked(string detail) =>
        new()
        {
            Status = StatusCodes.Status409Conflict,
            Type = "data_element_locked",
            Title = "Data element locked",
            Detail = detail,
        };

    /// <summary>
    /// 422: the uploaded file is empty.
    /// </summary>
    internal static ProblemDetails EmptyFile() =>
        new()
        {
            Status = StatusCodes.Status422UnprocessableEntity,
            Type = "empty_file",
            Title = "Empty file",
            Detail = "Could not process attached file",
        };

    /// <summary>
    /// 412: the current blob version of the data element is not the one the request expected.
    /// </summary>
    internal static ProblemDetails DataElementBlobVersionMismatch(
        DataElementBlobVersionMismatchException exception
    ) =>
        new()
        {
            Status = StatusCodes.Status412PreconditionFailed,
            Type = "data_element_blob_version_mismatch",
            Title = "Data element blob version mismatch",
            Detail = exception.Message,
        };

    /// <summary>
    /// 409: the process status of the instance does not allow the change.
    /// </summary>
    internal static ProblemDetails ProcessStatusConflict(
        ProcessStatusConflictException exception
    ) =>
        new()
        {
            Status = StatusCodes.Status409Conflict,
            Type = "process_status_conflict",
            Title = "Process status conflict",
            Detail = exception.Message,
        };

    /// <summary>
    /// The status code that the repository suggests, with the message of <paramref name="exception"/>. The
    /// exceptions for a condition that an endpoint can also detect itself get the same type as when it does.
    /// </summary>
    internal static ProblemDetails Repository(RepositoryException exception) =>
        exception switch
        {
            ProcessStatusConflictException processStatusConflict => ProcessStatusConflict(
                processStatusConflict
            ),
            InstanceNotFoundException => InstanceNotFound(exception.Message),
            DataElementNotFoundException => DataElementNotFound(exception.Message),
            DataElementLockedException => DataElementLocked(exception.Message),
            _ => new()
            {
                Status = (int)exception.StatusCodeSuggestion!.Value,
                Detail = exception.Message,
            },
        };
}
