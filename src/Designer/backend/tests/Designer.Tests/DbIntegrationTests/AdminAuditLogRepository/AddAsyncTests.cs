using System;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Constants;
using Altinn.Studio.Designer.Repository.Models;
using Designer.Tests.Fixtures;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Designer.Tests.DbIntegrationTests.AdminAuditLogRepository;

public class AddAsyncTests : DbIntegrationTestsBase
{
    public AddAsyncTests(DesignerDbFixture dbFixture)
        : base(dbFixture) { }

    [Fact]
    public async Task AddAsync_ShouldInsertEntryInDatabaseAndReturnEntryId()
    {
        string org = Guid.NewGuid().ToString();
        var repository = new Altinn.Studio.Designer.Repository.ORMImplementation.AdminAuditLogRepository(
            DbFixture.DbContext
        );
        var entry = new AdminAuditLogEntry
        {
            Org = org,
            Env = "tt02",
            App = "test-app",
            InstanceId = "51e58b12-6de1-4d0f-9052-ec2ee9d43adf",
            Action = AdminAuditActions.DeleteInstance,
            Status = AdminAuditStatuses.Requested,
            UserName = "testDeveloper",
            Timestamp = new DateTimeOffset(2026, 8, 31, 12, 0, 0, TimeSpan.Zero),
        };

        long entryId = await repository.AddAsync(entry);

        var dbEntry = await DbFixture.DbContext.AdminAuditLog.AsNoTracking().SingleOrDefaultAsync(e => e.Org == org);

        Assert.NotNull(dbEntry);
        Assert.Equal(entryId, dbEntry.Id);
        Assert.Equal(entry.Env, dbEntry.Env);
        Assert.Equal(entry.App, dbEntry.App);
        Assert.Equal(entry.InstanceId, dbEntry.InstanceId);
        Assert.Equal(entry.Action, dbEntry.Action);
        Assert.Equal(entry.Status, dbEntry.Status);
        Assert.Equal(entry.UserName, dbEntry.UserName);
        Assert.Equal(entry.Timestamp.UtcDateTime, dbEntry.Timestamp.UtcDateTime);
        Assert.Null(dbEntry.WorkflowId);
    }

    [Fact]
    public async Task AddAsync_StoresTheWorkflowId_OfAWorkflowAction()
    {
        string org = Guid.NewGuid().ToString();
        var workflowId = Guid.NewGuid();
        var repository = new Altinn.Studio.Designer.Repository.ORMImplementation.AdminAuditLogRepository(
            DbFixture.DbContext
        );
        var entry = new AdminAuditLogEntry
        {
            Org = org,
            Env = "tt02",
            App = "test-app",
            InstanceId = "51e58b12-6de1-4d0f-9052-ec2ee9d43adf",
            WorkflowId = workflowId,
            Action = AdminAuditActions.ResumeWorkflow,
            Status = AdminAuditStatuses.Requested,
            UserName = "testDeveloper",
            Timestamp = new DateTimeOffset(2026, 10, 28, 12, 0, 0, TimeSpan.Zero),
        };

        await repository.AddAsync(entry);
        var entries = await repository.GetForOrgAsync(org);

        Assert.Equal(workflowId, Assert.Single(entries).WorkflowId);
    }

    [Fact]
    public async Task AddAsync_StoresTheDetails_OfAnActionOnManyInstances()
    {
        string org = Guid.NewGuid().ToString();
        var repository = new Altinn.Studio.Designer.Repository.ORMImplementation.AdminAuditLogRepository(
            DbFixture.DbContext
        );
        var entry = new AdminAuditLogEntry
        {
            Org = org,
            Env = "tt02",
            App = "test-app",
            Action = AdminAuditActions.ResumeFailedWorkflows,
            Details = new JRaw( /*lang=json,strict*/
                """{"request":{"stepOperationId":"ExecuteServiceTask: 2","limit":5}}"""
            ),
            Status = AdminAuditStatuses.Requested,
            UserName = "testDeveloper",
            Timestamp = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero),
        };

        await repository.AddAsync(entry);

        var stored = Assert.Single(await repository.GetForOrgAsync(org));
        Assert.Null(stored.InstanceId);
        Assert.NotNull(stored.Details);
        var details = JObject.Parse(stored.Details.ToString());
        Assert.Equal("ExecuteServiceTask: 2", (string)details["request"]["stepOperationId"]);
        Assert.Equal(5, (int)details["request"]["limit"]);
    }
}
