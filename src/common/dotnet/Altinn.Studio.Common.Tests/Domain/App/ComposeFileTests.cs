using System.Text;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

// Altinn.Studio.Common has an Assert of its own, which the enclosing namespace would find first.
using Assert = Xunit.Assert;

public sealed class ComposeFileTests
{
    private static bool? BuildsWithRootDockerfile(string yaml) =>
        ComposeFile.BuildsWith(Encoding.UTF8.GetBytes(yaml), "Dockerfile");

    [Theory]
    [InlineData("services:\n  app:\n    build: .\n")]
    [InlineData("services:\n  app:\n    build: ./\n")]
    [InlineData("services:\n  app:\n    build:\n      context: .\n      dockerfile: Dockerfile\n")]
    [InlineData("services:\n  app:\n    build:\n      context: .\n      dockerfile: ./Dockerfile\n")]
    [InlineData("services:\n  app:\n    build:\n      dockerfile: Dockerfile\n")]
    [InlineData("services:\n  app:\n    build:\n      context: App\n      dockerfile: ../Dockerfile\n")]
    [InlineData("services:\n  db:\n    image: postgres\n  app:\n    build: { context: . }\n")]
    public void A_service_that_builds_with_the_dockerfile_at_the_root_is_found(string yaml)
    {
        Assert.True(BuildsWithRootDockerfile(yaml));
    }

    [Theory]
    [InlineData("services:\n  app:\n    image: example.test/app\n")]
    [InlineData("services:\n  app:\n    build: App\n")]
    [InlineData("services:\n  app:\n    build:\n      context: .\n      dockerfile: App/Dockerfile\n")]
    [InlineData("services:\n  app:\n    build:\n      context: .\n      dockerfile_inline: FROM scratch\n")]
    [InlineData("services:\n  app:\n    build: https://example.test/app.git\n")]
    [InlineData("version: '3'\n")]
    [InlineData("")]
    public void A_file_whose_services_build_with_no_dockerfile_at_the_root_is_not(string yaml)
    {
        Assert.False(BuildsWithRootDockerfile(yaml));
    }

    [Theory]
    [InlineData("services: [unclosed")]
    [InlineData("services:\n  app:\n    <<: *base\n")]
    [InlineData("services:\n  app:\n    extends:\n      file: common.yml\n      service: app\n")]
    [InlineData("services:\n  app:\n    build: *build\n")]
    [InlineData("services:\n  app:\n    build:\n      context: ${CONTEXT}\n")]
    [InlineData("services:\n  app:\n    build:\n      context: /src\n      dockerfile: /src/Dockerfile\n")]
    public void A_file_that_does_not_show_what_it_builds_with_is_unknown(string yaml)
    {
        Assert.Null(BuildsWithRootDockerfile(yaml));
    }

    [Fact]
    public void A_service_that_builds_with_it_wins_over_one_that_does_not_show_it()
    {
        Assert.True(
            BuildsWithRootDockerfile(
                "services:\n  other:\n    build:\n      context: ${CONTEXT}\n  app:\n    build: .\n"
            )
        );
    }

    [Fact]
    public void A_file_that_is_not_utf8_is_unknown()
    {
        Assert.Null(ComposeFile.BuildsWith([0xff, 0xfe, 0x00], "Dockerfile"));
    }
}
