using System.Net;
using Altinn.Platform.Storage.Helpers;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Repository;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Altinn.Platform.Storage.UnitTest.HelperTests;

public class InstanceProblemsTests
{
    public static TheoryData<RepositoryException, int, string?> RepositoryExceptions =>
        new()
        {
            { new InstanceNotFoundException("instance gone"), 404, "instance_not_found" },
            { new DataElementNotFoundException("element gone"), 404, "data_element_not_found" },
            { new DataElementLockedException("element locked"), 409, "data_element_locked" },
            {
                new ProcessStatusConflictException(ProcessStatus.Processing),
                409,
                "process_status_conflict"
            },
            { new RepositoryException("other", HttpStatusCode.Conflict), 409, null },
        };

    [Theory]
    [MemberData(nameof(RepositoryExceptions))]
    public void Repository_TypesTheConditionsEndpointsAlsoDetect(
        RepositoryException exception,
        int expectedStatus,
        string? expectedType
    )
    {
        ProblemDetails problem = InstanceProblems.Repository(exception);

        Assert.Equal(expectedStatus, problem.Status);
        Assert.Equal(expectedType, problem.Type);
        Assert.Equal(exception.Message, problem.Detail);
    }
}
