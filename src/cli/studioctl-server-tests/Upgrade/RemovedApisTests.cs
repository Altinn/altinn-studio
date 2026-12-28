using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

public sealed class RemovedApisTests
{
    private const string Id = "csharp.removedApis";
    private const string Path = "App/logic/Handler.cs";
    private const string WebProject = """<Project Sdk="Microsoft.NET.Sdk.Web"></Project>""";

    // The members of v8 of the app library that the detectors by meaning ask the compiler about.
    private static readonly Lazy<CSharpProject> _v8 = new(() =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                """
                using Altinn.Platform.Storage.Interface.Models;
                using Stubs;

                namespace Altinn.Platform.Storage.Interface.Models { public class Instance { } }
                namespace Stubs { public class HttpRequest { } }

                namespace Altinn.App.Core.Features
                {
                    public interface IAppEvents { void OnEndAppEvent(string endEvent, Instance instance); }
                    public class DefaultAppEvents : IAppEvents { public void OnEndAppEvent(string endEvent, Instance instance) { } }
                    public class FrontendFeatures { }
                }

                namespace Altinn.App.Core.Internal.Language { public class ApplicationLanguage { } }
                namespace Altinn.App.Core.Models { public class ApplicationLanguage { } }

                namespace Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks
                {
                    public enum ServiceTaskErrorStrategy { AbortProcessNext }
                    public record ServiceTaskErrorHandling(ServiceTaskErrorStrategy Strategy);
                    public class ServiceTaskResult
                    {
                        public static ServiceTaskResult Success() => new();
                        public static ServiceTaskResult Failed(ServiceTaskErrorHandling handling) => new();
                        public static ServiceTaskResult FailedAbortProcessNext() => new();
                    }
                }

                namespace Altinn.App.Core.EFormidling.Interface
                {
                    public interface IEFormidlingService { void SendEFormidlingShipment(Instance instance); }
                }

                namespace Altinn.App.Core.EFormidling.Implementation
                {
                    public class DefaultEFormidlingReceivers { }
                }

                namespace Altinn.App.Core.Infrastructure.Clients.Storage
                {
                    public class DataClient : Altinn.App.Core.Internal.Data.IDataClient
                    {
                        public void UpdateBinaryData(string org, string app, int party, System.Guid instance, System.Guid data, HttpRequest request) { }
                        public void UpdateBinaryData(int party, System.Guid instance, string contentType, string filename, System.Guid data, System.IO.Stream stream) { }
                    }
                }

                namespace Altinn.App.Core.Implementation
                {
                    public class AppResourcesSI : Altinn.App.Core.Internal.App.IAppResources
                    {
                        public object GetApplication() => new();
                        public string GetCalculationConfiguration(string id) => id;
                    }
                }

                namespace Altinn.App.Core.Configuration
                {
                    public class AppSettings
                    {
                        public bool EnableEFormidling { get; set; }
                        public string AppBasePath { get; set; } = "";
                    }
                }

                namespace Altinn.App.Core.Internal.App
                {
                    public interface IAppResources
                    {
                        object GetApplication();
                        string GetCalculationConfiguration(string id);
                    }
                }

                namespace Altinn.App.Core.Internal.Data
                {
                    public interface IDataClient
                    {
                        void UpdateBinaryData(string org, string app, int party, System.Guid instance, System.Guid data, HttpRequest request);
                        void UpdateBinaryData(int party, System.Guid instance, string contentType, string filename, System.Guid data, System.IO.Stream stream);
                    }
                }

                namespace Altinn.App.Api.Controllers
                {
                    public class InstancesController { }
                    public class LookupOrganisationController { }
                    public class DisableFormValueModelBindingAttribute : System.Attribute { }
                }

                namespace Altinn.App.Api.Extensions
                {
                    public static class SecurityHeadersApplicationBuilderExtensions
                    {
                        public static T UseDefaultSecurityHeaders<T>(this T app) => app;
                    }
                }

                namespace Altinn.App.Api.Infrastructure.Middleware { public class SecurityHeadersMiddleware { } }

                namespace Altinn.App.Api.Helpers.RequestHandling
                {
                    public static class DataRestrictionValidation { public static string GetFileNameFromHeader(string value) => value; }
                }

                namespace Altinn.App.Api.Models
                {
                    public class InstansiationInstance { }
                    public class SimpleInstance { }
                }
                """
            )
        )
    );

    private static TestApp App(string code, string project = WebProject) =>
        TestApp.Empty().WithFile(AppPaths.Project, project).WithFile(Path, code);

    private static async Task<IReadOnlyList<Finding>> Find(
        RemovedApi detector,
        TestApp app,
        bool compiled = false,
        params IMigration[] before
    )
    {
        var run = await UpgradeRun.Of(
            V8App.Snapshot(app, compiled, () => _v8.Value),
            [.. before, new RemovedApis(detector)]
        );
        return run.Step(Id).Findings;
    }

    private static Evidence At(int line, string symbol, string path = Path) => new(AppPath.Parse(path), line, symbol);

    private static async Task<IEnumerable<Evidence>> Places(RemovedApi detector, string code, bool compiled = false)
    {
        var findings = await Find(detector, App(code), compiled);
        return findings.SelectMany(finding => finding.Evidence);
    }

    [Fact]
    public async Task OneFindingTellsWhatToDoAndEveryPlaceInOrder()
    {
        var app = App(
                """
                public class Late : Altinn.App.Core.Features.IProcessTaskEnd { }
                public class Start : IProcessTaskStart { }
                """
            )
            .WithFile("App/Program.cs", "services.AddTransient<IProcessTaskEnd, Late>();");

        var findings = await Find(RemovedProcessApis.TaskEvents, app);

        var finding = Assert.Single(findings);
        Assert.Equal("v9.api.portTaskEvents", finding.Code);
        Assert.Equal(FindingKind.Manual, finding.Kind);
        Assert.StartsWith("Removed process task event interfaces", finding.Message, StringComparison.Ordinal);
        Assert.Equal(
            [
                At(1, "IProcessTaskEnd", "App/Program.cs"),
                At(1, "Late : IProcessTaskEnd"),
                At(2, "Start : IProcessTaskStart"),
            ],
            finding.Evidence
        );
    }

    [Fact]
    public async Task NothingFoundIsNothingSaid()
    {
        var run = await UpgradeRun.Of(App("public class Handler { }"), new RemovedApis());

        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Empty(step.Findings);
    }

    [Fact]
    public async Task ATypeArgumentInABaseListIsAUseAndTheTypesOfV9AreNot()
    {
        Assert.Equal(
            [At(1, "IProcessTaskEnd")],
            await Places(
                RemovedProcessApis.TaskEvents,
                "public class C : Base<IProcessTaskEnd>, IOnTaskEndingHandler { }"
            )
        );
        Assert.Empty(await Places(RemovedProcessApis.ProcessEnd, "public class C : IOnProcessEndedHandler { }"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AppEventsAreFoundAsTheLibrarysWithTheProjectAndByNameWithout(bool compiled)
    {
        const string code = """
            using Altinn.App.Core.Features;

            public class Events : IAppEvents
            {
                public void OnEndAppEvent(string endEvent, Altinn.Platform.Storage.Interface.Models.Instance instance) { }
            }

            public class Holder { Mine.DefaultAppEvents? events; }

            namespace Mine { public class DefaultAppEvents { } }
            """;

        var places = await Places(RemovedProcessApis.AppEvents, code, compiled);

        Assert.Equal(
            compiled ? [At(3, "IAppEvents")] : [At(3, "Events : IAppEvents"), At(8, "DefaultAppEvents")],
            places
        );
    }

    [Fact]
    public async Task APdfFormatterAndTheEventReceiversAreFound()
    {
        Assert.Equal(
            [At(1, "F : IPdfFormatter"), At(2, "NullPdfFormatter")],
            await Places(
                RemovedProcessApis.PdfFormatter,
                "public class F : IPdfFormatter { }\npublic class G { NullPdfFormatter f; }"
            )
        );
        Assert.Equal(
            [At(1, "H : IEventHandler")],
            await Places(RemovedProcessApis.EventReceiver, "public class H : IEventHandler { IEventsClient c; }")
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ServiceTaskResultsFindTheRemovedTypesAndFactoriesAndNotAFailedOfAnotherType(bool compiled)
    {
        const string code = """
            using Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks;

            public class Task
            {
                private readonly Telemetry _telemetry = new();
                public ServiceTaskResult A() => ServiceTaskResult.Failed(new ServiceTaskErrorHandling(ServiceTaskErrorStrategy.AbortProcessNext));
                public ServiceTaskResult B() => ServiceTaskResult.FailedAbortProcessNext();
                public void C() => _telemetry.Failed("other");
            }

            public class Telemetry { public void Failed(string what) { } }
            """;

        var places = await Places(RemovedProcessApis.ServiceTaskResults, code, compiled);

        Assert.Equal(
            [
                .. compiled ? [At(6, "Failed")] : Array.Empty<Evidence>(),
                At(6, "ServiceTaskErrorHandling"),
                At(6, "ServiceTaskErrorStrategy"),
                .. compiled ? Array.Empty<Evidence>() : [At(6, "ServiceTaskResult.Failed")],
                At(7, "FailedAbortProcessNext"),
            ],
            places
        );
    }

    [Fact]
    public async Task WithTheProjectADetectorByMeaningReadsTheCodeBeforeTheUpgradeAtItsLines()
    {
        // The move of the namespace takes away the using directive of the first line, which v8 has the types in.
        var app = App(
            """
            using Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks;

            public class Task
            {
                public ServiceTaskResult Run() => ServiceTaskResult.FailedAbortProcessNext();
            }
            """
        );
        var moved = new MovedNamespaces(
            "csharp.serviceTaskNamespace",
            "IServiceTask namespace",
            V8Code.Files,
            ("Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks", "Altinn.App.Core.Features.Process")
        );

        var findings = await Find(RemovedProcessApis.ServiceTaskResults, app, compiled: true, moved);

        Assert.Equal([At(5, "FailedAbortProcessNext")], Assert.Single(findings).Evidence);
    }

    [Theory]
    [InlineData("IProcessTaskDataLocker", "v9.api.removeDataLockers")]
    [InlineData("ProcessEventDispatcher", "v9.api.removeInternalHandlers")]
    public async Task TheInternalTypesOfTheProcessHaveTheirOwnGuidance(string type, string code)
    {
        var detector = RemovedApis.All.Single(api => api.Code == code);
        var other =
            code == "v9.api.removeDataLockers" ? RemovedProcessApis.InternalHandlers : RemovedProcessApis.DataLockers;
        var source = $"public class C {{ {type} x; }}";

        Assert.Equal([At(1, type)], await Places(detector, source));
        Assert.Empty(await Places(other, source));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheShipmentThatTakesAnInstanceIsFoundAndTheOneOfV9IsNot(bool compiled)
    {
        const string code = """
            using Altinn.App.Core.EFormidling.Interface;
            using Altinn.Platform.Storage.Interface.Models;

            public class Shipment : IEFormidlingService
            {
                public void SendEFormidlingShipment(Instance instance) { }
                public void SendEFormidlingShipment(Instance instance, object configuration) { }
                public void SendEFormidlingShipment(object accessor, object configuration) { }
                public void Send(IEFormidlingService service, Instance instance) => service.SendEFormidlingShipment(instance);
                public void Maybe(IEFormidlingService? service, Instance instance) => service?.SendEFormidlingShipment(instance);
            }
            """;

        var places = await Places(RemovedEFormidlingApis.ShipmentInterfaces, code, compiled);

        Assert.Equal(
            [
                At(6, "SendEFormidlingShipment"),
                At(7, "SendEFormidlingShipment"),
                At(9, "SendEFormidlingShipment"),
                At(10, "SendEFormidlingShipment"),
            ],
            places
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheSettingThatTurnedEFormidlingOnIsFound(bool compiled)
    {
        const string code = """
            using Altinn.App.Core.Configuration;

            public class Settings
            {
                public bool On(AppSettings settings) => settings.EnableEFormidling;
            }
            """;

        Assert.Equal([At(5, "EnableEFormidling")], await Places(RemovedEFormidlingApis.Enablement, code, compiled));
    }

    [Fact]
    public async Task TheExtensionsOfTheEFormidlingClientAreFoundAsUsingsAndWrittenInFull()
    {
        const string code = """
            using Altinn.EFormidlingClient.Extensions;

            public class Client
            {
                public void Get(System.Net.Http.HttpClient client) => Altinn.EFormidlingClient.Extensions.HttpClientExtension.GetAsync(client, "");
            }
            """;

        Assert.Equal(
            [
                At(1, "using Altinn.EFormidlingClient.Extensions"),
                At(5, "Altinn.EFormidlingClient.Extensions.HttpClientExtension.GetAsync"),
            ],
            await Places(RemovedEFormidlingApis.Extensions, code)
        );
        Assert.Empty(await Places(RemovedEFormidlingApis.QualifiedNames, code));
    }

    [Fact]
    public async Task TheRemovedEndpointsAndTheirModelsAreFound()
    {
        const string code = """
            public class Poller
            {
                public async System.Threading.Tasks.Task Poll(IEFormidlingClient client)
                {
                    Capabilities capabilities = await client.GetCapabilities("org");
                    await client.SendMessage(null);
                }
            }
            """;

        Assert.Equal(
            [At(5, "Capabilities"), At(5, "GetCapabilities")],
            await Places(RemovedEFormidlingApis.Endpoints, code)
        );
    }

    [Theory]
    [InlineData("using Altinn.App.Core.EFormidling.Models;", true)]
    [InlineData("using Altinn.Common.EFormidlingClient.Models;", true)]
    [InlineData("using System.Net.Http;", false)]
    public async Task TheModelsWhoseNamesAreCommonAreFoundInAFileThatUsesTheirNamespace(string usings, bool found)
    {
        var code = $$"""
            {{usings}}

            public class Status
            {
                public Content? Entry;
                public Mappe? Folder;
            }
            """;

        Assert.Equal(found ? [At(5, "Content")] : [], await Places(RemovedEFormidlingApis.NestedStatusTypes, code));
        Assert.Equal(found ? [At(6, "Mappe")] : [], await Places(RemovedEFormidlingApis.ArkivmeldingLists, code));
    }

    [Fact]
    public async Task TheArkivmeldingOfTheBusinessDocumentIsFoundByAMemberOnlyItHas()
    {
        const string code = """
            using Altinn.App.Core.EFormidling.Models.SBD;

            public class Document
            {
                public object Sbd() => new Arkivmelding { Sikkerhetsnivaa = 3, Hoveddokument = "a" };
                public object Noark() => new Arkivmelding { Hoveddokument = "a" };
                public DPF? Dpf;
            }
            """;

        Assert.Equal(
            [At(5, "Arkivmelding.Sikkerhetsnivaa"), At(7, "DPF")],
            await Places(RemovedEFormidlingApis.DocumentTypes, code)
        );
    }

    [Fact]
    public async Task AQualifiedCallAndTheMemberReadFromItsResultAreBothReported()
    {
        const string method = "Altinn.EFormidlingClient.Extensions.HttpClientExtension.GetAsync";
        const string code = $"class Sender {{ object Read(object c) => {method}(c).Result; }}";

        Assert.Equal(
            [At(1, method), At(1, method + "(c).Result")],
            await Places(RemovedEFormidlingApis.Extensions, code)
        );
    }

    [Fact]
    public async Task TheReferencesTheMoveOfTheNamespacesLeavesAreFound()
    {
        const string code = """
            using Client = Altinn.Common.EFormidlingClient;
            using global::Altinn.Common.EFormidlingClient.Models;
            using Altinn.Common.EFormidlingClient;

            public class Sender
            {
                private Altinn.Common.EFormidlingClient.IEFormidlingClient? _client;
            }
            """;

        Assert.Equal(
            [
                At(1, "using Client = Altinn.Common.EFormidlingClient"),
                At(2, "using global::Altinn.Common.EFormidlingClient.Models"),
                At(7, "Altinn.Common.EFormidlingClient.IEFormidlingClient"),
            ],
            await Places(RemovedEFormidlingApis.QualifiedNames, code)
        );
    }

    [Fact]
    public async Task CorrespondenceAuthorisationIsFoundAndAPayloadOfV9IsNot()
    {
        const string code = """
            public class Sender
            {
                public void Send(object request, Token token, object factory)
                {
                    var a = new SendCorrespondencePayload(request, CorrespondenceAuthorisation.Maskinporten);
                    var b = new SendCorrespondencePayload(request, async () => await token.Get());
                    var c = new SendCorrespondencePayload(request, CorrespondenceAuthenticationMethod.Default());
                    var d = new GetCorrespondenceStatusPayload(request, factory);
                }
            }
            """;

        Assert.Equal(
            [
                At(5, "CorrespondenceAuthorisation"),
                At(5, "new SendCorrespondencePayload"),
                At(6, "new SendCorrespondencePayload"),
                At(8, "new GetCorrespondenceStatusPayload"),
            ],
            await Places(RemovedCorrespondenceApis.Authorisation, code)
        );
    }

    [Fact]
    public async Task TheFieldsV8DidNotSendAreFoundWhereTheTypeTellsTheName()
    {
        const string code = """
            public class Sender
            {
                public object Request() => new CorrespondenceRequest { Sender = "org", Content = "c" };
                public CorrespondenceAttachment Attachment = new() { DataLocationType = CorrespondenceDataLocationType.ExistingCorrespondenceAttachment };
                public object Read(GetCorrespondenceStatusResponse status) => status.Sender + status.AllowSystemDeleteAfter;
                public object Unknown(Builder builder) => builder.WithSender("org");
            }
            """;

        Assert.Equal(
            [
                At(3, "CorrespondenceRequest.Sender"),
                At(4, "CorrespondenceAttachment.DataLocationType"),
                At(4, "CorrespondenceDataLocationType"),
                At(5, "AllowSystemDeleteAfter"),
                At(6, "WithSender"),
            ],
            await Places(RemovedCorrespondenceApis.Fields, code)
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACallOfTheBuilderThatTheCorrespondenceMigrationTellsAPersonAboutIsNotFoundAgain(bool compiled)
    {
        var app = App(
            """
            using Altinn.App.Core.Features.Correspondence.Builder;

            public class Sender
            {
                public object Arrow(ICorrespondenceRequestBuilder builder) => builder.WithSender("org");
                public object Other(Mine mine) => mine.WithSender("org");
            }

            public class Mine { public object WithSender(string org) => this; }
            """
        );
        var project = TestProject.Referencing(
            (
                "Altinn.App.Core",
                """
                namespace Altinn.App.Core.Features.Correspondence.Builder
                {
                    public interface ICorrespondenceRequestBuilder { ICorrespondenceRequestBuilder WithSender(string org); }
                }
                """
            )
        );
        var run = await UpgradeRun.Of(
            V8App.Snapshot(app, compiled, () => project),
            new CorrespondenceApis(),
            new RemovedApis(RemovedCorrespondenceApis.Fields)
        );

        var told = Assert.Single(run.Step("csharp.correspondenceApis").Findings);
        Assert.Equal(FindingKind.Manual, told.Kind);
        Assert.Equal(5, told.Evidence[0].Line);
        Assert.Equal([At(6, "WithSender")], Assert.Single(run.Step(Id).Findings).Evidence);
    }

    [Fact]
    public async Task TheRecipientOverridesOfV8AreFoundAndThoseOfV9AreNot()
    {
        const string code = """
            public class Notifier
            {
                public object A() => new CorrespondenceNotification { CustomRecipient = r, CustomRecipients = [r] };
                public object B(CorrespondenceNotificationRecipient x) => new CorrespondenceNotificationRecipient { IsReserved = true };
                public object C(Builder b) => b.WithRecipientToOverride("x").WithRecipientOverride(r);
                public object D(CorrespondenceNotification n) => n.CustomNotificationRecipients;
                public object E(Response response) => response.IsReserved;
            }
            """;

        Assert.Equal(
            [
                At(3, "CorrespondenceNotification.CustomRecipient"),
                At(4, "CorrespondenceNotificationRecipient.IsReserved"),
                At(5, "WithRecipientToOverride"),
                At(6, "CustomNotificationRecipients"),
            ],
            await Places(RemovedCorrespondenceApis.Recipients, code)
        );
    }

    [Fact]
    public async Task TheResponseOfThePlatformExceptionIsFoundInAFileThatNamesTheException()
    {
        const string code = """
            public class Handler
            {
                public object Run(PlatformHttpException ex, Microsoft.AspNetCore.Http.HttpContext HttpContext)
                {
                    var reflected = ex.GetType().GetProperty("Response")?.GetValue(ex) as HttpResponseMessage;
                    var status = ex.Response.StatusCode;
                    var body = ex.Response.Content;
                    var headers = HttpContext.Response.Headers;
                    return ex.Response;
                }
            }
            """;

        Assert.Equal(
            [At(5, "GetProperty(\"Response\")"), At(5, "HttpResponseMessage")],
            await Places(RemovedServiceApis.ResponseReflection, code)
        );
        Assert.Equal(
            [At(7, "Response.Content"), At(9, "Response")],
            await Places(RemovedServiceApis.ResponseSnapshot, code)
        );
        Assert.Empty(
            await Places(RemovedServiceApis.ResponseSnapshot, "public class C { object R(X x) => x.Response.Content; }")
        );
    }

    [Fact]
    public async Task DeclaringAClassNamedPlatformHttpExceptionDoesNotCountAsUsingIt()
    {
        const string code = """
            public class PlatformHttpException
            {
                public object Run(X x) => x.Response.Content;
                public object Read(X x) => x.GetType().GetProperty("Response")?.GetValue(x) as HttpResponseMessage;
            }
            """;

        Assert.Empty(await Places(RemovedServiceApis.ResponseSnapshot, code));
        Assert.Empty(await Places(RemovedServiceApis.ResponseReflection, code));
    }

    [Fact]
    public async Task TheMaskinportenTypesOfTheLibraryAndTheirNamespaceAreFound()
    {
        const string code = """
            using Altinn.App.Core.Internal.Maskinporten;

            public class Client
            {
                public Client(IMaskinportenTokenProvider provider, IMaskinportenClient client) { }
                public void Register(Services services) => services.AddMaskinportenJwkTokenProvider("section");
                public EformidlingStatusCheckEventHandler2? Handler;
            }
            """;

        Assert.Equal(
            [
                At(1, "using Altinn.App.Core.Internal.Maskinporten"),
                At(5, "IMaskinportenTokenProvider"),
                At(6, "AddMaskinportenJwkTokenProvider"),
            ],
            await Places(RemovedMaskinportenApis.TokenProvider, code)
        );
        Assert.Equal(
            [At(7, "EformidlingStatusCheckEventHandler2")],
            await Places(RemovedMaskinportenApis.StatusHandlers, code)
        );
    }

    [Theory]
    [InlineData("", "v9.api.resolveClientPackage", true)]
    [InlineData(
        """<ItemGroup><PackageReference Include="Altinn.ApiClients.Maskinporten" Version="10.0.1" /></ItemGroup>""",
        "v9.api.reviewClientPackage",
        false
    )]
    [InlineData(
        """<ItemGroup Condition="'$(TargetFramework)' == 'net8.0'"><PackageReference Include="altinn.apiclients.maskinporten" Version="10.0.1" /></ItemGroup>""",
        "v9.api.checkConditionalPackage",
        true
    )]
    public async Task HowTheProjectReferencesTheMaskinportenPackageSaysWhatAPersonIsTold(
        string items,
        string code,
        bool manual
    )
    {
        var app = App(
            """
            using Altinn.ApiClients.Maskinporten.Interfaces;

            public class Client
            {
                private readonly IMaskinportenService _service;
            }
            """,
            $"""<Project Sdk="Microsoft.NET.Sdk.Web">{items}</Project>"""
        );
        var run = await UpgradeRun.Of(app, new RemovedApis());

        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(code, finding.Code);
        Assert.Equal(manual ? FindingKind.Manual : FindingKind.Warning, finding.Kind);
        Assert.Equal(
            [At(1, "using Altinn.ApiClients.Maskinporten.Interfaces"), At(5, "IMaskinportenService")],
            finding.Evidence
        );
    }

    [Fact]
    public async Task ACommonNameIsThePackagesOnlyWhereTheFileImportsIt()
    {
        var app = App(
            """
            using Altinn.App.Core.Features.Maskinporten;

            public class MaskinportenService
            {
                public void Register(Services services) => services.AddHttpClient<C>().AddMaskinportenHttpMessageHandler(["a"]);
            }
            """
        );
        Assert.Empty((await UpgradeRun.Of(app, new RemovedApis())).Step(Id).Findings);

        Assert.Equal(
            [At(1, "Pkcs12ClientDefinition")],
            await Places(RemovedMaskinportenApis.UndeclaredPackage, "public class C { Pkcs12ClientDefinition d; }")
        );
    }

    [Fact]
    public async Task AnOverrideOfTheMaskinportenClientIsFound()
    {
        const string code = """
            public static class Setup
            {
                public static void Run(Services services, Fiks fiks)
                {
                    services.ConfigureMaskinportenClient("my-app--MaskinportenSettings");
                    fiks.WithMaskinportenConfig("section");
                }
            }
            """;

        Assert.Equal(
            [At(5, "ConfigureMaskinportenClient"), At(6, "WithMaskinportenConfig")],
            await Places(RemovedMaskinportenApis.ClientOverride, code)
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheMethodsOfAppResourcesAndDataClientThatV9RemovedAreFound(bool compiled)
    {
        const string code = """
            using Altinn.App.Core.Internal.App;
            using Altinn.App.Core.Internal.Data;

            public class Handler
            {
                public void Run(IAppResources resources, IDataClient data, Stubs.HttpRequest Request, System.IO.Stream stream)
                {
                    resources.GetApplication();
                    resources.GetCalculationConfiguration("model");
                    data.UpdateBinaryData("org", "app", 1, System.Guid.Empty, System.Guid.Empty, Request);
                    data.UpdateBinaryData(1, System.Guid.Empty, "type", "name", System.Guid.Empty, stream);
                }
            }
            """;

        Assert.Equal([At(8, "GetApplication")], await Places(RemovedServiceApis.MetadataAccess, code, compiled));
        Assert.Equal(
            [At(9, "GetCalculationConfiguration")],
            await Places(RemovedServiceApis.CalculationConfig, code, compiled)
        );
        Assert.Equal([At(10, "UpdateBinaryData")], await Places(RemovedServiceApis.BinaryData, code, compiled));
    }

    [Fact]
    public async Task WithTheProjectARemovedMethodCalledThroughTheClassThatImplementsItIsFound()
    {
        const string code = """
            using Altinn.App.Core.Implementation;
            using Altinn.App.Core.Infrastructure.Clients.Storage;

            public class Handler
            {
                public void Run(AppResourcesSI resources, DataClient data, Stubs.HttpRequest request)
                {
                    resources.GetApplication();
                    resources.GetCalculationConfiguration("model");
                    data.UpdateBinaryData("org", "app", 1, System.Guid.Empty, System.Guid.Empty, request);
                }
            }
            """;

        Assert.Equal([At(8, "GetApplication")], await Places(RemovedServiceApis.MetadataAccess, code, compiled: true));
        Assert.Equal(
            [At(9, "GetCalculationConfiguration")],
            await Places(RemovedServiceApis.CalculationConfig, code, compiled: true)
        );
        Assert.Equal([At(10, "UpdateBinaryData")], await Places(RemovedServiceApis.BinaryData, code, compiled: true));
    }

    [Fact]
    public async Task WithoutTheProjectTheMethodsOfAppMetadataWithTheSameNamesAreNotFound()
    {
        const string code = """
            public class Handler
            {
                public object Run(IAppMetadata metadata) => metadata.GetApplicationXACMLPolicy();
            }
            """;

        Assert.Empty(await Places(RemovedServiceApis.MetadataAccess, code));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnInternalServiceClassIsFoundWithTheInterfaceToInject(bool compiled)
    {
        const string code = """
            using Altinn.App.Core.Infrastructure.Clients.Storage;

            public class Handler
            {
                public Handler(DataClient client) { }
            }

            public class Wrapper : DataClient { }
            """;

        var places = await Places(RemovedServiceApis.ServiceTypes, code, compiled);

        Assert.Equal(
            [
                At(5, "DataClient (implements IDataClient)"),
                At(
                    8,
                    compiled ? "DataClient (implements IDataClient)" : "Wrapper : DataClient (implements IDataClient)"
                ),
            ],
            places
        );
    }

    [Fact]
    public async Task WithoutTheProjectAnInternalServiceClassIsFoundWhereItsNamespaceIsImportedOrWritten()
    {
        var app = App(
                """
                public class Handler
                {
                    public Handler(DataClient client, Altinn.App.Core.Infrastructure.Clients.Storage.DataClient other) { }
                }
                """,
                """<Project Sdk="Microsoft.NET.Sdk.Web"><ItemGroup><Using Include="Altinn.App.Core.Implementation" /></ItemGroup></Project>"""
            )
            .WithFile("App/Other.cs", "public class Other { AppResourcesSI resources; ProfileClient profile; }")
            .WithFile("App/Usings.cs", "global using Altinn.App.Core.Infrastructure.Clients.Profile;");

        var findings = await Find(RemovedServiceApis.ServiceTypes, app);

        Assert.Equal(
            [
                At(1, "AppResourcesSI (implements IAppResources)", "App/Other.cs"),
                At(
                    1,
                    "ProfileClient (implements IProfileClient, which serves user profiles from a cache where the "
                        + "class read a fresh one each time)",
                    "App/Other.cs"
                ),
                At(3, "DataClient (implements IDataClient)"),
            ],
            Assert.Single(findings).Evidence
        );
    }

    [Fact]
    public async Task WithoutTheProjectAnInternalServiceClassIsFoundWhenTheAppAlsoDeclaresOneOfThatName()
    {
        var app = App(
                """
                using Altinn.App.Core.Infrastructure.Clients.Storage;

                public class Handler(DataClient client) { }
                """
            )
            .WithFile("App/Other.cs", "namespace Own { public class DataClient { } }");

        var findings = await Find(RemovedServiceApis.ServiceTypes, app);

        Assert.Equal([At(3, "DataClient (implements IDataClient)")], Assert.Single(findings).Evidence);
    }

    [Fact]
    public async Task WithTheProjectAnInternalServiceClassAMigrationRemovedIsNotFound()
    {
        var app = App(
            """
            using Altinn.App.Core.EFormidling.Implementation;

            public static class Setup
            {
                public static object Receivers() => new DefaultEFormidlingReceivers();
            }
            """
        );
        var removed = new RemovingMigration("DefaultEFormidlingReceivers");

        var findings = await Find(RemovedServiceApis.ServiceTypes, app, compiled: true, removed);

        Assert.Empty(findings);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnInternalApiTypeIsFoundWhereTheAppNamesIt(bool compiled)
    {
        const string code = """
            using Altinn.App.Api.Controllers;
            using Altinn.App.Api.Models;

            public class Handler
            {
                public Handler(Logger<InstancesController> logger, InstansiationInstance request) { }

                public System.Reflection.Assembly Library => typeof(InstancesController).Assembly;

                [DisableFormValueModelBinding]
                public Altinn.App.Api.Models.SimpleInstance Upload() => null;

                public string Name() => Altinn.App.Api.Helpers.RequestHandling.DataRestrictionValidation.GetFileNameFromHeader("");
            }

            public class Logger<T> { }
            """;

        Assert.Equal(
            [
                At(6, "InstancesController"),
                At(8, "InstancesController"),
                At(10, "DisableFormValueModelBinding"),
                At(11, "SimpleInstance"),
                At(13, "DataRestrictionValidation"),
            ],
            await Places(RemovedServiceApis.ApiTypes, code, compiled)
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATypeOfTheAppWithTheNameOfAnInternalApiTypeIsNotFound(bool compiled)
    {
        const string code = """
            using Altinn.App.Api.Controllers;

            namespace App
            {
                public class InstancesController(InstancesController inner) { }
            }
            """;

        Assert.Empty(await Places(RemovedServiceApis.ApiTypes, code, compiled));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnInternalApiTypeThatV9SpellsAnotherWayIsFoundAfterItIsRenamed(bool compiled)
    {
        var app = App(
            """
            using Altinn.App.Api.Controllers;

            public class Handler { System.Type type = typeof(LookupOrganisationController); }
            """
        );

        var findings = await Find(RemovedServiceApis.ApiTypes, app, compiled, new MisspelledApis());

        var place = Assert.Single(Assert.Single(findings).Evidence);
        Assert.Equal(3, place.Line);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddingTheSecurityHeadersIsFound(bool compiled)
    {
        const string code = """
            using Altinn.App.Api.Extensions;
            using Altinn.App.Api.Infrastructure.Middleware;

            public class Pipeline
            {
                public void Configure(Pipeline app)
                {
                    app.UseDefaultSecurityHeaders();
                    app.UseMiddleware<SecurityHeadersMiddleware>();
                }

                public void UseMiddleware<T>() { }
            }
            """;

        Assert.Equal(
            [At(8, "UseDefaultSecurityHeaders"), At(9, "SecurityHeadersMiddleware")],
            await Places(RemovedServiceApis.SecurityHeaders, code, compiled)
        );
    }

    [Fact]
    public async Task FeatureManagementIsFound()
    {
        const string code = """
            using Microsoft.FeatureManagement;

            public class Flags(IFeatureManager features)
            {
                public void Register(Services services) => services.AddFeatureManagement();
            }
            """;

        Assert.Equal(
            [At(1, "using Microsoft.FeatureManagement"), At(3, "IFeatureManager"), At(5, "AddFeatureManagement")],
            await Places(RemovedServiceApis.FeatureManagement, code)
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheSettingsOfWhereTheFilesAreAreFound(bool compiled)
    {
        const string code = """
            using Altinn.App.Core.Configuration;

            public class Paths
            {
                public string Root(AppSettings settings) => settings.AppBasePath;
            }
            """;

        Assert.Equal([At(5, "AppBasePath")], await Places(RemovedServiceApis.AppPaths, code, compiled));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheLanguageServiceIsToldApartFromTheModelOnlyWithTheProject(bool compiled)
    {
        const string code = """
            using Altinn.App.Core.Features;

            public class Languages
            {
                public FrontendFeatures? Features;
                public Altinn.App.Core.Internal.Language.ApplicationLanguage? Service;
                public Altinn.App.Core.Models.ApplicationLanguage? Model;
            }
            """;

        Assert.Equal(
            compiled ? [At(5, "FrontendFeatures"), At(6, "ApplicationLanguage")] : [At(5, "FrontendFeatures")],
            await Places(RemovedServiceApis.AppTypes, code, compiled)
        );
    }

    [Fact]
    public async Task TheCodeOfTheApplicationInsightsSdkAndOfAzureMonitorIsFound()
    {
        const string code = """
            using Microsoft.ApplicationInsights;
            using Azure.Monitor.OpenTelemetry.Exporter;

            public class Scrubber : ITelemetryProcessor
            {
                public Scrubber(TelemetryClient client, Microsoft.ApplicationInsights.Extensibility.TelemetryConfiguration config) { }
                public void Register(Services services)
                {
                    services.AddApplicationInsightsTelemetryProcessor<IdentityTelemetryFilter>();
                    services.AddOpenTelemetry().WithTracing(b => b.AddAzureMonitorTraceExporter());
                }
            }
            """;

        Assert.Equal(
            [
                At(1, "using Microsoft.ApplicationInsights"),
                At(2, "using Azure.Monitor.OpenTelemetry.Exporter"),
                At(4, "Scrubber : ITelemetryProcessor"),
                At(6, "Microsoft.ApplicationInsights.Extensibility.TelemetryConfiguration"),
                At(6, "TelemetryClient"),
                At(9, "AddApplicationInsightsTelemetryProcessor"),
                At(9, "IdentityTelemetryFilter"),
                At(10, "AddAzureMonitorTraceExporter"),
            ],
            await Places(RemovedTelemetryApis.ApplicationInsights, code)
        );
    }

    [Fact]
    public async Task TheSecretsClientThatTheRewriteLeavesIsFound()
    {
        const string code = """
            using Altinn.App.Core.Internal.Secrets;

            public class Wrapper : ISecretsClient
            {
                public Wrapper(Altinn.App.Core.Infrastructure.Clients.KeyVault.SecretsClient inner, SecretsLocalClient local) { }
            }
            """;

        Assert.Equal(
            [
                At(1, "using Altinn.App.Core.Internal.Secrets"),
                At(3, "Wrapper : ISecretsClient"),
                At(5, "Altinn.App.Core.Infrastructure.Clients.KeyVault.SecretsClient"),
            ],
            await Places(RemovedKeyVaultApis.SecretsClient, code)
        );
    }

    [Fact]
    public async Task TheAppsOwnKeyVaultConfigurationIsFound()
    {
        const string code = """
            using Azure.Extensions.AspNetCore.Configuration.Secrets;

            public static class Vault
            {
                public static void Connect(IConfigurationBuilder config)
                {
                    var settings = new KeyVaultSettings();
                    config.AddAzureKeyVault(new Uri(settings.SecretUri), new ClientSecretCredential("", "", ""));
                }
            }
            """;

        Assert.Equal(
            [
                At(1, "using Azure.Extensions.AspNetCore.Configuration.Secrets"),
                At(7, "KeyVaultSettings"),
                At(8, "AddAzureKeyVault"),
            ],
            await Places(RemovedKeyVaultApis.KeyVaultConfiguration, code)
        );
    }

    [Fact]
    public async Task ACommonNameIsTheSdksOnlyWhereTheFileImportsItsNamespace()
    {
        Assert.Empty(
            await Places(
                RemovedTelemetryApis.ApplicationInsights,
                "public class Telemetry : ITelemetry { TelemetryConfiguration? config; }"
            )
        );
        Assert.Equal(
            [
                At(1, "using Microsoft.ApplicationInsights.Channel"),
                At(3, "Microsoft.ApplicationInsights.Extensibility.TelemetryConfiguration"),
                At(3, "Telemetry : ITelemetry"),
            ],
            await Places(
                RemovedTelemetryApis.ApplicationInsights,
                """
                using Microsoft.ApplicationInsights.Channel;
                using Other;
                public class Telemetry : ITelemetry { Microsoft.ApplicationInsights.Extensibility.TelemetryConfiguration? config; }
                """
            )
        );
    }

    [Fact]
    public async Task ThePackageReferencesOfTheSdkAndOfAzureMonitorAreFoundInTheProject()
    {
        var app = App(
            "public class C { }",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Microsoft.ApplicationInsights.AspNetCore" Version="2.22.0" />
                <PackageReference Include="azure.monitor.opentelemetry.exporter" Version="1.4.0" />
                <PackageReference Update="Microsoft.ApplicationInsights" Version="2.22.0" />
                <PackageReference Include="OpenTelemetry.Exporter.OpenTelemetryProtocol" Version="1.12.0" />
              </ItemGroup>
            </Project>
            """
        );

        var finding = Assert.Single(await Find(RemovedTelemetryApis.ApplicationInsights, app));

        Assert.Equal(("v9.api.replaceApplicationInsights", FindingKind.Manual), (finding.Code, finding.Kind));
        Assert.Equal(
            [
                new Evidence(
                    AppPath.Parse(AppPaths.Project),
                    Symbol: "PackageReference Microsoft.ApplicationInsights.AspNetCore"
                ),
                new Evidence(
                    AppPath.Parse(AppPaths.Project),
                    Symbol: "PackageReference azure.monitor.opentelemetry.exporter"
                ),
            ],
            finding.Evidence
        );
    }

    [Fact]
    public async Task UseOtlpExporterIsFoundApartAndTheInitializerOfV8IsLeftToTheServiceTypes()
    {
        const string code = """
            using Altinn.App.Api.Infrastructure.Telemetry;

            public static class Setup
            {
                public static void Run(Services services)
                {
                    services.AddOpenTelemetry().UseOtlpExporter();
                    services.AddSingleton<CustomTelemetryInitializer>();
                }
            }
            """;

        Assert.Equal([At(7, "UseOtlpExporter")], await Places(RemovedTelemetryApis.OtlpExporter, code));
        Assert.Empty(await Places(RemovedTelemetryApis.ApplicationInsights, code));
        Assert.Equal(
            [At(8, "CustomTelemetryInitializer (implements ITelemetryInitializer)")],
            await Places(RemovedServiceApis.ServiceTypes, code)
        );
    }

    // Stands in for a migration that removes a name from the code, as the eFormidling registration does.
    private sealed class RemovingMigration(string name) : IMigration
    {
        string IMigration.Id => "test.remove";
        public string Name => "Remove a name";

        public void Define(MigrationBuilder migration)
        {
            var code = migration.Edits(V8Code.Files);
            migration.Runs(run =>
            {
                foreach (var file in run.Open(code))
                {
                    var text = file.Root.ToFullString().Replace($"new {name}()", "null", StringComparison.Ordinal);
                    file.Replace(Microsoft.CodeAnalysis.CSharp.SyntaxFactory.ParseCompilationUnit(text));
                }
            });
        }
    }
}
