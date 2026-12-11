using System;
using System.Linq;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Constants;
using Altinn.Studio.Designer.Repository.Models;
using Altinn.Studio.Designer.Repository.ORMImplementation.Data;
using Designer.Tests.Fixtures;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;
using Npgsql;
using Xunit;

namespace Designer.Tests.DbIntegrationTests.AdminAuditLogRepository;

public class UpdateStatusAsyncTests : DbIntegrationTestsBase
{
    public UpdateStatusAsyncTests(DesignerDbFixture dbFixture)
        : base(dbFixture) { }

    [Fact]
    public async Task UpdateStatusAsync_ShouldUpdateStatusOfGivenEntryOnly()
    {
        string org = Guid.NewGuid().ToString();
        var repository = new Altinn.Studio.Designer.Repository.ORMImplementation.AdminAuditLogRepository(
            DbFixture.DbContext
        );
        long entryId = await repository.AddAsync(GenerateRequestedEntry(org));
        long otherEntryId = await repository.AddAsync(GenerateRequestedEntry(org));

        await repository.UpdateStatusAsync(entryId, AdminAuditStatuses.Completed);

        var updatedEntry = await DbFixture.DbContext.AdminAuditLog.AsNoTracking().SingleAsync(e => e.Id == entryId);
        var otherEntry = await DbFixture.DbContext.AdminAuditLog.AsNoTracking().SingleAsync(e => e.Id == otherEntryId);
        Assert.Equal(AdminAuditStatuses.Completed, updatedEntry.Status);
        Assert.Equal(AdminAuditStatuses.Requested, otherEntry.Status);
    }

    [Fact]
    public async Task UpdateStatusAsync_WithOutcome_SetsTheOutcomeOfGivenEntryOnly_AndKeepsItsDetails()
    {
        string org = Guid.NewGuid().ToString();
        var repository = new Altinn.Studio.Designer.Repository.ORMImplementation.AdminAuditLogRepository(
            DbFixture.DbContext
        );
        long entryId = await repository.AddAsync(
            GenerateRequestedEntry(org) with
            {
                Details = new JRaw( /*lang=json,strict*/
                    """{"limit":5}"""
                ),
            }
        );
        long otherEntryId = await repository.AddAsync(GenerateRequestedEntry(org));

        await repository.UpdateStatusAsync(
            entryId,
            AdminAuditStatuses.Completed, /*lang=json,strict*/
            """{"resumed":5}"""
        );

        var updatedEntry = await DbFixture.DbContext.AdminAuditLog.AsNoTracking().SingleAsync(e => e.Id == entryId);
        var otherEntry = await DbFixture.DbContext.AdminAuditLog.AsNoTracking().SingleAsync(e => e.Id == otherEntryId);
        Assert.Equal(AdminAuditStatuses.Completed, updatedEntry.Status);
        Assert.Equal(5, (int)JObject.Parse(updatedEntry.Outcome)["resumed"]);
        Assert.Equal(5, (int)JObject.Parse(updatedEntry.Details)["limit"]);
        Assert.Equal(AdminAuditStatuses.Requested, otherEntry.Status);
        Assert.Null(otherEntry.Outcome);
    }

    [Fact]
    public async Task TheDatabaseUserDesignerRunsAs_MayRecordAnOutcome_ButNotChangeTheDetails()
    {
        var admin = new Altinn.Studio.Designer.Repository.ORMImplementation.AdminAuditLogRepository(
            DbFixture.DbContext
        );
        long entryId = await admin.AddAsync(GenerateRequestedEntry(Guid.NewGuid().ToString()));
        var asDesigner = new NpgsqlConnectionStringBuilder(DbFixture.ConnectionString) { Options = "-c role=designer" };
        await using var dbContext = new DesignerdbContext(
            new DbContextOptionsBuilder<DesignerdbContext>().UseNpgsql(asDesigner.ConnectionString).Options
        );
        var repository = new Altinn.Studio.Designer.Repository.ORMImplementation.AdminAuditLogRepository(dbContext);

        await repository.UpdateStatusAsync(
            entryId,
            AdminAuditStatuses.Completed, /*lang=json,strict*/
            """{"resumed":5}"""
        );

        var updatedEntry = await DbFixture.DbContext.AdminAuditLog.AsNoTracking().SingleAsync(e => e.Id == entryId);
        Assert.Equal(AdminAuditStatuses.Completed, updatedEntry.Status);
        Assert.NotNull(updatedEntry.Outcome);
        var refused = await Assert.ThrowsAsync<PostgresException>(() =>
            dbContext
                .AdminAuditLog.Where(e => e.Id == entryId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(e => e.Details, "{}"))
        );
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
    }

    private static AdminAuditLogEntry GenerateRequestedEntry(string org) =>
        new()
        {
            Org = org,
            Env = "tt02",
            App = "test-app",
            InstanceId = Guid.NewGuid().ToString(),
            Action = AdminAuditActions.DeleteInstance,
            Status = AdminAuditStatuses.Requested,
            UserName = "testDeveloper",
            Timestamp = DateTimeOffset.UtcNow,
        };
}
