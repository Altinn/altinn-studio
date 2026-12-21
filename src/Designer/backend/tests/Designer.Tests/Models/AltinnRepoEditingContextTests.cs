#nullable enable
using System;
using Altinn.Studio.Designer.Models;
using Xunit;

namespace Designer.Tests.Models;

public class AltinnRepoEditingContextTests
{
    [Fact]
    public void TryFromOrgRepoDeveloper_CreatesContextForValidNames()
    {
        bool created = AltinnRepoEditingContext.TryFromOrgRepoDeveloper(
            "ttd",
            "my-app",
            "test.user_1",
            out AltinnRepoEditingContext? context
        );

        Assert.True(created);
        Assert.Equal(AltinnRepoEditingContext.FromOrgRepoDeveloper("ttd", "my-app", "test.user_1"), context);
    }

    [Theory]
    [InlineData("-ttd", "my-app", "testUser")]
    [InlineData("ttd", "My-App", "testUser")]
    [InlineData("ttd", "my-app_SCHEDULED_FOR_DELETE_1", "testUser")]
    [InlineData("ttd", "datamodels", "testUser")]
    [InlineData("ttd", "my-app", ".testUser")]
    [InlineData("", "my-app", "testUser")]
    public void TryFromOrgRepoDeveloper_ReturnsFalseWhereFromOrgRepoDeveloperThrows(
        string org,
        string repo,
        string developer
    )
    {
        bool created = AltinnRepoEditingContext.TryFromOrgRepoDeveloper(
            org,
            repo,
            developer,
            out AltinnRepoEditingContext? context
        );

        Assert.False(created);
        Assert.Null(context);
        Assert.Throws<ArgumentException>(() => AltinnRepoEditingContext.FromOrgRepoDeveloper(org, repo, developer));
    }
}
