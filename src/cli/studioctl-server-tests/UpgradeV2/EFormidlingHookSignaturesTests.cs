using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Studioctl.Tests.UpgradeV2;

public sealed class EFormidlingHookSignaturesTests
{
    private const string Id = "csharp.eFormidlingHookSignatures";
    private const string Path = "App/logic/EFormidling.cs";
    private const string Accessor = "IInstanceDataAccessor";

    // The eFormidling hooks as v8 and v9 declare them. Instance and Receiver are in other packages, which does not
    // matter to the migration.
    private static string Library(bool v9)
    {
        string metadata = v9 ? "IInstanceDataAccessor dataAccessor" : "Instance instance";
        string receivers = v9
            ? "Task<List<Receiver>> GetEFormidlingReceivers(IInstanceDataAccessor dataAccessor, string? receiverFromConfig);"
            : """
                Task<List<Receiver>> GetEFormidlingReceivers(Instance instance);

                Task<List<Receiver>> GetEFormidlingReceivers(Instance instance, string? receiverFromConfig) =>
                    GetEFormidlingReceivers(instance);
                """;
        return $$"""
            #nullable enable
            using System.Collections.Generic;
            using System.IO;
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.Common.EFormidlingClient.Models.SBD;
            using Altinn.Platform.Storage.Interface.Models;

            namespace Altinn.Platform.Storage.Interface.Models
            {
                public class Instance
                {
                    public string Id { get; set; } = "";
                }
            }

            namespace Altinn.App.Core.Features
            {
                public interface IInstanceDataAccessor
                {
                    Instance Instance { get; }
                }
            }

            namespace Altinn.Common.EFormidlingClient.Models.SBD
            {
                public class Receiver { }
            }

            namespace Altinn.App.Core.EFormidling.Interface
            {
                public interface IEFormidlingMetadata
                {
                    Task<(string MetadataFilename, Stream Metadata)> GenerateEFormidlingMetadata({{metadata}});
                }

                public interface IEFormidlingReceivers
                {
                    {{receivers}}
                }
            }
            """;
    }

    private static readonly Lazy<CSharpProject> _v8 = new(() =>
        TestProject.Referencing(("Altinn.App.Core", Library(v9: false)))
    );

    private static readonly Lazy<CSharpProject> _v9 = new(() =>
        TestProject.Referencing(("Altinn.App.Core", Library(v9: true)))
    );

    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.IO;
        using System.Threading.Tasks;
        using Altinn.App.Core.EFormidling.Interface;
        using Altinn.Common.EFormidlingClient.Models.SBD;
        using Altinn.Platform.Storage.Interface.Models;

        """;

    private const string Metadata = """
        public class EFormidlingMetadata : IEFormidlingMetadata
        {
            public async Task<(string MetadataFilename, Stream Metadata)> GenerateEFormidlingMetadata(Instance instance)
            {
                // The arkivmelding names the instance
                Stream stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(instance.Id));
                return await Task.FromResult(("arkivmelding.xml", stream));
            }
        }
        """;

    private const string Receivers = """
        public class EFormidlingReceivers : IEFormidlingReceivers
        {
            public async Task<List<Receiver>> GetEFormidlingReceivers(Instance instance)
            {
                await Task.CompletedTask;
                return instance.Id.Length > 0 ? [new Receiver()] : [];
            }
        }
        """;

    private static Task<UpgradeRun> Run(TestApp app, bool compiled, CSharpProject? project = null)
    {
        var snapshot = UpgradeRun.Snapshot(app);
        return UpgradeRun.Of(
            compiled ? snapshot.Given(V8Project.Value, project ?? _v8.Value) : snapshot,
            new EFormidlingHookSignatures()
        );
    }

    private static Task<UpgradeRun> Run(string code, bool compiled) =>
        Run(TestApp.Empty().WithFile(Path, code), compiled);

    private static void CompilesAgainstV9(UpgradeRun run, params string[] paths)
    {
        var compilation = UpgradedApp.Compile(
            _v9.Value.WithoutCode,
            paths.Select(path =>
                CSharpSyntaxTree.ParseText(
                    run.Text(path),
                    CSharpDocument.WithoutProject,
                    path,
                    cancellationToken: TestContext.Current.CancellationToken
                )
            )
        );
        var errors = compilation
            .GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivesBothHooksTheV9ParametersAndReadsTheInstanceAsBefore(bool compiled)
    {
        var app = TestApp
            .Empty()
            .WithFile("App/logic/Metadata.cs", Usings + Metadata)
            .WithFile("App/logic/Receivers.cs", Usings + Receivers);

        var run = await Run(app, compiled);

        Assert.Equal(
            Usings
                + $$"""
                public class EFormidlingMetadata : IEFormidlingMetadata
                {
                    public async Task<(string MetadataFilename, Stream Metadata)> GenerateEFormidlingMetadata({{Accessor}} dataAccessor)
                    {
                        var instance = dataAccessor.Instance;
                        // The arkivmelding names the instance
                        Stream stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(instance.Id));
                        return await Task.FromResult(("arkivmelding.xml", stream));
                    }
                }
                """,
            run.Text("App/logic/Metadata.cs")
        );
        Assert.Equal(
            Usings
                + $$"""
                public class EFormidlingReceivers : IEFormidlingReceivers
                {
                    public async Task<List<Receiver>> GetEFormidlingReceivers({{Accessor}} dataAccessor, string receiverFromConfig)
                    {
                        var instance = dataAccessor.Instance;
                        await Task.CompletedTask;
                        return instance.Id.Length > 0 ? [new Receiver()] : [];
                    }
                }
                """,
            run.Text("App/logic/Receivers.cs")
        );
        CompilesAgainstV9(run, "App/logic/Metadata.cs", "App/logic/Receivers.cs");
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal(
            ["csharp.rewrite.hook.useAccessor", "csharp.rewrite.hook.addReceiver"],
            step.Findings.OrderBy(finding => finding.Evidence[0].Path.Value).Select(finding => finding.Code)
        );
        Assert.Contains(
            new Evidence(AppPath("App/logic/Metadata.cs"), 10, "EFormidlingMetadata.GenerateEFormidlingMetadata"),
            step.Findings.SelectMany(finding => finding.Evidence)
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OfBothReceiversMethodsMigratesTheOneWithTheReceiverAndTellsOfTheOther(bool compiled)
    {
        var run = await Run(
            Usings
                + """
                public class EFormidlingReceivers : IEFormidlingReceivers
                {
                    public Task<List<Receiver>> GetEFormidlingReceivers(Instance instance) =>
                        Task.FromResult(new List<Receiver> { new() });

                    public Task<List<Receiver>> GetEFormidlingReceivers(Instance instance, string? receiverFromConfig) =>
                        GetEFormidlingReceivers(instance);
                }
                """,
            compiled
        );

        Assert.Equal(
            Usings
                + $$"""
                public class EFormidlingReceivers : IEFormidlingReceivers
                {
                    public Task<List<Receiver>> GetEFormidlingReceivers(Instance instance) =>
                        Task.FromResult(new List<Receiver> { new() });

                    public Task<List<Receiver>> GetEFormidlingReceivers({{Accessor}} dataAccessor, string? receiverFromConfig)
                    {
                        var instance = dataAccessor.Instance;
                        return GetEFormidlingReceivers(instance);
                    }
                }
                """,
            run.Text(Path)
        );
        var step = run.Step(Id);
        Assert.Equal(
            ["csharp.rewrite.hook.unusedOverload", "csharp.rewrite.hook.useAccessor"],
            step.Findings.Select(finding => finding.Code).Order()
        );
        Assert.Equal(10, step.Findings.Single(finding => finding.Kind == FindingKind.Warning).Evidence[0].Line);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MakesAnExpressionBodyABlockOnlyWhereItUsesTheInstance(bool compiled)
    {
        var run = await Run(
            Usings
                + """
                public class ThrowingMetadata : IEFormidlingMetadata
                {
                    public Task<(string MetadataFilename, Stream Metadata)> GenerateEFormidlingMetadata(Instance instance) => throw new NotSupportedException(instance.Id); // Not shipped
                }

                public class UnusedReceivers : IEFormidlingReceivers
                {
                    public Task<List<Receiver>> GetEFormidlingReceivers(Instance instance) => throw new NotImplementedException();
                }
                """,
            compiled
        );

        Assert.Equal(
            Usings
                + $$"""
                public class ThrowingMetadata : IEFormidlingMetadata
                {
                    public Task<(string MetadataFilename, Stream Metadata)> GenerateEFormidlingMetadata({{Accessor}} dataAccessor)
                    {
                        var instance = dataAccessor.Instance;
                        throw new NotSupportedException(instance.Id);
                    } // Not shipped
                }

                public class UnusedReceivers : IEFormidlingReceivers
                {
                    public Task<List<Receiver>> GetEFormidlingReceivers({{Accessor}} dataAccessor, string receiverFromConfig) => throw new NotImplementedException();
                }
                """,
            run.Text(Path)
        );
        CompilesAgainstV9(run, Path);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MigratesExplicitImplementations(bool compiled)
    {
        var run = await Run(
            Usings
                + """
                public class ExplicitHooks : IEFormidlingMetadata, IEFormidlingReceivers
                {
                    Task<(string MetadataFilename, Stream Metadata)> IEFormidlingMetadata.GenerateEFormidlingMetadata(Instance instance) =>
                        Task.FromResult(("arkivmelding.xml", (Stream)new MemoryStream()));

                    Task<List<Receiver>> IEFormidlingReceivers.GetEFormidlingReceivers(Instance instance) =>
                        Task.FromResult(new List<Receiver>());
                }
                """,
            compiled
        );

        Assert.Contains(
            $"IEFormidlingMetadata.GenerateEFormidlingMetadata({Accessor} dataAccessor) =>",
            run.Text(Path),
            StringComparison.Ordinal
        );
        Assert.Contains(
            $"IEFormidlingReceivers.GetEFormidlingReceivers({Accessor} dataAccessor, string receiverFromConfig) =>",
            run.Text(Path),
            StringComparison.Ordinal
        );
        Assert.Equal(2, run.Step(Id).Findings.Count);
        CompilesAgainstV9(run, Path);
    }

    [Fact]
    public async Task WithTheProjectMigratesAGenericBaseOnceAndTellsOfCallsThroughASubclass()
    {
        var run = await Run(
            Usings
                + """
                public class MetadataBase<T> : IEFormidlingMetadata
                {
                    public Task<(string MetadataFilename, Stream Metadata)> GenerateEFormidlingMetadata(Instance instance) =>
                        Task.FromResult((typeof(T).Name, (Stream)new MemoryStream()));
                }

                public class FirstMetadata : MetadataBase<int> { }

                public class SecondMetadata : MetadataBase<string> { }

                public class Preview
                {
                    public Task<(string MetadataFilename, Stream Metadata)> Direct(Instance instance) =>
                        new FirstMetadata().GenerateEFormidlingMetadata(instance);
                }
                """,
            compiled: true
        );

        Assert.Contains(
            $"GenerateEFormidlingMetadata({Accessor} dataAccessor) =>",
            run.Text(Path),
            StringComparison.Ordinal
        );
        var findings = run.Step(Id).Findings;
        Assert.Single(findings, finding => finding.Code == "csharp.rewrite.hook.useAccessor");
        var call = Assert.Single(findings, finding => finding.Code == "csharp.rewrite.hook.call");
        Assert.Equal(21, call.Evidence[0].Line);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesMethodsOfTheNameOutsideTheInterfaces(bool compiled)
    {
        string code =
            Usings
            + """
                public class NotAHook
                {
                    public Task<List<Receiver>> GetEFormidlingReceivers(Instance instance) => Task.FromResult(new List<Receiver>());
                }
                """;

        var run = await Run(code, compiled);

        Assert.Equal(code, run.Text(Path));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesHooksWithTheV9Parameters(bool compiled)
    {
        // Code that has them does not compile against v8, which is what the upgrade sees when it runs again.
        string code =
            Usings
            + """
                using Altinn.App.Core.Features;

                public class EFormidlingReceivers : IEFormidlingReceivers
                {
                    public Task<List<Receiver>> GetEFormidlingReceivers(IInstanceDataAccessor dataAccessor, string? receiverFromConfig) =>
                        Task.FromResult(new List<Receiver>());
                }
                """;

        var run = await Run(code, compiled);

        Assert.Equal(code, run.Text(Path));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesWhatItCannotChangeAloneToAPerson(bool compiled)
    {
        string code =
            Usings
            + """
                public class EFormidlingMetadata : IEFormidlingMetadata
                {
                    public virtual Task<(string MetadataFilename, Stream Metadata)> GenerateEFormidlingMetadata(Instance instance) =>
                        Task.FromResult(("arkivmelding.xml", (Stream)new MemoryStream()));
                }

                public class EFormidlingReceivers : IEFormidlingReceivers
                {
                    public Task<List<Receiver>> GetEFormidlingReceivers(Instance instance)
                    {
                        var dataAccessor = instance.Id;
                        return Task.FromResult(new List<Receiver>());
                    }
                }
                """;

        var run = await Run(code, compiled);

        Assert.Equal(code, run.Text(Path));
        var findings = run.Step(Id).Findings;
        Assert.All(findings, finding => Assert.Equal(FindingKind.Manual, finding.Kind));
        Assert.Equal(
            ["csharp.rewrite.hook.nameConflict", "csharp.rewrite.hook.overrides"],
            findings.Select(finding => finding.Code).Order()
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TellsOfCallsThatGiveAHookTheInstance(bool compiled)
    {
        var app = TestApp
            .Empty()
            .WithFile("App/logic/Metadata.cs", Usings + Metadata)
            .WithFile(
                "App/logic/Preview.cs",
                Usings
                    + """
                    public class Preview
                    {
                        public Task<(string MetadataFilename, Stream Metadata)> Direct(Instance instance) =>
                            new EFormidlingMetadata().GenerateEFormidlingMetadata(instance);

                        public Task<(string MetadataFilename, Stream Metadata)> ThroughTheInterface(IEFormidlingMetadata metadata, Instance instance) =>
                            metadata.GenerateEFormidlingMetadata(instance);

                        public string Name => nameof(EFormidlingMetadata.GenerateEFormidlingMetadata);
                    }
                    """
            );

        var run = await Run(app, compiled);

        Assert.Equal(
            [11, 14],
            run.Step(Id)
                .Findings.Where(finding => finding.Code == "csharp.rewrite.hook.call")
                .Select(finding => finding.Evidence[0].Line)
                .Order()
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesAnInterfaceOfTheAppWithTheName(bool compiled)
    {
        string code = """
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Altinn.App.Core.EFormidling.Interface;
            using Altinn.Platform.Storage.Interface.Models;

            namespace Mine;

            public interface IEFormidlingReceivers
            {
                Task<List<string>> GetEFormidlingReceivers(Instance instance);
            }

            public class OwnReceivers : IEFormidlingReceivers
            {
                public Task<List<string>> GetEFormidlingReceivers(Instance instance) => Task.FromResult(new List<string>());
            }
            """;

        var run = await Run(code, compiled);

        Assert.Equal(code, run.Text(Path));
        // Without the project the name may still be the library's, so a person is told.
        Assert.Equal(
            compiled ? [] : ["csharp.rewrite.hook.ambiguous"],
            run.Step(Id).Findings.Select(finding => finding.Code)
        );
    }

    [Fact]
    public async Task WithoutTheProjectTellsOfAnInterfaceTheFileDoesNotImport()
    {
        // A global using in the project file is not seen without the project.
        string code = """
            using System.Collections.Generic;
            using System.Threading.Tasks;

            public class EFormidlingReceivers : IEFormidlingReceivers
            {
                public Task<List<Receiver>> GetEFormidlingReceivers(Instance instance) => Task.FromResult(new List<Receiver>());
            }
            """;

        var run = await Run(code, compiled: false);

        Assert.Equal(code, run.Text(Path));
        Assert.Equal("csharp.rewrite.hook.ambiguous", Assert.Single(run.Step(Id).Findings).Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NamesTheDataAccessorWithoutItsNamespaceWhereTheFileImportsIt(bool compiled)
    {
        var run = await Run(Usings + "using Altinn.App.Core.Features;\n\n" + Metadata, compiled);

        Assert.Contains(
            "GenerateEFormidlingMetadata(IInstanceDataAccessor dataAccessor)",
            run.Text(Path),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task KeepsTheLineEndingsOfTheFile()
    {
        var run = await Run((Usings + Metadata).ReplaceLineEndings("\r\n"), compiled: true);

        string text = run.Text(Path);
        Assert.Contains(
            "{\r\n        var instance = dataAccessor.Instance;\r\n        // The arkivmelding",
            text,
            StringComparison.Ordinal
        );
        Assert.DoesNotMatch("[^\r]\n", text);
    }

    [Fact]
    public async Task WithTheProjectAnnotatesTheReceiverWhereTheProjectEnablesAnnotations()
    {
        var project = new CSharpProject(
            _v8.Value.ParseOptions,
            _v8.Value.WithoutCode.WithOptions(
                _v8.Value.WithoutCode.Options.WithNullableContextOptions(NullableContextOptions.Enable)
            )
        );

        var run = await Run(TestApp.Empty().WithFile(Path, Usings + Receivers), compiled: true, project);

        Assert.Contains(
            $"GetEFormidlingReceivers({Accessor} dataAccessor, string? receiverFromConfig)",
            run.Text(Path),
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ANullableDirectiveOfTheFileSaysWhetherTheReceiverIsAnnotated(bool compiled)
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/logic/Enabled.cs",
                "#nullable enable\n"
                    + Usings
                    + Receivers.Replace("EFormidlingReceivers :", "Enabled :", StringComparison.Ordinal)
            )
            .WithFile(
                "App/logic/Disabled.cs",
                "#nullable disable\n"
                    + Usings
                    + Receivers.Replace("EFormidlingReceivers :", "Disabled :", StringComparison.Ordinal)
            );

        var run = await Run(app, compiled);

        Assert.Contains("string? receiverFromConfig", run.Text("App/logic/Enabled.cs"), StringComparison.Ordinal);
        Assert.Contains("string receiverFromConfig", run.Text("App/logic/Disabled.cs"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BothReceiversOverloadsRerunWithoutTheProjectLeavesTheMigratedOverloadAlone(bool compiled)
    {
        var first = await Run(
            Usings
                + """
                public class EFormidlingReceivers : IEFormidlingReceivers
                {
                    public Task<List<Receiver>> GetEFormidlingReceivers(Instance instance) =>
                        Task.FromResult(new List<Receiver> { new() });

                    public Task<List<Receiver>> GetEFormidlingReceivers(Instance instance, string? receiverFromConfig) =>
                        GetEFormidlingReceivers(instance);
                }
                """,
            compiled
        );
        var afterFirst = first.Text(Path);

        var rerun = await UpgradeRun.Of(first.Result.Given(V8Project.Value, null), new EFormidlingHookSignatures());

        Assert.Equal(afterFirst, rerun.Text(Path));
        var finding = Assert.Single(rerun.Step(Id).Findings);
        Assert.Equal(("csharp.rewrite.hook.unusedOverload", FindingKind.Warning), (finding.Code, finding.Kind));
        Assert.Equal(10, finding.Evidence[0].Line);
        CompilesAgainstV9(rerun, Path);
    }

    [Theory]
    [InlineData(true, "bool test", "false")]
    [InlineData(false, "bool test", "false")]
    [InlineData(true, "string tag", "\"default\"")]
    [InlineData(false, "string tag", "\"default\"")]
    public async Task DoesNotMistakeAPrivateTwoParameterHelperForTheOtherReceiversOverload(
        bool compiled,
        string secondParameter,
        string secondArgument
    )
    {
        var run = await Run(
            Usings
                + $$"""
                public class EFormidlingReceivers : IEFormidlingReceivers
                {
                    public Task<List<Receiver>> GetEFormidlingReceivers(Instance instance) =>
                        GetEFormidlingReceivers(instance, {{secondArgument}});

                    private Task<List<Receiver>> GetEFormidlingReceivers(Instance instance, {{secondParameter}}) =>
                        Task.FromResult(new List<Receiver>());
                }
                """,
            compiled
        );

        Assert.Equal(
            Usings
                + $$"""
                public class EFormidlingReceivers : IEFormidlingReceivers
                {
                    public Task<List<Receiver>> GetEFormidlingReceivers({{Accessor}} dataAccessor, string receiverFromConfig)
                    {
                        var instance = dataAccessor.Instance;
                        return GetEFormidlingReceivers(instance, {{secondArgument}});
                    }

                    private Task<List<Receiver>> GetEFormidlingReceivers(Instance instance, {{secondParameter}}) =>
                        Task.FromResult(new List<Receiver>());
                }
                """,
            run.Text(Path)
        );
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("csharp.rewrite.hook.addReceiver", finding.Code);
        CompilesAgainstV9(run, Path);
    }

    private static Altinn.Studio.Common.Domain.App.AppPath AppPath(string path) =>
        Altinn.Studio.Common.Domain.App.AppPath.Parse(path);
}
