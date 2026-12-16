using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Studioctl.Tests.Upgrade;

internal static class ProcessHookScenarioApp
{
    public const string Metadata = "App/config/applicationmetadata.json";
    public const string Program = "App/Program.cs";
    public const string Hook = "App/logic/Hook.cs";
    public const string Process = "App/config/process/process.bpmn";
    public const string Neighbour = "namespace Hooks; public class Other {}";
    public const string Imports = """
        using System;
        using System.Linq;
        using System.Threading.Tasks;
        using System.Collections.Generic;
        using Altinn.App.Core.Features;
        using Altinn.App.Core.Internal.Data;
        using Altinn.App.Core.Internal.App;
        using Altinn.App.Core.Models;
        using Altinn.Platform.Storage.Interface.Models;
        namespace Hooks;

        """;

    public static string Services(string registrations) =>
        $$"""
            using Altinn.App.Core.Features;
            using Microsoft.Extensions.DependencyInjection;
            using Hooks;

            void Register(IServiceCollection services)
            {
                // Other services stay.
                services.AddTransient<Other>();
            {{registrations}}}
            """;

    public static TestApp App(string hook, string registrations, string metadata, string neighbour = Neighbour) =>
        TestApp
            .Empty()
            .WithFile(Hook, hook)
            .WithFile(Program, Services(registrations))
            .WithFile(Metadata, metadata)
            .WithFile("App/Other.cs", neighbour);

    public static Task<UpgradeRun> Run(TestApp app, IMigration migration) =>
        UpgradeRun.Of(UpgradeRun.Snapshot(app).WithAnalysis(V8Code.Analysis, _project.Value), migration);

    private static readonly Lazy<CSharpProject> _project = new(() =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                """
                using System;
                using System.Collections.Generic;
                using System.Threading.Tasks;
                using Altinn.Platform.Storage.Interface.Models;
                using Altinn.App.Core.Models;
                namespace Altinn.Platform.Storage.Interface.Models
                {
                    public class Instance
                    {
                        public string Id {get;} public string AppId {get;}
                        public Owner InstanceOwner {get;}
                        public List<DataElement> Data {get;}
                    }
                    public class Owner { public string PartyId {get;} public string OrganisationNumber {get;} }
                    public class DataElement { public string Id {get;} public string DataType {get;} public string InstanceGuid {get;} public bool Locked {get;set;} }
                    public class InstanceEvent {}
                }
                namespace Altinn.App.Core.Features
                {
                    public interface IProcessEnd { Task End(Instance instance,List<InstanceEvent> events); }
                    public interface IProcessTaskStart { Task Start(string taskId,Instance instance,Dictionary<string,string> prefill); }
                }
                namespace Altinn.App.Core.Models
                {
                    public class InstanceIdentifier
                    {
                        public InstanceIdentifier(Instance instance) {}
                        public InstanceIdentifier(string id) {}
                        public Guid InstanceGuid {get;}
                        public string GetInstanceId()=>null;
                    }
                    public class AppIdentifier { public string Org {get;} public string App {get;} }
                    public class ApplicationMetadata { public AppIdentifier AppIdentifier {get;} }
                }
                namespace Altinn.App.Core.Internal.App
                {
                    public interface IAppMetadata { Task<ApplicationMetadata> GetApplicationMetadata(); }
                }
                namespace Altinn.App.Core.Internal.Data
                {
                    public interface IDataClient
                    {
                        Task<bool> DeleteData(int instanceOwnerPartyId,Guid instanceGuid,Guid dataGuid,bool delay,object authenticationMethod=null);
                        Task<bool> DeleteData(string org,string app,int instanceOwnerPartyId,Guid instanceGuid,Guid dataGuid,bool delay,object authenticationMethod=null);
                        Task<DataElement> UnlockDataElement(InstanceIdentifier instanceIdentifier,Guid dataGuid,object authenticationMethod=null);
                        Task<DataElement> LockDataElement(InstanceIdentifier instanceIdentifier,Guid dataGuid);
                        Task<byte[]> GetDataBytes(int instanceOwnerPartyId,Guid instanceGuid,Guid dataGuid,object authenticationMethod=null);
                    }
                }
                """
            )
        )
    );

    public static void CompilesAfterRemoval(UpgradeRun run)
    {
        var project = TestProject.Referencing(
            ("Altinn.App.Core", "namespace Altinn.App.Core.Features { public interface IOther {} }")
        );
        var compilation = project
            .WithoutCode.WithOptions(project.WithoutCode.Options.WithOutputKind(OutputKind.ConsoleApplication))
            .AddSyntaxTrees(
                run.Result.Paths.Where(path => path.Value.EndsWith(".cs", StringComparison.Ordinal))
                    .Select(path =>
                        CSharpSyntaxTree.ParseText(
                            run.Text(path.Value),
                            cancellationToken: TestContext.Current.CancellationToken
                        )
                    )
            );
        Assert.Empty(
            compilation
                .GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(d => d.Severity == DiagnosticSeverity.Error)
        );
    }
}
