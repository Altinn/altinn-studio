using System;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Constants;
using Altinn.Studio.Designer.Repository;
using Altinn.Studio.Designer.Repository.Models;
using Altinn.Studio.Designer.Services.Implementation;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Xunit;

namespace Designer.Tests.Services;

public class AdminAuditLoggerTests
{
    private const string Org = "ttd";
    private const string Env = "tt02";
    private const string App = "test-app";
    private const string InstanceId = "51e58b12-6de1-4d0f-9052-ec2ee9d43adf";
    private const string UserName = "testDeveloper";
    private const long EntryId = 42;

    private readonly Mock<IAdminAuditLogRepository> _repositoryMock = new();
    private readonly FakeTimeProvider _timeProvider = new();

    [Fact]
    public async Task LogInstanceDeletionRequestedAsync_WritesRequestedEntryAndReturnsEntryId()
    {
        AdminAuditLogEntry capturedEntry = null;
        _repositoryMock
            .Setup(r => r.AddAsync(It.IsAny<AdminAuditLogEntry>(), It.IsAny<CancellationToken>()))
            .Callback<AdminAuditLogEntry, CancellationToken>((entry, _) => capturedEntry = entry)
            .ReturnsAsync(EntryId);
        var auditLogger = CreateAuditLogger();

        long entryId = await auditLogger.LogInstanceDeletionRequestedAsync(Org, Env, App, InstanceId);

        Assert.Equal(EntryId, entryId);
        Assert.NotNull(capturedEntry);
        Assert.Equal(Org, capturedEntry.Org);
        Assert.Equal(Env, capturedEntry.Env);
        Assert.Equal(App, capturedEntry.App);
        Assert.Equal(InstanceId, capturedEntry.InstanceId);
        Assert.Equal(AdminAuditActions.DeleteInstance, capturedEntry.Action);
        Assert.Equal(AdminAuditStatuses.Requested, capturedEntry.Status);
        Assert.Equal(UserName, capturedEntry.UserName);
        Assert.Equal(_timeProvider.GetUtcNow(), capturedEntry.Timestamp);
    }

    [Fact]
    public async Task LogInstanceDeletionCompletedAsync_UpdatesEntryStatusToCompleted()
    {
        var auditLogger = CreateAuditLogger();

        await auditLogger.LogInstanceDeletionCompletedAsync(EntryId);

        _repositoryMock.Verify(
            r => r.UpdateStatusAsync(EntryId, AdminAuditStatuses.Completed, It.IsAny<CancellationToken>()),
            Times.Once
        );
    }

    [Fact]
    public async Task LogInstanceDeletionFailedAsync_UpdatesEntryStatusToFailed()
    {
        var auditLogger = CreateAuditLogger();

        await auditLogger.LogInstanceDeletionFailedAsync(EntryId);

        _repositoryMock.Verify(
            r => r.UpdateStatusAsync(EntryId, AdminAuditStatuses.Failed, It.IsAny<CancellationToken>()),
            Times.Once
        );
    }

    [Fact]
    public async Task LogWorkflowActionRequestedAsync_WritesRequestedEntryWithTheWorkflowAndReturnsEntryId()
    {
        var workflowId = Guid.NewGuid();
        AdminAuditLogEntry capturedEntry = null;
        _repositoryMock
            .Setup(r => r.AddAsync(It.IsAny<AdminAuditLogEntry>(), It.IsAny<CancellationToken>()))
            .Callback<AdminAuditLogEntry, CancellationToken>((entry, _) => capturedEntry = entry)
            .ReturnsAsync(EntryId);
        var auditLogger = CreateAuditLogger();

        long entryId = await auditLogger.LogWorkflowActionRequestedAsync(
            Org,
            Env,
            App,
            InstanceId,
            workflowId,
            AdminAuditActions.FailWorkflow
        );

        Assert.Equal(EntryId, entryId);
        Assert.NotNull(capturedEntry);
        Assert.Equal(InstanceId, capturedEntry.InstanceId);
        Assert.Equal(workflowId, capturedEntry.WorkflowId);
        Assert.Equal(AdminAuditActions.FailWorkflow, capturedEntry.Action);
        Assert.Equal(AdminAuditStatuses.Requested, capturedEntry.Status);
        Assert.Equal(UserName, capturedEntry.UserName);
    }

    [Fact]
    public async Task LogWorkflowActionCompletedAndFailedAsync_UpdateTheEntryStatus()
    {
        var auditLogger = CreateAuditLogger();

        await auditLogger.LogWorkflowActionCompletedAsync(EntryId);
        await auditLogger.LogWorkflowActionFailedAsync(EntryId + 1);

        _repositoryMock.Verify(
            r => r.UpdateStatusAsync(EntryId, AdminAuditStatuses.Completed, It.IsAny<CancellationToken>()),
            Times.Once
        );
        _repositoryMock.Verify(
            r => r.UpdateStatusAsync(EntryId + 1, AdminAuditStatuses.Failed, It.IsAny<CancellationToken>()),
            Times.Once
        );
    }

    [Fact]
    public async Task LogWorkflowBulkActionRequestedAsync_WritesRequestedEntryWithTheDetailsAndNoInstance()
    {
        const string details = /*lang=json,strict*/
            """{"request":{"stepOperationId":"ExecuteServiceTask: 2","limit":5}}""";
        AdminAuditLogEntry capturedEntry = null;
        _repositoryMock
            .Setup(r => r.AddAsync(It.IsAny<AdminAuditLogEntry>(), It.IsAny<CancellationToken>()))
            .Callback<AdminAuditLogEntry, CancellationToken>((entry, _) => capturedEntry = entry)
            .ReturnsAsync(EntryId);
        var auditLogger = CreateAuditLogger();

        long entryId = await auditLogger.LogWorkflowBulkActionRequestedAsync(
            Org,
            Env,
            App,
            AdminAuditActions.ResumeFailedWorkflows,
            details
        );

        Assert.Equal(EntryId, entryId);
        Assert.NotNull(capturedEntry);
        Assert.Equal(Org, capturedEntry.Org);
        Assert.Equal(Env, capturedEntry.Env);
        Assert.Equal(App, capturedEntry.App);
        Assert.Null(capturedEntry.InstanceId);
        Assert.Null(capturedEntry.WorkflowId);
        Assert.Equal(AdminAuditActions.ResumeFailedWorkflows, capturedEntry.Action);
        Assert.Equal(details, capturedEntry.Details?.ToString());
        Assert.Equal(AdminAuditStatuses.Requested, capturedEntry.Status);
        Assert.Equal(UserName, capturedEntry.UserName);
    }

    [Theory]
    [InlineData(true, AdminAuditStatuses.Completed)]
    [InlineData(false, AdminAuditStatuses.Failed)]
    public async Task LogWorkflowBulkActionOutcomeAsync_UpdatesTheStatusAndTheDetails(bool succeeded, string status)
    {
        const string details = /*lang=json,strict*/
            """{"request":{"limit":5},"response":{"statusCode":202,"resumed":5}}""";
        var auditLogger = CreateAuditLogger();

        await auditLogger.LogWorkflowBulkActionOutcomeAsync(EntryId, succeeded, details);

        _repositoryMock.Verify(
            r => r.UpdateStatusAsync(EntryId, status, details, It.IsAny<CancellationToken>()),
            Times.Once
        );
    }

    private AdminAuditLogger CreateAuditLogger() =>
        new(_repositoryMock.Object, CreateHttpContextAccessorWithAuthenticatedUser(), _timeProvider);

    private static IHttpContextAccessor CreateHttpContextAccessorWithAuthenticatedUser()
    {
        var identity = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, UserName) }, "TestAuthentication");
        var httpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) };
        var httpContextAccessorMock = new Mock<IHttpContextAccessor>();
        httpContextAccessorMock.Setup(a => a.HttpContext).Returns(httpContext);
        return httpContextAccessorMock.Object;
    }
}
