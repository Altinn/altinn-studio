using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Microsoft.CodeAnalysis;

namespace Studioctl.Tests.Upgrade.v8Tov9;

/// <summary>
/// Covers the semantic detection paths (see <see cref="CSharpSemanticQueries"/>): each case is either
/// a false positive the syntax heuristics cannot avoid, or a false negative they cannot catch, with
/// the contrasting syntax-only behavior asserted alongside where it demonstrates the difference.
/// </summary>
public sealed class SemanticDetectionTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private string AppFolder => Path.Combine(_app.Root, "App");

    private CSharpSourceScanner SyntaxScanner() => new(AppFolder);

    private static readonly Lazy<MetadataReference> _coreStub = new(static () =>
        SemanticScannerFactory.EmitStubAssembly(
            "Altinn.App.Core",
            """
            namespace Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks
            {
                public sealed class ServiceTaskErrorHandling { }

                public class ServiceTaskResult
                {
                    public static ServiceTaskResult Failed(ServiceTaskErrorHandling handling) => new();
                    public static ServiceTaskResult FailedAbortProcessNext() => new();
                }
            }

            namespace Altinn.App.Core.EFormidling.Interface
            {
                public interface IEFormidlingService
                {
                    void SendEFormidlingShipment(Altinn.App.Core.Models.Instance instance);
                    void SendEFormidlingShipment(Altinn.App.Core.Models.Instance instance, string configuration);
                }
            }

            namespace Altinn.App.Core.Models
            {
                public class Instance { }

                public class PayloadHolder
                {
                    public byte[] Payload => System.Array.Empty<byte>();
                    public System.ReadOnlyMemory<byte> Memory => default;
                }
            }

            namespace Altinn.App.Core.Features.Correspondence.Builder
            {
                public class CorrespondenceBuilder
                {
                    public CorrespondenceBuilder WithData(System.ReadOnlyMemory<byte> data) => this;
                    public CorrespondenceBuilder WithData(System.IO.Stream data) => this;
                    public CorrespondenceBuilder WithResourceId(string id) => this;
                    public CorrespondenceBuilder WithSender(string sender) => this;
                    public CorrespondenceBuilder WithSendersReference(string reference) => this;
                }
            }

            namespace Altinn.App.Core.Internal.App
            {
                public interface IAppEvents { }

                public interface IAppResources
                {
                    object GetApplication();
                    object GetApplicationXACMLPolicy();
                    object GetApplicationBPMNProcess();
                    byte[] GetText(string org, string app, string textResource);
                    string? GetCalculationConfiguration(string dataTypeId);
                }

                public sealed class AppMetadata : IAppMetadata
                {
                    public System.Threading.Tasks.Task<object> GetApplicationMetadata() => System.Threading.Tasks.Task.FromResult(new object());
                    public System.Threading.Tasks.Task<string> GetApplicationXACMLPolicy() => System.Threading.Tasks.Task.FromResult("");
                    public System.Threading.Tasks.Task<string> GetApplicationBPMNProcess() => System.Threading.Tasks.Task.FromResult("");
                }

                public class AppResourcesSI : IAppResources
                {
                    public object GetApplication() => new();
                    public object GetApplicationXACMLPolicy() => new();
                    public object GetApplicationBPMNProcess() => new();
                    public byte[] GetText(string org, string app, string textResource) => [];
                    public string? GetCalculationConfiguration(string dataTypeId) => null;
                }

                public interface IAppMetadata
                {
                    System.Threading.Tasks.Task<object> GetApplicationMetadata();
                    System.Threading.Tasks.Task<string> GetApplicationXACMLPolicy();
                    System.Threading.Tasks.Task<string> GetApplicationBPMNProcess();
                }
            }

            namespace Altinn.App.Core.Implementation
            {
                public class DefaultAppEvents : Altinn.App.Core.Internal.App.IAppEvents { }
            }

            namespace Altinn.App.Core.Internal.Data
            {
                public interface IDataClient
                {
                    System.Threading.Tasks.Task<object> UpdateBinaryData(
                        string org,
                        string app,
                        int instanceOwnerPartyId,
                        System.Guid instanceGuid,
                        System.Guid dataGuid,
                        Microsoft.AspNetCore.Http.HttpRequest request
                    );

                    System.Threading.Tasks.Task<object> UpdateBinaryData(
                        Altinn.App.Core.Models.InstanceIdentifier instanceIdentifier,
                        string? contentType,
                        string? filename,
                        System.Guid dataGuid,
                        System.IO.Stream stream
                    );
                }
            }

            namespace Altinn.App.Core.Models
            {
                public sealed class InstanceIdentifier
                {
                    public InstanceIdentifier(int instanceOwnerPartyId, System.Guid instanceGuid) { }
                }
            }

            """
        )
    );

    private CSharpSourceScanner SemanticScanner() => SemanticScannerFactory.CreateScanner(AppFolder, _coreStub.Value);

    // --- ServiceTaskResultApiDetector ------------------------------------------------------------

    [Fact]
    public void ServiceTaskResult_AliasedFailedCall_OnlySemanticCatchesIt()
    {
        _app.Write(
            "logic/Tasks.cs",
            """
            using STR = Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks.ServiceTaskResult;
            using Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks;

            public class Tasks
            {
                public object Run() => STR.Failed(new ServiceTaskErrorHandling());
            }
            """
        );

        var syntax = new ServiceTaskResultApiDetector(SyntaxScanner()).Detect();
        var semantic = new ServiceTaskResultApiDetector(SemanticScanner()).Detect();

        // Syntax sees the ServiceTaskErrorHandling type reference but not the aliased Failed call;
        // semantic reports both. Location lines have the shape `path:line: Symbol`.
        Assert.Contains(syntax.Warnings, static w => w.Contains("Tasks.cs:6: ServiceTaskErrorHandling"));
        Assert.DoesNotContain(syntax.Warnings, static w => w.Contains(": Failed"));
        Assert.Contains(semantic.Warnings, static w => w.Contains("Tasks.cs:6: Failed"));
        Assert.NotEmpty(semantic.Todos);
    }

    [Fact]
    public void ServiceTaskResult_AppsOwnTypeOfTheSameName_OnlySyntaxFlagsIt()
    {
        _app.Write(
            "logic/MyErrors.cs",
            """
            namespace MyApp
            {
                public class ServiceTaskErrorHandling { }

                public class Uses
                {
                    public ServiceTaskErrorHandling Make() => new();
                }
            }
            """
        );

        var syntax = new ServiceTaskResultApiDetector(SyntaxScanner()).Detect();
        var semantic = new ServiceTaskResultApiDetector(SemanticScanner()).Detect();

        Assert.NotEmpty(syntax.Todos);
        Assert.Empty(semantic.Todos);
        Assert.Empty(semantic.Warnings);
    }

    // --- LegacyEFormidlingCodeDetector -----------------------------------------------------------

    [Fact]
    public void EFormidling_CallsToEitherInstanceOverload_AreReported()
    {
        _app.Write(
            "logic/Shipments.cs",
            """
            using Altinn.App.Core.EFormidling.Interface;
            using Altinn.App.Core.Models;

            public class Shipments
            {
                public void Send(IEFormidlingService service, Instance instance)
                {
                    service.SendEFormidlingShipment(instance);
                    service.SendEFormidlingShipment(instance, "config");
                }
            }
            """
        );

        var semantic = new LegacyEFormidlingCodeDetector(SemanticScanner()).Detect();

        // v9 removed both overloads that take an instance: its method takes the data accessor first.
        var callLines = semantic.Warnings.Where(static w => w.Contains("Shipments.cs:")).ToList();
        Assert.Equal(2, callLines.Count);
        Assert.Contains(callLines, static w => w.Contains("Shipments.cs:8: SendEFormidlingShipment"));
        Assert.Contains(callLines, static w => w.Contains("Shipments.cs:9: SendEFormidlingShipment"));
    }

    [Fact]
    public void EFormidling_AppsOwnOneArgMethodOfTheSameName_OnlySyntaxFlagsIt()
    {
        _app.Write(
            "logic/Exporter.cs",
            """
            public class Exporter
            {
                public void Run() => SendEFormidlingShipment("payload");

                private void SendEFormidlingShipment(string payload) { }
            }
            """
        );

        var syntax = new LegacyEFormidlingCodeDetector(SyntaxScanner()).Detect();
        var semantic = new LegacyEFormidlingCodeDetector(SemanticScanner()).Detect();

        // Syntax flags both the call and the declaration; semantic keeps only the declaration match
        // (an app method whose shape mirrors the removed interface overload), never the call, which
        // binds to the app's own method.
        Assert.Contains(syntax.Warnings, static w => w.Contains("Exporter.cs:3"));
        Assert.DoesNotContain(semantic.Warnings, static w => w.Contains("Exporter.cs:3"));
    }

    // --- CorrespondenceApiMigration.WithData -----------------------------------------------------

    [Fact]
    public async Task WithData_ByteArgumentDeclaredInTheSdk_OnlySemanticCompletesTheRewrite()
    {
        var path = _app.Write(
            "logic/Sender.cs",
            """
            using Altinn.App.Core.Features.Correspondence.Builder;
            using Altinn.App.Core.Models;

            public class Sender
            {
                public void Send(CorrespondenceBuilder builder, PayloadHolder holder)
                {
                    builder.WithData(holder.Payload);
                }
            }
            """
        );

        // Syntax cannot type `holder.Payload` (its declaration lives in the SDK, not the app) and
        // reports it for the developer to finish.
        var syntax = SyntaxScanner().ApplyCorrespondence();
        Assert.NotEmpty(syntax.Todos);
        Assert.DoesNotContain("MemoryStream", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));

        // Overload resolution proves it a byte array, so the rewrite completes.
        var semantic = SemanticScanner().ApplyCorrespondence();
        Assert.Empty(semantic.Todos);
        Assert.Contains(
            "WithData(new MemoryStream(holder.Payload))",
            await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    public async Task WithData_GenuineReadOnlyMemory_IsReportedNotWrapped()
    {
        var path = _app.Write(
            "logic/Sender.cs",
            """
            using Altinn.App.Core.Features.Correspondence.Builder;
            using Altinn.App.Core.Models;

            public class Sender
            {
                public void Send(CorrespondenceBuilder builder, PayloadHolder holder)
                {
                    builder.WithData(holder.Memory);
                }
            }
            """
        );

        var semantic = SemanticScanner().ApplyCorrespondence();

        // `new MemoryStream(readOnlyMemory)` would not compile, so this must stay a report - and the
        // report must say the type IS known and give advice that compiles.
        Assert.NotEmpty(semantic.Todos);
        Assert.DoesNotContain("MemoryStream", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        Assert.Contains(semantic.Warnings, static w => w.Contains("cannot be wrapped in a MemoryStream directly"));
        Assert.DoesNotContain(semantic.Warnings, static w => w.Contains("could not be determined"));
    }

    [Fact]
    public async Task WithData_StreamThroughAVariable_OnlySemanticLeavesItAloneSilently()
    {
        var path = _app.Write(
            "logic/Sender.cs",
            """
            using Altinn.App.Core.Features.Correspondence.Builder;

            public class Sender
            {
                public void Send(CorrespondenceBuilder builder, System.IO.Stream payload)
                {
                    var data = payload;
                    builder.WithData(data);
                }
            }
            """
        );

        var semantic = SemanticScanner().ApplyCorrespondence();

        Assert.Empty(semantic.Todos);
        Assert.DoesNotContain("MemoryStream", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    // --- Detection binds against the pristine pre-rewrite snapshot -------------------------------

    [Fact]
    public void Detection_AfterTheNamespaceRewrite_MustUseThePristineView()
    {
        // The production flow: the IServiceTask namespace rewrite (step 6) runs before detection
        // (step 11). After the rewrite the v8 compilation cannot bind the removed names any more, so
        // detection on the live scanner goes blind - the pristine view (frozen automatically by the
        // first Update) is what keeps it exact.
        _app.Write(
            "logic/MyTask.cs",
            """
            using Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks;

            public class MyTask
            {
                public object Run() => ServiceTaskResult.FailedAbortProcessNext();
            }
            """
        );

        var scanner = SemanticScanner();

        new UsingNamespaceMigration(scanner, new MigrationResultBuilder()).Migrate(
            "Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks",
            "Altinn.App.Core.Features.Process",
            new System.Text.RegularExpressions.Regex(@"\.cs$")
        );

        // The live view demonstrates the blindness the pristine view exists to prevent.
        var onLiveScanner = new ServiceTaskResultApiDetector(scanner).Detect();
        Assert.Empty(onLiveScanner.Warnings);

        var pristine = scanner.PristineView;
        Assert.NotSame(scanner, pristine);
        var onPristine = new ServiceTaskResultApiDetector(pristine).Detect();
        Assert.Contains(onPristine.Warnings, static w => w.Contains("MyTask.cs:5: FailedAbortProcessNext"));
        Assert.NotEmpty(onPristine.Todos);

        // The frozen view is read-only: writing through it would revert the rewriters' output.
        var file = pristine.Files[0];
        Assert.Throws<InvalidOperationException>(() => pristine.Update(file, file.Root));
    }

    [Fact]
    public void RemovedApis_SplitsTheViews_SemanticPristine_SyntaxLive()
    {
        // The wiring inside RemovedApis carries two invariants at once: the semantic-aware
        // detectors must see the pristine view (or they go blind after the namespace rewrite - the
        // critical bug), and the syntax-only detectors must see the live view (or they re-report what
        // a rewriter just fixed - "a usage is either fixed here or warned about there, never both").
        _app.Write(
            "logic/MyTask.cs",
            """
            using Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks;

            public class MyTask
            {
                public object Run() => ServiceTaskResult.FailedAbortProcessNext();
            }
            """
        );
        _app.Write(
            "logic/Sender.cs",
            """
            using Altinn.App.Core.Features.Correspondence.Builder;

            public class Sender
            {
                public object Send(CorrespondenceBuilder builder) =>
                    builder.WithResourceId("x").WithSender("y").WithSendersReference("z");
            }
            """
        );
        WriteProjectWithoutExternalPackage();

        var scanner = SemanticScanner();

        new UsingNamespaceMigration(scanner, new MigrationResultBuilder()).Migrate(
            "Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks",
            "Altinn.App.Core.Features.Process",
            new System.Text.RegularExpressions.Regex(@"\.cs$")
        );
        UpgradeWorkspace.ApplyDirect(scanner.Complete().Edits);
        var correspondence = scanner.ApplyCorrespondence();
        Assert.Contains(correspondence.Warnings, static w => w.Contains("WithSender"));

        var result = CSharpMigrations.RemovedApis(scanner, ProjectFile());

        // Semantic detector on the pristine view: still reports the removed factory.
        Assert.Contains(result.Warnings, warning => warning.Contains("MyTask.cs:5: FailedAbortProcessNext"));
        // Syntax detector on the live view: does not re-report the no-op call the rewriter removed.
        Assert.DoesNotContain(result.Warnings, warning => warning.Contains(": WithSender"));
        Assert.True(result.RequiresManualFollowUp);
    }

    // --- RemovedAppResourcesApiDetector -----------------------------------------------------------

    [Fact]
    public void AppResources_XacmlPolicy_OnlySemanticSeparatesRemovedFromReplacement()
    {
        _app.Write(
            "logic/Reader.cs",
            """
            using Altinn.App.Core.Internal.App;

            public class Reader
            {
                public object Removed(IAppResources resources) => resources.GetApplicationXACMLPolicy();

                public object Replacement(IAppMetadata metadata) => metadata.GetApplicationXACMLPolicy();
            }
            """
        );

        var syntax = new RemovedAppResourcesApiDetector(SyntaxScanner()).Detect();
        var semantic = new RemovedAppResourcesApiDetector(SemanticScanner()).Detect();

        // Syntax cannot tell the two calls apart by name and arity alone, so it reports neither.
        Assert.Empty(syntax.Warnings);

        // Semantic binds each call to its declaring interface: only the IAppResources one is removed.
        var callLines = semantic.Warnings.Where(static w => w.Contains("Reader.cs:")).ToList();
        Assert.Single(callLines);
        Assert.Contains("Reader.cs:5: GetApplicationXACMLPolicy", callLines[0]);
        Assert.NotEmpty(semantic.Todos);
    }

    [Fact]
    public void AppResources_GetCalculationConfiguration_OnlySemanticSkipsTheAppsOwnMethod()
    {
        _app.Write(
            "logic/Calculations.cs",
            """
            using Altinn.App.Core.Internal.App;

            public class OwnStore
            {
                public string? GetCalculationConfiguration(string dataTypeId) => null;
            }

            public class Calculations
            {
                public string? Removed(IAppResources resources) => resources.GetCalculationConfiguration("model");

                public string? Own(OwnStore store) => store.GetCalculationConfiguration("model");
            }
            """
        );

        var syntax = new RemovedAppResourcesApiDetector(SyntaxScanner()).Detect();
        var semantic = new RemovedAppResourcesApiDetector(SemanticScanner()).Detect();

        // Syntax matches by name and arity, so it also reports the app's own method of the same name.
        Assert.Equal(2, syntax.Warnings.Count(static w => w.Contains("Calculations.cs:")));

        // Semantic binds each call to its declaring type: only the IAppResources one is removed.
        var callLines = semantic.Warnings.Where(static w => w.Contains("Calculations.cs:")).ToList();
        Assert.Single(callLines);
        Assert.Contains("Calculations.cs:10: GetCalculationConfiguration", callLines[0]);
        Assert.Contains(semantic.Todos, static t => t.Contains("Use GetCalculationConfig(dataTypeId)"));
    }

    [Fact]
    public void UpdateBinaryData_OverloadResolution_SeparatesRemovedFromSurviving()
    {
        _app.Write(
            "logic/Uploader.cs",
            """
            using Altinn.App.Core.Internal.Data;
            using Altinn.App.Core.Models;
            using Microsoft.AspNetCore.Http;

            public class Uploader
            {
                public void Removed(IDataClient client, string org, string app, int instanceOwnerPartyId, System.Guid instanceGuid, System.Guid dataGuid, HttpRequest request) =>
                    client.UpdateBinaryData(org, app, instanceOwnerPartyId, instanceGuid, dataGuid, request);

                public void Surviving(IDataClient client, InstanceIdentifier id, System.Guid dataGuid, System.IO.Stream stream) =>
                    client.UpdateBinaryData(id, "application/pdf", "file.pdf", dataGuid, stream);
            }
            """
        );

        var semantic = new RemovedAppResourcesApiDetector(SemanticScanner()).Detect();

        var callLines = semantic.Warnings.Where(static w => w.Contains("Uploader.cs:")).ToList();
        Assert.Single(callLines);
        Assert.Contains("Uploader.cs:8: UpdateBinaryData", callLines[0]);
    }

    [Fact]
    public void AppResources_RemovedMemberCalledThroughTheClass_IsReported()
    {
        _app.Write(
            "logic/Reader.cs",
            """
            using Altinn.App.Core.Internal.App;

            public class Reader
            {
                public object Read(AppResourcesSI resources) => resources.GetApplication();
            }
            """
        );

        var semantic = new RemovedAppResourcesApiDetector(SemanticScanner()).Detect();

        Assert.Contains(semantic.Warnings, static w => w.Contains("Reader.cs:5: GetApplication"));
    }

    [Fact]
    public void InternalizedServiceTypes_OnlyTheAltinnTypesAreReported()
    {
        _app.Write(
            "logic/Wrapper.cs",
            """
            using Altinn.App.Core.Internal.App;

            public class AppResourcesSI { }
            public class AppMetadata { }

            public class Wrapper
            {
                public Wrapper(AppResourcesSI own, Altinn.App.Core.Internal.App.AppResourcesSI altinn) { }
                public Wrapper(AppMetadata own, Altinn.App.Core.Internal.App.AppMetadata altinn) { }
            }
            """
        );

        var semantic = new InternalizedServiceTypeDetector(SemanticScanner()).Detect();

        // The app's own classes of the same names are not the internalized ones; only the Altinn types are
        // reported, each with the interface to inject instead.
        Assert.Equal(
            [
                "logic/Wrapper.cs:8: AppResourcesSI (implements IAppResources)",
                "logic/Wrapper.cs:9: AppMetadata (implements IAppMetadata)",
            ],
            semantic.Warnings.Where(static w => w.Contains("Wrapper.cs:")).Select(static w => w.Replace('\\', '/'))
        );
    }

    // --- RemovedAppEventsInterfaceDetector ---------------------------------------------------------

    [Fact]
    public void AppEvents_AppsOwnTypesOfTheSameNames_OnlySyntaxFlagsThem()
    {
        _app.Write(
            "logic/Events.cs",
            """
            namespace MyApp.Events
            {
                public interface IAppEvents { }
                public class DefaultAppEvents : IAppEvents { }
                public class Own : DefaultAppEvents { }
            }

            public class Altinns : Altinn.App.Core.Implementation.DefaultAppEvents { }

            public class Registered
            {
                public Registered(Altinn.App.Core.Internal.App.IAppEvents events) { }
            }
            """
        );

        var syntax = new RemovedAppEventsInterfaceDetector(SyntaxScanner()).Detect();
        var semantic = new RemovedAppEventsInterfaceDetector(SemanticScanner()).Detect();

        Assert.Contains(syntax.Warnings, static w => w.Contains("Events.cs:4: DefaultAppEvents : IAppEvents"));
        Assert.Contains(syntax.Warnings, static w => w.Contains("Events.cs:5: Own : DefaultAppEvents"));
        Assert.Equal(
            ["logic/Events.cs:8: DefaultAppEvents", "logic/Events.cs:12: IAppEvents"],
            semantic.Warnings.Where(static w => w.Contains("Events.cs:")).Select(static w => w.Replace('\\', '/'))
        );
        Assert.NotEmpty(semantic.Todos);
    }

    [Fact]
    public void RemovedApis_ReportsDefaultAppEventsOnce_WithTheAppEventsAdvice()
    {
        // InternalizedServiceTypeDetector would otherwise tell the app to inject the removed interface.
        _app.Write(
            "logic/Events.cs",
            """
            using Altinn.App.Core.Implementation;

            public class MyAppEvents : DefaultAppEvents { }
            """
        );
        WriteProjectWithoutExternalPackage();

        var result = CSharpMigrations.RemovedApis(SemanticScanner(), ProjectFile());

        var lines = result.Warnings.Select(warning => warning.Replace('\\', '/'));
        Assert.Single(lines, static line => line.Contains("logic/Events.cs:3: DefaultAppEvents"));
        Assert.Contains(result.Todos, static advice => advice.Contains("Move what OnEndAppEvent does"));
        Assert.True(result.RequiresManualFollowUp);
    }

    // --- Scanner.Update keeps semantic models current --------------------------------------------

    [Fact]
    public void ScannerUpdate_KeepsSemanticModelsCurrentAfterARewrite()
    {
        _app.Write(
            "Program.cs",
            """
            using Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks;

            public class Tasks
            {
                public object Run() => ServiceTaskResult.FailedAbortProcessNext();
            }
            """
        );

        var scanner = SemanticScanner();

        // A rewrite through the scanner must leave the (new) file bindable: the detector still finds
        // the removed factory on the updated tree.
        var file = scanner.Files.Single(static f => f.RelativePath.Contains("Program"));
        var updated = scanner.Update(file, file.Root.WithLeadingTrivia(file.Root.GetLeadingTrivia()));
        Assert.NotNull(updated.SemanticModel);

        var result = new ServiceTaskResultApiDetector(scanner).Detect();
        Assert.Contains(result.Warnings, static w => w.Contains("FailedAbortProcessNext"));
    }

    private string ProjectFile() => Path.Combine(AppFolder, "App.csproj");

    private void WriteProjectWithoutExternalPackage() =>
        _app.Write(
            "App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.6.5" />
              </ItemGroup>
            </Project>
            """
        );
}
