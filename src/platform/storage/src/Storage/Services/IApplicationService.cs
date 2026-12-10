#nullable disable

using System.Threading.Tasks;
using Altinn.Platform.Storage.Interface.Models;
using Altinn.Platform.Storage.Models;
using Microsoft.AspNetCore.Mvc;

namespace Altinn.Platform.Storage.Services;

/// <summary>
/// This interface describes the required methods and features of a application service implementation.
/// </summary>
public interface IApplicationService
{
    /// <summary>
    /// Check if a datatype is valid for given app
    /// </summary>
    /// <param name="application">The application metadata to validate against.</param>
    /// <param name="dataType">The data type identifier for the data being uploaded.</param>
    /// <param name="currentTask">The task info of the currentTask of an ongoing process.</param>
    /// <returns>Result of validation. If the result (IsValid) is false, it will be described in ServiceError</returns>
    (bool IsValid, ServiceError ServiceError) ValidateDataTypeForApp(
        Application application,
        string dataType,
        string currentTask
    );

    /// <summary>
    /// Gets the application with the id, or the problem to answer with when there is none.
    /// </summary>
    /// <param name="appId">The id of the application.</param>
    /// <returns>
    /// Exactly one of <c>Application</c> and <c>Problem</c> is set. The problem is the 404
    /// <c>application_not_found</c>.
    /// </returns>
    Task<(Application Application, ProblemDetails Problem)> GetApplicationOrErrorAsync(
        string appId
    );
}
