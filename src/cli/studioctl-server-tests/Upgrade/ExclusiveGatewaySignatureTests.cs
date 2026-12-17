using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

public sealed class ExclusiveGatewaySignatureTests
{
    private const string Id = "csharp.exclusiveGatewaySignature";
    private const string Path = "App/logic/Gateway.cs";

    // v8's interface, where the method with the accessor calls the one without it by default.
    private static readonly Lazy<CSharpProject> _v8 = new(() =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                """
                using System.Collections.Generic;
                using System.Threading.Tasks;

                namespace Altinn.Platform.Storage.Interface.Models
                {
                    public class Instance { }
                }

                namespace Altinn.App.Core.Internal.Process.Elements
                {
                    public class SequenceFlow
                    {
                        public string TargetRef { get; set; } = "";
                    }
                }

                namespace Altinn.App.Core.Models.Process
                {
                    public class ProcessGatewayInformation { }
                }

                namespace Altinn.App.Core.Features
                {
                    using Altinn.App.Core.Internal.Process.Elements;
                    using Altinn.App.Core.Models.Process;
                    using Altinn.Platform.Storage.Interface.Models;

                    public interface IInstanceDataAccessor { }

                    public interface IProcessExclusiveGateway
                    {
                        string GatewayId { get; }

                        Task<List<SequenceFlow>> FilterAsync(
                            List<SequenceFlow> outgoingFlows,
                            Instance instance,
                            IInstanceDataAccessor dataAccessor,
                            ProcessGatewayInformation processGatewayInformation
                        ) => FilterAsync(outgoingFlows, instance, processGatewayInformation);

                        Task<List<SequenceFlow>> FilterAsync(
                            List<SequenceFlow> outgoingFlows,
                            Instance instance,
                            ProcessGatewayInformation processGatewayInformation
                        );
                    }
                }
                """
            )
        )
    );

    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Altinn.App.Core.Features;
        using Altinn.App.Core.Internal.Process.Elements;
        using Altinn.App.Core.Models.Process;
        using Altinn.Platform.Storage.Interface.Models;

        """;

    private const string WithoutAccessor = """
        public class HasAuditorGateway : IProcessExclusiveGateway
        {
            public string GatewayId => "Gateway_HasAuditor";

            public async Task<List<SequenceFlow>> FilterAsync(
                List<SequenceFlow> outgoingFlows,
                Instance instance, // the instance about to move
                ProcessGatewayInformation processGatewayInformation
            )
            {
                await Task.CompletedTask;
                return outgoingFlows.FindAll(flow => flow.TargetRef == "EndEvent_1");
            }
        }
        """;

    private static Task<UpgradeRun> Run(TestApp app, bool compiled) =>
        UpgradeRun.Of(V8App.Snapshot(app, compiled, () => _v8.Value), new ExclusiveGatewaySignature());

    private static TestApp App(string code) => TestApp.Empty().WithFile(Path, Usings + code);

    // Without the project, the accessor is written with its namespace where the file writes no IInstanceDataAccessor
    // alone.
    private static string AccessorWritten(bool compiled) =>
        (compiled ? "" : "Altinn.App.Core.Features.") + "IInstanceDataAccessor";

    [Fact]
    public async Task AddsTheAccessorWhenALinkedPartialDeclarationListsTheInterface()
    {
        var project = _v8.Value.WithLinkedSource(
            Usings + "public partial class HasAuditorGateway : IProcessExclusiveGateway { }"
        );
        var app = App(
            WithoutAccessor.Replace(
                "class HasAuditorGateway : IProcessExclusiveGateway",
                "partial class HasAuditorGateway",
                StringComparison.Ordinal
            )
        );

        var run = await UpgradeRun.Of(V8App.Snapshot(app, true, () => project), new ExclusiveGatewaySignature());

        Assert.Contains("IInstanceDataAccessor dataAccessor,", run.Text(Path), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddsTheAccessorToTheMethodWithoutItAndKeepsTheLayout(bool compiled)
    {
        var run = await Run(App(WithoutAccessor), compiled);

        Assert.Equal(
            Usings
                + WithoutAccessor.Replace(
                    "        ProcessGatewayInformation processGatewayInformation\n",
                    $"        {AccessorWritten(compiled)} dataAccessor,\n        ProcessGatewayInformation processGatewayInformation\n",
                    StringComparison.Ordinal
                ),
            run.Text(Path)
        );
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("csharp.rewrite.gateway.addParameter", finding.Code);
        Assert.Equal(FindingKind.Changed, finding.Kind);
        Assert.Equal([new Evidence(AppPath.Parse(Path), 12, "HasAuditorGateway.FilterAsync")], finding.Evidence);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WritesTheAccessorByItsNameWhereTheCodeDoesNotImportItsNamespaceOnlyWithTheProject(bool compiled)
    {
        const string code = """
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Altinn.App.Core.Internal.Process.Elements;
            using Altinn.App.Core.Models.Process;
            using Altinn.Platform.Storage.Interface.Models;

            public class OneLineGateway : Altinn.App.Core.Features.IProcessExclusiveGateway
            {
                public string GatewayId => "Gateway_1";

                public Task<List<SequenceFlow>> FilterAsync(List<SequenceFlow> outgoingFlows, Instance instance, ProcessGatewayInformation processGatewayInformation) =>
                    Task.FromResult(outgoingFlows);
            }
            """;

        var run = await Run(TestApp.Empty().WithFile(Path, code), compiled);

        Assert.Contains(
            "(List<SequenceFlow> outgoingFlows, Instance instance, "
                + $"{AccessorWritten(compiled)} dataAccessor, "
                + "ProcessGatewayInformation processGatewayInformation) =>",
            run.Text(Path),
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddsTheAccessorToAnExplicitImplementation(bool compiled)
    {
        var run = await Run(
            App(
                """
                public class ExplicitGateway : IProcessExclusiveGateway
                {
                    public string GatewayId => "Gateway_1";

                    Task<List<SequenceFlow>> IProcessExclusiveGateway.FilterAsync(
                        List<SequenceFlow> outgoingFlows,
                        Instance instance,
                        ProcessGatewayInformation processGatewayInformation
                    ) => Task.FromResult(outgoingFlows);
                }
                """
            ),
            compiled
        );

        Assert.Contains(
            $"        Instance instance,\n        {AccessorWritten(compiled)} dataAccessor,\n",
            run.Text(Path),
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemovesAnExplicitImplementationBesideTheMethodWithTheAccessor(bool compiled)
    {
        var run = await Run(
            App(
                """
                public class RoutingGateway : IProcessExclusiveGateway
                {
                    public string GatewayId => "Gateway_Routing";

                    public Task<List<SequenceFlow>> FilterAsync(
                        List<SequenceFlow> outgoingFlows,
                        Instance instance,
                        IInstanceDataAccessor dataAccessor,
                        ProcessGatewayInformation processGatewayInformation
                    )
                    {
                        return Task.FromResult(outgoingFlows);
                    }

                    /// <summary>
                    /// Legacy method kept for backwards compatibility
                    /// </summary>
                    Task<List<SequenceFlow>> IProcessExclusiveGateway.FilterAsync(
                        List<SequenceFlow> outgoingFlows,
                        Instance instance,
                        ProcessGatewayInformation processGatewayInformation
                    )
                    {
                        throw new NotImplementedException();
                    }
                }
                """
            ),
            compiled
        );

        // The method goes with its doc comment, and no blank line is left.
        Assert.EndsWith(
            "        return Task.FromResult(outgoingFlows);\n    }\n}",
            run.Text(Path),
            StringComparison.Ordinal
        );
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("csharp.rewrite.gateway.removeOverload", finding.Code);
        Assert.Equal(FindingKind.Changed, finding.Kind);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemovesAnImplicitImplementationBesideTheMethodWithTheAccessorThatNothingCalls(bool compiled)
    {
        var run = await Run(
            App(
                """
                public class RoutingGateway : IProcessExclusiveGateway
                {
                    public string GatewayId => "Gateway_Routing";

                    public Task<List<SequenceFlow>> FilterAsync(List<SequenceFlow> outgoingFlows, Instance instance, IInstanceDataAccessor dataAccessor, ProcessGatewayInformation processGatewayInformation) =>
                        Task.FromResult(outgoingFlows);

                    public Task<List<SequenceFlow>> FilterAsync(List<SequenceFlow> outgoingFlows, Instance instance, ProcessGatewayInformation processGatewayInformation) =>
                        throw new NotImplementedException();
                }
                """
            ),
            compiled
        );

        Assert.DoesNotContain("NotImplementedException", run.Text(Path), StringComparison.Ordinal);
        Assert.Equal("csharp.rewrite.gateway.removeOverload", Assert.Single(run.Step(Id).Findings).Code);
    }

    [Fact]
    public async Task WithTheProjectKeepsAnImplicitImplementationThatTheAppCalls()
    {
        var app = App(
            """
            public class RoutingGateway : IProcessExclusiveGateway
            {
                public string GatewayId => "Gateway_Routing";

                public Task<List<SequenceFlow>> FilterAsync(List<SequenceFlow> outgoingFlows, Instance instance, IInstanceDataAccessor dataAccessor, ProcessGatewayInformation processGatewayInformation) =>
                    FilterAsync(outgoingFlows, instance, processGatewayInformation);

                public Task<List<SequenceFlow>> FilterAsync(List<SequenceFlow> outgoingFlows, Instance instance, ProcessGatewayInformation processGatewayInformation) =>
                    Task.FromResult(outgoingFlows);
            }
            """
        );

        var run = await Run(app, compiled: true);

        Assert.Equal(app.ReadText(Path), run.Text(Path));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("csharp.rewrite.gateway.keepOverload", finding.Code);
        Assert.Equal(FindingKind.Warning, finding.Kind);
        Assert.Equal(
            [
                new Evidence(AppPath.Parse(Path), 15, "RoutingGateway.FilterAsync"),
                new Evidence(AppPath.Parse(Path), 13, "RoutingGateway.FilterAsync"),
            ],
            finding.Evidence
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReportsTheCallsOfTheMethodThatGotTheAccessor(bool compiled)
    {
        const string caller = """
            public static class GatewayCheck
            {
                public static Task<List<SequenceFlow>> Run(HasAuditorGateway gateway, Instance instance) =>
                    gateway.FilterAsync(new List<SequenceFlow>(), instance, new ProcessGatewayInformation());
            }
            """;
        var app = App(WithoutAccessor).WithFile("App/logic/GatewayCheck.cs", Usings + caller);

        var run = await Run(app, compiled);

        Assert.Equal(Usings + caller, run.Text("App/logic/GatewayCheck.cs"));
        var call = Assert.Single(run.Step(Id).Findings, finding => finding.Kind == FindingKind.Manual);
        Assert.Equal("csharp.rewrite.gateway.addArgument", call.Code);
        Assert.Equal(
            new Evidence(AppPath.Parse("App/logic/GatewayCheck.cs"), 11, "HasAuditorGateway.FilterAsync"),
            call.Evidence[0]
        );
    }

    [Fact]
    public async Task WithTheProjectReportsACallThroughTheInterface()
    {
        var app = App(
            """
            public static class GatewayCheck
            {
                public static Task<List<SequenceFlow>> Run(IProcessExclusiveGateway gateway, Instance instance) =>
                    gateway.FilterAsync(new List<SequenceFlow>(), instance, new ProcessGatewayInformation());
            }
            """
        );

        var run = await Run(app, compiled: true);

        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("csharp.rewrite.gateway.removedCall", finding.Code);
        Assert.Equal(new Evidence(AppPath.Parse(Path), 11, "FilterAsync"), finding.Evidence[0]);
    }

    [Fact]
    public async Task WithTheProjectAnImplementationInABaseClassOfTheAppChangesOnce()
    {
        var app = App(
                """
                public abstract class GatewayBase : IProcessExclusiveGateway
                {
                    public abstract string GatewayId { get; }

                    public Task<List<SequenceFlow>> FilterAsync(List<SequenceFlow> outgoingFlows, Instance instance, ProcessGatewayInformation processGatewayInformation) =>
                        Task.FromResult(outgoingFlows.FindAll(flow => flow.TargetRef == Target));

                    protected abstract string Target { get; }
                }
                """
            )
            .WithFile(
                "App/logic/Gateways.cs",
                """
                public class FirstGateway : GatewayBase
                {
                    public override string GatewayId => "Gateway_1";
                    protected override string Target => "Task_1";
                }

                public class SecondGateway : GatewayBase
                {
                    public override string GatewayId => "Gateway_2";
                    protected override string Target => "Task_2";
                }
                """
            );

        var run = await Run(app, compiled: true);

        Assert.Contains(
            "Instance instance, IInstanceDataAccessor dataAccessor, ",
            run.Text(Path),
            StringComparison.Ordinal
        );
        Assert.Contains(
            "GatewayBase.FilterAsync",
            Assert.Single(run.Step(Id).Findings).Message,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesAMethodThatCanBeOverriddenToAPerson(bool compiled)
    {
        var app = App(
            """
            public class OpenGateway : IProcessExclusiveGateway
            {
                public string GatewayId => "Gateway_1";

                public virtual Task<List<SequenceFlow>> FilterAsync(List<SequenceFlow> outgoingFlows, Instance instance, ProcessGatewayInformation processGatewayInformation) =>
                    Task.FromResult(outgoingFlows);
            }
            """
        );

        var run = await Run(app, compiled);

        Assert.Equal(app.ReadText(Path), run.Text(Path));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("csharp.rewrite.gateway.overrides", finding.Code);
        Assert.Equal(FindingKind.Manual, finding.Kind);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesAMethodThatUsesTheNameToAPerson(bool compiled)
    {
        var app = App(
            """
            public class NamedGateway : IProcessExclusiveGateway
            {
                public string GatewayId => "Gateway_1";

                public Task<List<SequenceFlow>> FilterAsync(List<SequenceFlow> outgoingFlows, Instance instance, ProcessGatewayInformation processGatewayInformation)
                {
                    var dataAccessor = outgoingFlows;
                    return Task.FromResult(dataAccessor);
                }
            }
            """
        );

        var run = await Run(app, compiled);

        Assert.Equal(app.ReadText(Path), run.Text(Path));
        Assert.Equal("csharp.rewrite.gateway.nameConflict", Assert.Single(run.Step(Id).Findings).Code);
    }

    [Theory]
    [InlineData(
        "namespace MyApp { public interface IProcessExclusiveGateway { Task<List<SequenceFlow>> FilterAsync(List<SequenceFlow> outgoingFlows, Instance instance, ProcessGatewayInformation processGatewayInformation); } }\n",
        "MyApp"
    )]
    [InlineData("", "")]
    public async Task WithoutTheProjectLeavesAnInterfaceThatMayNotBeTheAppLibrarysToAPerson(
        string own,
        string @namespace
    )
    {
        // The second case lists the interface where the code does not import it, as when it is imported in the project file.
        var usings =
            @namespace.Length > 0
                ? Usings
                : Usings.Replace("using Altinn.App.Core.Features;\n", "", StringComparison.Ordinal);
        var code =
            usings
            + own
            + """
                public class OwnGateway : IProcessExclusiveGateway
                {
                    public Task<List<SequenceFlow>> FilterAsync(List<SequenceFlow> outgoingFlows, Instance instance, ProcessGatewayInformation processGatewayInformation) =>
                        Task.FromResult(outgoingFlows);
                }
                """;

        var run = await Run(TestApp.Empty().WithFile(Path, code), compiled: false);

        Assert.Equal(code, run.Text(Path));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("csharp.rewrite.gateway.ambiguous", finding.Code);
        Assert.Equal(FindingKind.Manual, finding.Kind);
    }

    [Fact]
    public async Task WithTheProjectLeavesTheAppsOwnInterfaceOfTheSameName()
    {
        var code =
            Usings
            + """
                namespace MyApp
                {
                    public interface IProcessExclusiveGateway
                    {
                        Task<List<SequenceFlow>> FilterAsync(List<SequenceFlow> outgoingFlows, Instance instance, ProcessGatewayInformation processGatewayInformation);
                    }

                    public class OwnGateway : IProcessExclusiveGateway
                    {
                        public Task<List<SequenceFlow>> FilterAsync(List<SequenceFlow> outgoingFlows, Instance instance, ProcessGatewayInformation processGatewayInformation) =>
                            Task.FromResult(outgoingFlows);
                    }
                }
                """;

        var run = await Run(TestApp.Empty().WithFile(Path, code), compiled: true);

        Assert.Equal(code, run.Text(Path));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesAGatewayWithOnlyTheMethodWithTheAccessor(bool compiled)
    {
        var app = App(
            """
            public class DoneGateway : IProcessExclusiveGateway
            {
                public string GatewayId => "Gateway_1";

                public Task<List<SequenceFlow>> FilterAsync(List<SequenceFlow> outgoingFlows, Instance instance, IInstanceDataAccessor dataAccessor, ProcessGatewayInformation processGatewayInformation) =>
                    Task.FromResult(outgoingFlows);
            }
            """
        );

        var run = await Run(app, compiled);

        Assert.Equal(app.ReadText(Path), run.Text(Path));
        Assert.Empty(run.Step(Id).Findings);
    }

    private static readonly Lazy<CSharpProject> _v9 = new(() =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                """
                using System.Collections.Generic;
                using System.Threading.Tasks;

                namespace Altinn.Platform.Storage.Interface.Models
                {
                    public class Instance { }
                }

                namespace Altinn.App.Core.Internal.Process.Elements
                {
                    public class SequenceFlow
                    {
                        public string TargetRef { get; set; } = "";
                    }
                }

                namespace Altinn.App.Core.Models.Process
                {
                    public class ProcessGatewayInformation { }
                }

                namespace Altinn.App.Core.Features
                {
                    using Altinn.App.Core.Internal.Process.Elements;
                    using Altinn.App.Core.Models.Process;
                    using Altinn.Platform.Storage.Interface.Models;

                    public interface IInstanceDataAccessor { }

                    public interface IProcessExclusiveGateway
                    {
                        string GatewayId { get; }

                        Task<List<SequenceFlow>> Filter(
                            List<SequenceFlow> outgoingFlows,
                            Instance instance,
                            IInstanceDataAccessor dataAccessor,
                            ProcessGatewayInformation processGatewayInformation
                        );
                    }
                }
                """
            )
        )
    );

    private static void AssertCompilesAgainstV9(UpgradeRun run) =>
        UpgradedApp.AssertCompiles(
            run,
            _v9.Value.WithoutCode,
            run.Result.Paths.Where(path => path.Value.EndsWith(".cs", StringComparison.Ordinal))
                .Select(path => path.Value)
        );

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RewrittenGatewaysCompileAgainstV9AfterAsyncSuffix(bool compiled)
    {
        var app = TestApp
            .Empty()
            .WithFile("App/logic/LegacyOnly.cs", Usings + WithoutAccessor)
            .WithFile(
                "App/logic/OneLine.cs",
                """
                using System.Collections.Generic;
                using System.Threading.Tasks;
                using Altinn.App.Core.Internal.Process.Elements;
                using Altinn.App.Core.Models.Process;
                using Altinn.Platform.Storage.Interface.Models;

                public class OneLineGateway : Altinn.App.Core.Features.IProcessExclusiveGateway
                {
                    public string GatewayId => "Gateway_1";

                    public Task<List<SequenceFlow>> FilterAsync(List<SequenceFlow> outgoingFlows, Instance instance, ProcessGatewayInformation processGatewayInformation) =>
                        Task.FromResult(outgoingFlows);
                }
                """
            )
            .WithFile(
                "App/logic/Explicit.cs",
                Usings
                    + """
                    public class ExplicitGateway : IProcessExclusiveGateway
                    {
                        public string GatewayId => "Gateway_2";

                        Task<List<SequenceFlow>> IProcessExclusiveGateway.FilterAsync(
                            List<SequenceFlow> outgoingFlows,
                            Instance instance,
                            ProcessGatewayInformation processGatewayInformation
                        ) => Task.FromResult(outgoingFlows);
                    }
                    """
            )
            .WithFile(
                "App/logic/ExplicitBesideCurrent.cs",
                Usings
                    + """
                    public class RoutingGateway : IProcessExclusiveGateway
                    {
                        public string GatewayId => "Gateway_3";

                        public Task<List<SequenceFlow>> FilterAsync(
                            List<SequenceFlow> outgoingFlows,
                            Instance instance,
                            IInstanceDataAccessor dataAccessor,
                            ProcessGatewayInformation processGatewayInformation
                        ) => Task.FromResult(outgoingFlows);

                        Task<List<SequenceFlow>> IProcessExclusiveGateway.FilterAsync(
                            List<SequenceFlow> outgoingFlows,
                            Instance instance,
                            ProcessGatewayInformation processGatewayInformation
                        ) => throw new NotImplementedException();
                    }
                    """
            )
            .WithFile(
                "App/logic/ImplicitBesideCurrent.cs",
                Usings
                    + """
                    public class ImplicitRoutingGateway : IProcessExclusiveGateway
                    {
                        public string GatewayId => "Gateway_4";

                        public Task<List<SequenceFlow>> FilterAsync(
                            List<SequenceFlow> outgoingFlows,
                            Instance instance,
                            IInstanceDataAccessor dataAccessor,
                            ProcessGatewayInformation processGatewayInformation
                        ) => Task.FromResult(outgoingFlows);

                        public Task<List<SequenceFlow>> FilterAsync(
                            List<SequenceFlow> outgoingFlows,
                            Instance instance,
                            ProcessGatewayInformation processGatewayInformation
                        ) => throw new NotImplementedException();
                    }
                    """
            );
        var run = await UpgradeRun.Of(
            V8App.Snapshot(app, compiled, () => _v8.Value),
            new ExclusiveGatewaySignature(),
            new AsyncSuffixApis()
        );

        AssertCompilesAgainstV9(run);
    }

    [Fact]
    public async Task WithTheProjectBaseClassGatewayCompilesAgainstV9AfterAsyncSuffix()
    {
        var app = App(
                """
                public abstract class GatewayBase : IProcessExclusiveGateway
                {
                    public abstract string GatewayId { get; }

                    public Task<List<SequenceFlow>> FilterAsync(List<SequenceFlow> outgoingFlows, Instance instance, ProcessGatewayInformation processGatewayInformation) =>
                        Task.FromResult(outgoingFlows.FindAll(flow => flow.TargetRef == Target));

                    protected abstract string Target { get; }
                }
                """
            )
            .WithFile(
                "App/logic/Gateways.cs",
                """
                public class FirstGateway : GatewayBase
                {
                    public override string GatewayId => "Gateway_1";
                    protected override string Target => "Task_1";
                }
                """
            );
        var run = await UpgradeRun.Of(
            UpgradeRun.Snapshot(app).WithAnalysis(V8Code.Analysis, _v8.Value),
            new ExclusiveGatewaySignature(),
            new AsyncSuffixApis()
        );

        AssertCompilesAgainstV9(run);
    }
}
