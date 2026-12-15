using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.UpgradeV2;

public sealed class AppResourcesParameterNamesTests
{
    private const string Id = "csharp.appResourcesParameterNames";
    private const string Path = "App/logic/Handler.cs";

    private static readonly Lazy<CSharpProject> _v8 = new(() =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                """
                namespace Altinn.App.Core.Internal.App;

                public interface IAppResources
                {
                    string GetModelJsonSchema(string modelId);
                    string? GetXsdSchema(string modelId);
                    string? GetPrefillJson(string dataModelName = "ServiceModel");
                }
                """
            )
        )
    );

    // Without the project the migration has only what the file says. With it, the compiler says what a name means.
    private static Task<UpgradeRun> Run(TestApp app, bool compiled)
    {
        var snapshot = UpgradeRun.Snapshot(app);
        return UpgradeRun.Of(
            compiled ? snapshot.Given(V8Project.Value, _v8.Value) : snapshot,
            new AppResourcesParameterNames()
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RenamesTheArgumentOfTheThreeMethodsAndLeavesTheRestOfTheCallAsWritten(bool compiled)
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Path,
                """
                using Altinn.App.Core.Internal.App;

                public class Handler
                {
                    private readonly IAppResources _resources;
                    private readonly Altinn.App.Core.Internal.App.IAppResources? _nullable;
                    public global::Altinn.App.Core.Internal.App.IAppResources? Property { get; init; }

                    public Handler(IAppResources resources) => _resources = resources;

                    public string? Run(IAppResources other)
                    {
                        var schema = _resources.GetModelJsonSchema(modelId: "model"); // the schema
                        var xsd = this._resources.GetXsdSchema( modelId : "model");
                        var prefill = other.GetPrefillJson(dataModelName: "model");
                        var sure = _nullable!.GetXsdSchema(modelId: "model");
                        return schema + xsd + prefill + sure + Property?.GetPrefillJson(dataModelName: "model");
                    }
                }
                """
            );

        var run = await Run(app, compiled);

        Assert.Equal(
            """
            using Altinn.App.Core.Internal.App;

            public class Handler
            {
                private readonly IAppResources _resources;
                private readonly Altinn.App.Core.Internal.App.IAppResources? _nullable;
                public global::Altinn.App.Core.Internal.App.IAppResources? Property { get; init; }

                public Handler(IAppResources resources) => _resources = resources;

                public string? Run(IAppResources other)
                {
                    var schema = _resources.GetModelJsonSchema(dataTypeId: "model"); // the schema
                    var xsd = this._resources.GetXsdSchema( dataTypeId : "model");
                    var prefill = other.GetPrefillJson(dataTypeId: "model");
                    var sure = _nullable!.GetXsdSchema(dataTypeId: "model");
                    return schema + xsd + prefill + sure + Property?.GetPrefillJson(dataTypeId: "model");
                }
            }
            """,
            run.Text(Path)
        );
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal(5, step.Findings.Count);
        Assert.All(step.Findings, finding => Assert.Equal("csharp.rewrite.renameDataTypeArguments", finding.Code));
        Assert.Equal(new Evidence(AppPath(Path), 13, "GetModelJsonSchema"), step.Findings[0].Evidence[0]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesArgumentsPassedByPositionAndMethodsOfOtherTypes(bool compiled)
    {
        const string code = """
            using Altinn.App.Core.Internal.App;

            public class Other
            {
                public string GetModelJsonSchema(string modelId) => modelId;
            }

            public class Handler(IAppResources resources, Other other)
            {
                public string? Run() =>
                    resources.GetModelJsonSchema("model")
                    + resources.GetPrefillJson()
                    + other.GetModelJsonSchema(modelId: "model");
            }
            """;

        var run = await Run(TestApp.Empty().WithFile(Path, code), compiled);

        Assert.Equal(code, run.Text(Path));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task WithTheProjectAReceiverIsKnownByItsTypeWhereverItIsDeclared()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/logic/Base.cs",
                """
                using Altinn.App.Core.Internal.App;

                public abstract class Base(IAppResources resources)
                {
                    protected IAppResources Resources { get; } = resources;
                    protected static IAppResources Find() => throw new System.NotSupportedException();
                }
                """
            )
            .WithFile(
                Path,
                """
                using Altinn.App.Core.Internal.App;

                public class Handler(IAppResources resources) : Base(resources)
                {
                    public string? Run() => Resources.GetXsdSchema(modelId: "a") + Find().GetXsdSchema(modelId: "b");
                }
                """
            );

        var syntax = await Run(app, compiled: false);
        var compiled = await Run(app, compiled: true);

        Assert.Contains("modelId: \"a\"", syntax.Text(Path), StringComparison.Ordinal);
        Assert.Contains(
            """Resources.GetXsdSchema(dataTypeId: "a") + Find().GetXsdSchema(dataTypeId: "b")""",
            compiled.Text(Path),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task WithTheProjectATypeOfTheAppWithTheSameNameIsLeft()
    {
        const string code = """
            namespace Mine;

            public interface IAppResources
            {
                string GetXsdSchema(string modelId);
            }

            public class Handler(IAppResources resources)
            {
                public string Run() => resources.GetXsdSchema(modelId: "model");
            }
            """;

        var run = await Run(TestApp.Empty().WithFile(Path, code), compiled: true);

        Assert.Equal(code, run.Text(Path));
    }

    private static Altinn.Studio.Common.Domain.App.AppPath AppPath(string path) =>
        Altinn.Studio.Common.Domain.App.AppPath.Parse(path);
}
