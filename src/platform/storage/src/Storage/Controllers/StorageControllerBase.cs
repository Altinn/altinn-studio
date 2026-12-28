using Microsoft.AspNetCore.Mvc;

namespace Altinn.Platform.Storage.Controllers;

/// <summary>
/// Base class for the Storage controllers that answer with <see cref="ProblemDetails"/> built outside the controller.
/// </summary>
public abstract class StorageControllerBase : ControllerBase
{
    /// <summary>
    /// Answers with <paramref name="problem"/> the way the other <c>Problem</c> overloads do, so the
    /// <see cref="Microsoft.AspNetCore.Mvc.Infrastructure.ProblemDetailsFactory"/> adds the <c>traceId</c> and
    /// fills in defaults.
    /// </summary>
    protected ObjectResult Problem(ProblemDetails problem) =>
        Problem(
            problem.Detail,
            problem.Instance,
            problem.Status,
            problem.Title,
            problem.Type,
            problem.Extensions
        );
}
