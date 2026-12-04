using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Altinn.Studio.AppContract.Tests;

// The fixtures are in src/common/app-contract/testdata/app-yaml, where every reader of deployment/app.yaml can test
// against them.
public sealed class DeploymentFileTests
{
    public static TheoryData<string> ValidFiles() => Fixtures("valid");

    public static TheoryData<string> InvalidFiles() => Fixtures("invalid");

    [Theory]
    [MemberData(nameof(ValidFiles))]
    public void Read_AcceptsAValidFile(string name)
    {
        DeploymentFileResult result = DeploymentFile.Read(Fixture("valid", name));

        Assert.True(
            result is DeploymentFileResult.Valid,
            result is DeploymentFileResult.Invalid invalid ? string.Join(Environment.NewLine, invalid.Errors) : null
        );
    }

    [Theory]
    [MemberData(nameof(InvalidFiles))]
    public void Read_RejectsAnInvalidFile(string name)
    {
        var invalid = Assert.IsType<DeploymentFileResult.Invalid>(DeploymentFile.Read(Fixture("invalid", name)));

        Assert.NotEmpty(invalid.Errors);
    }

    [Fact]
    public void Read_SaysThatAFieldWeOwnIsNotAField()
    {
        var invalid = Assert.IsType<DeploymentFileResult.Invalid>(
            DeploymentFile.Read(Fixture("invalid", "owned-image.yaml"))
        );

        Assert.Contains(invalid.Errors, e => e.StartsWith("/spec/image: is not a field", StringComparison.Ordinal));
    }

    [Fact]
    public void Read_NamesTheEnvironmentWhereMinIsAboveMax()
    {
        var invalid = Assert.IsType<DeploymentFileResult.Invalid>(
            DeploymentFile.Read(Fixture("invalid", "min-above-max.yaml"))
        );

        Assert.Equal(
            ["/spec/environments/tt02/scaling/autoscaling: min is 4, which is more than max, 2."],
            invalid.Errors
        );
    }

    [Fact]
    public void Read_GivesTheRuntimeVersionTheFileSets()
    {
        var valid = Assert.IsType<DeploymentFileResult.Valid>(
            DeploymentFile.Read(Fixture("valid", "runtime-version.yaml"))
        );

        Assert.Equal(9, valid.File.DeclaredRuntimeVersion?.Number);
    }

    [Fact]
    public void Read_GivesNoRuntimeVersionWhenTheFileSetsNone()
    {
        var valid = Assert.IsType<DeploymentFileResult.Valid>(
            DeploymentFile.Read(Fixture("valid", "autoscaling.yaml"))
        );

        Assert.Null(valid.File.DeclaredRuntimeVersion);
    }

    [Theory]
    [InlineData("cpu: 1")]
    [InlineData("cpu: 0.5")]
    [InlineData("cpu: \"500m\"")]
    [InlineData("memory: 512Mi")]
    public void Read_AcceptsCpuAsANumberOrAQuantity(string request)
    {
        string yaml = $"apiVersion: altinn.studio/v1\nkind: App\nspec:\n  resources:\n    requests:\n      {request}\n";

        Assert.IsType<DeploymentFileResult.Valid>(DeploymentFile.Read(yaml));
    }

    [Theory]
    [InlineData("cpu: 0")]
    [InlineData("cpu: -1")]
    [InlineData("cpu: 500M")]
    [InlineData("memory: 0Mi")]
    [InlineData("memory: 1")]
    public void Read_RejectsAnythingElseForCpuAndMemory(string request)
    {
        string yaml = $"apiVersion: altinn.studio/v1\nkind: App\nspec:\n  resources:\n    requests:\n      {request}\n";

        Assert.IsType<DeploymentFileResult.Invalid>(DeploymentFile.Read(yaml));
    }

    [Fact]
    public void Read_TakesTheYaml12CoreSchemaRatherThanYaml11()
    {
        // YAML 1.1 reads yes as true. The file is YAML 1.2, as yq reads it.
        string yaml = "apiVersion: altinn.studio/v1\nkind: App\nspec:\n  secrets:\n    all: yes\n";

        Assert.IsType<DeploymentFileResult.Invalid>(DeploymentFile.Read(yaml));
    }

    private static TheoryData<string> Fixtures(string kind) =>
        [
            .. Directory
                .GetFiles(Path.Join(ContractFiles.Directory, "testdata", "app-yaml", kind), "*.yaml")
                .Select(path => Path.GetFileName(path))
                .Order(StringComparer.Ordinal),
        ];

    private static string Fixture(string kind, string name) =>
        File.ReadAllText(Path.Join(ContractFiles.Directory, "testdata", "app-yaml", kind, name));
}
