using System.Text.Json;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class MaskinportenSettingsSectionTests
{
    private const string Command = "studioctl app maskinporten set";

    private static async Task<UpgradeStep> Inspect(TestApp app) =>
        (await UpgradeRun.Of(app, new MaskinportenSettingsSection())).Step("app.maskinportenSettingsSection");

    private static IReadOnlyList<string> Warnings(UpgradeStep step) =>
        [.. step.Findings.Where(f => f.Kind == FindingKind.Warning).Select(f => f.Message)];

    private static IReadOnlyList<string> ScopeRows(UpgradeStep step) =>
        [
            .. step
                .Findings.Where(f =>
                    f.Kind == FindingKind.Warning
                    && f.Code == "maskinporten.reviewScopes"
                    && !f.Message.EndsWith("Scopes found:", StringComparison.Ordinal)
                )
                .Select(f => f.Message),
        ];

    // --- scope inventory -------------------------------------------------------------------------

    [Fact]
    public async Task NoMaskinportenUsage_ReportsNothing()
    {
        var step = await Inspect(TestApp.Empty().WithFile("App/Program.cs", "services.AddControllers();"));

        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Empty(step.Findings);
    }

    [Fact]
    public async Task UseMaskinportenAuthorization_ListsEveryScopeLiteral()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/Program.cs",
                """
                services
                    .AddHttpClient<MyClient>()
                    .UseMaskinportenAuthorization("my:scope.read", "my:scope.write");
                """
            );

        var rows = ScopeRows(await Inspect(app));

        Assert.Contains(rows, row => row.StartsWith("my:scope.read - ", StringComparison.Ordinal));
        Assert.Contains(rows, row => row.StartsWith("my:scope.write - ", StringComparison.Ordinal));
        Assert.Contains(rows, row => row.Contains("Program.cs:3", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UseMaskinportenAltinnAuthorization_IsHarvestedToo()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/Program.cs",
                """builder.UseMaskinportenAltinnAuthorization("altinn:correspondence.write");"""
            );

        Assert.Contains(
            ScopeRows(await Inspect(app)),
            row => row.StartsWith("altinn:correspondence.write - ", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task TokenRequestInitializer_ScopesAreHarvested()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/Program.cs",
                """
                builder.UseMaskinportenAuthorization(
                    new MaskinportenTokenRequest { Scopes = ["my:request.scope"] }
                );
                """
            );

        Assert.Contains(
            ScopeRows(await Inspect(app)),
            row => row.StartsWith("my:request.scope - ", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task TokenRequestInitializer_DoesNotMistakeAMethodArgumentForAScope()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/Program.cs",
                """
                builder.UseMaskinportenAuthorization(
                    new MaskinportenTokenRequest { Scopes = LoadScopes("Maskinporten:Scopes") }
                );
                """
            );

        var step = await Inspect(app);

        Assert.DoesNotContain(
            ScopeRows(step),
            row => row.StartsWith("Maskinporten:Scopes - ", StringComparison.Ordinal)
        );
        var finding = Assert.Single(step.Findings);
        Assert.Equal("maskinporten.identifyScopes", finding.Code);
        Assert.Equal(FindingKind.Manual, finding.Kind);
    }

    [Fact]
    public async Task TokenRequestInitializer_ReadsAnArrayCreationToo()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/Program.cs",
                """
                builder.UseMaskinportenAuthorization(
                    new MaskinportenTokenRequest { Scopes = new[] { "my:array.scope" } }
                );
                """
            );

        Assert.Contains(
            ScopeRows(await Inspect(app)),
            row => row.StartsWith("my:array.scope - ", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task ScopesPassedAsAVariable_StillWarnThatTheyExist()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/Program.cs",
                """
                builder.UseMaskinportenAuthorization(scopeFromConfiguration);
                builder.UseMaskinportenAltinnAuthorization(otherScope);
                """
            );

        var step = await Inspect(app);

        Assert.Equal(StepStatus.Manual, step.Status);
        var action = Assert.Single(step.Findings);
        Assert.Equal("maskinporten.identifyScopes", action.Code);
        Assert.Equal(FindingKind.Manual, action.Kind);
        Assert.Equal(
            [
                new Evidence(AppPath.Parse("App/Program.cs"), 1, "UseMaskinportenAuthorization"),
                new Evidence(AppPath.Parse("App/Program.cs"), 2, "UseMaskinportenAltinnAuthorization"),
            ],
            action.Evidence
        );
        Assert.Contains("written as literals", action.Message, StringComparison.Ordinal);
        Assert.Contains("Velg scopes fra Maskinporten", action.Message, StringComparison.Ordinal);
        Assert.Contains(Command, action.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExternalPackageDefaultSection_ScopesAreNotClaimedForTheAppClients()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/appsettings.json",
                """
                {
                  "MaskinportenSettings": {
                    "Environment": "test",
                    "ClientId": "abc",
                    "EncodedJwk": "xyz",
                    "Scope": "someone:elses.scope"
                  }
                }
                """
            );

        Assert.Empty((await Inspect(app)).Findings);
    }

    [Fact]
    public async Task FiksRegistration_InfersTheFiksScope()
    {
        var app = TestApp.Empty().WithFile("App/Program.cs", "services.AddFiksArkiv();\nservices.AddFiksIOClient();");

        var rows = ScopeRows(await Inspect(app));

        Assert.Contains(rows, row => row.StartsWith("ks:fiks - ", StringComparison.Ordinal));
        Assert.Contains(rows, row => row.Contains("AddFiksArkiv", StringComparison.Ordinal));
        Assert.Contains(rows, row => row.Contains("AddFiksIOClient", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FiksServiceTask_InfersTheFiksScopeWithoutAnyCSharp()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Process,
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <bpmn:definitions xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL"
                                  xmlns:altinn="http://altinn.no/process">
                  <bpmn:process id="p">
                    <bpmn:serviceTask id="Task_Archive">
                      <bpmn:extensionElements>
                        <altinn:taskExtension>
                          <altinn:taskType>fiksArkiv</altinn:taskType>
                        </altinn:taskExtension>
                      </bpmn:extensionElements>
                    </bpmn:serviceTask>
                    <bpmn:serviceTask id="Task_Resend">
                      <bpmn:extensionElements>
                        <altinn:taskExtension>
                          <altinn:taskType>fiksArkiv</altinn:taskType>
                        </altinn:taskExtension>
                      </bpmn:extensionElements>
                    </bpmn:serviceTask>
                  </bpmn:process>
                </bpmn:definitions>
                """
            );

        var step = await Inspect(app);

        Assert.All(step.Findings, f => Assert.Equal("maskinporten.reviewScopes", f.Code));
        var scopeFinding = Assert.Single(
            step.Findings,
            f => f.Message.StartsWith("ks:fiks - ", StringComparison.Ordinal)
        );
        Assert.Equal(["Task_Archive", "Task_Resend"], scopeFinding.Evidence.Select(site => site.Symbol));
        Assert.All(scopeFinding.Evidence, site => Assert.Equal(AppPath.Parse(AppPaths.Process), site.Path));
    }

    [Fact]
    public async Task CorrespondenceClient_InfersTheCorrespondenceScope()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/logic/Sender.cs",
                """
                public class Sender
                {
                    private readonly ICorrespondenceClient _client;
                }
                """
            );

        Assert.Contains(
            ScopeRows(await Inspect(app)),
            row => row.StartsWith("altinn:correspondence.write - ", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task ServiceOwnerScopes_AreNeverReported()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/Program.cs",
                """
                builder.UseMaskinportenAuthorization(
                    "altinn:serviceowner",
                    "altinn:serviceowner/instances.read",
                    "altinn:serviceowner/instances.write",
                    "my:real.scope"
                );
                """
            );

        var rows = ScopeRows(await Inspect(app));

        Assert.Contains(rows, row => row.StartsWith("my:real.scope - ", StringComparison.Ordinal));
        Assert.DoesNotContain(rows, row => row.StartsWith("altinn:serviceowner", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ScopeNamedLikeServiceOwnerButDistinct_IsStillReported()
    {
        var app = TestApp
            .Empty()
            .WithFile("App/Program.cs", """builder.UseMaskinportenAuthorization("altinn:serviceownerships.read");""");

        Assert.Contains(
            ScopeRows(await Inspect(app)),
            row => row.StartsWith("altinn:serviceownerships.read - ", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task ConfiguredScope_IsEchoedBeforeTheSectionIsDeleted()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/appsettings.json",
                """
                {
                  "MyApp--MaskinportenSettings": {
                    "clientId": "abc",
                    "jwkBase64": "xyz",
                    "Scope": "ks:fiks my:legacy.scope"
                  }
                }
                """
            );

        var rows = ScopeRows(await Inspect(app));

        Assert.Contains(rows, row => row.StartsWith("ks:fiks - ", StringComparison.Ordinal));
        Assert.Contains(rows, row => row.StartsWith("my:legacy.scope - ", StringComparison.Ordinal));
        Assert.Contains(rows, row => row.Contains("appsettings.json", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ConfiguredScopeArray_IsHarvestedToo()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/appsettings.json",
                """
                {
                  "MaskinportenSettings": {
                    "clientId": "abc",
                    "jwkBase64": "xyz",
                    "Scope": ["ks:fiks", "my:second.scope, my:third.scope"]
                  }
                }
                """
            );

        var rows = ScopeRows(await Inspect(app));

        Assert.Contains(rows, row => row.StartsWith("ks:fiks - ", StringComparison.Ordinal));
        Assert.Contains(rows, row => row.StartsWith("my:second.scope - ", StringComparison.Ordinal));
        Assert.Contains(rows, row => row.StartsWith("my:third.scope - ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ScopeKeyOutsideAMaskinportenSection_IsNotClaimed()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/appsettings.json",
                """
                {
                  "SomeOtherApi": { "Scope": "not-a-maskinporten-scope" }
                }
                """
            );

        Assert.Empty((await Inspect(app)).Findings);
    }

    [Fact]
    public async Task AnyFinding_CarriesBothClientsAndTheIncompletenessCaveat()
    {
        var app = TestApp.Empty().WithFile("App/Program.cs", """builder.UseMaskinportenAuthorization("my:scope");""");

        var warnings = Warnings(await Inspect(app));

        Assert.Contains(warnings, w => w.Contains("one Maskinporten identity", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("scopes per client registration", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains(Command, StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("Velg scopes fra Maskinporten", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("is not listed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MultipleSources_KeepLocalValuesPrivateAndRenderEachGrantOnce()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/Program.cs",
                """
                services.ConfigureMaskinportenClient("private-section");
                builder.UseMaskinportenAuthorization("private-scope", "private-scope");
                """
            )
            .WithFile(
                "App/appsettings.json",
                """
                {
                  "private-section": { "Scope": "private-scope" },
                  "old": { "jwkBase64": "private-value" }
                }
                """
            );

        var step = await Inspect(app);

        Assert.Equal(
            ["maskinporten.boundSections", "maskinporten.unboundSections", "maskinporten.reviewScopes"],
            step.Findings.Select(finding => finding.Code).Distinct()
        );
        var scopeFinding = Assert.Single(
            step.Findings,
            f =>
                f.Code == "maskinporten.reviewScopes"
                && f.Message.StartsWith("private-scope - ", StringComparison.Ordinal)
        );
        Assert.Equal(
            [
                new Evidence(AppPath.Parse("App/Program.cs"), 2, "UseMaskinportenAuthorization"),
                new Evidence(AppPath.Parse("App/appsettings.json"), 0, "Scope"),
            ],
            scopeFinding.Evidence
        );
        Assert.Single(Warnings(step), text => text.StartsWith("private-scope - ", StringComparison.Ordinal));
        Assert.DoesNotContain("private-value", JsonSerializer.Serialize(step.Findings), StringComparison.Ordinal);
        Assert.DoesNotContain(Warnings(step), text => text.Contains("private-value", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SameScopeFromTwoSources_IsOneRowWithBothEvidences()
    {
        var app = TestApp
            .Empty()
            .WithFile("App/Program.cs", "services.AddFiksArkiv();")
            .WithFile(
                "App/appsettings.json",
                """
                {
                  "MaskinportenSettings": { "clientId": "abc", "jwkBase64": "xyz", "Scope": "ks:fiks" }
                }
                """
            );

        var fiksRows = ScopeRows(await Inspect(app))
            .Where(row => row.StartsWith("ks:fiks - ", StringComparison.Ordinal))
            .ToList();

        var row = Assert.Single(fiksRows);
        Assert.Contains("AddFiksArkiv", row, StringComparison.Ordinal);
        Assert.Contains("appsettings.json", row, StringComparison.Ordinal);
    }

    // --- settings section detection --------------------------------------------------------------

    [Fact]
    public async Task DefaultSection_BuiltInShape_IsReportedWithTheCommand()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/appsettings.json",
                """
                {
                  "MaskinportenSettings": {
                    "authority": "https://test.maskinporten.no/",
                    "clientId": "some-client-id",
                    "jwkBase64": "eyJraWQiOiJ0ZXN0In0="
                  }
                }
                """
            );

        var warnings = Warnings(await Inspect(app));

        Assert.Contains(
            warnings,
            w =>
                w.Contains("which v9 never reads", StringComparison.Ordinal)
                && w.Contains(Command, StringComparison.Ordinal)
        );
        Assert.Contains(warnings, w => w.Contains("appsettings.json: MaskinportenSettings", StringComparison.Ordinal));
        Assert.DoesNotContain(warnings, w => w.Contains("look like credentials", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DefaultSection_WithOnlyAuthority_IsReported()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/appsettings.json",
                """{ "MaskinportenSettings": { "authority": "https://test.maskinporten.no/" } }"""
            );

        Assert.Contains(
            Warnings(await Inspect(app)),
            w => w.Contains("appsettings.json: MaskinportenSettings", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task DevelopmentSettingsAndSiblingProjectSettings_AreReportedToo()
    {
        var app = TestApp
            .Empty()
            .WithFile("App/appsettings.json", """{ "Logging": {} }""")
            .WithFile(
                "App/appsettings.Development.json",
                """{ "MaskinportenSettings": { "clientId": "dev-client", "authority": "https://test.maskinporten.no/" } }"""
            )
            .WithFile(
                "App.MockApi/appsettings.json",
                """{ "MaskinportenSettings": { "clientId": "mock-client", "authority": "https://test.maskinporten.no/" } }"""
            );

        var warnings = Warnings(await Inspect(app));

        Assert.Contains(
            warnings,
            w => w.Contains("App/appsettings.Development.json: MaskinportenSettings", StringComparison.Ordinal)
        );
        Assert.Contains(
            warnings,
            w => w.Contains("App.MockApi/appsettings.json: MaskinportenSettings", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(warnings, w => w.Contains("App/appsettings.json:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DefaultSectionNameMatchIsCaseInsensitive()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/appsettings.json",
                """{ "maskinportensettings": { "clientId": "x", "authority": "https://test.maskinporten.no/" } }"""
            );

        Assert.NotEmpty(Warnings(await Inspect(app)));
    }

    [Fact]
    public async Task DefaultSection_ExternalPackageShape_ReportsNothing()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/appsettings.json",
                """
                {
                  "MaskinportenSettings": {
                    "ClientId": "some-client-id",
                    "Environment": "test",
                    "Scope": "altinn:serviceowner/instances.read",
                    "EncodedJwk": "eyJraWQiOiJ0ZXN0In0="
                  }
                }
                """
            );

        Assert.Empty((await Inspect(app)).Findings);
    }

    [Fact]
    public async Task DefaultSection_CertificateBasedExternalShape_ReportsNothing()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/appsettings.json",
                """
                {
                  "MaskinportenSettings": {
                    "ClientId": "some-client-id",
                    "Environment": "prod",
                    "CertificatePkcs12Path": "/certs/client.p12"
                  }
                }
                """
            );

        Assert.Empty((await Inspect(app)).Findings);
    }

    [Fact]
    public async Task DefaultSection_BuiltInKeyBesideExternalKeys_IsStillReported()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/appsettings.json",
                """
                {
                  "MaskinportenSettings": {
                    "clientId": "x",
                    "Scope": "altinn:serviceowner/instances.read",
                    "jwkBase64": "eyJraWQiOiJ0ZXN0In0="
                  }
                }
                """
            );

        Assert.Contains(
            Warnings(await Inspect(app)),
            w => w.Contains("appsettings.json: MaskinportenSettings", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task SectionNamedInTheCode_IsReportedWithItsPath()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/Program.cs",
                """
                void RegisterCustomAppServices(IServiceCollection services, IConfiguration config, IWebHostEnvironment env)
                {
                    services.ConfigureMaskinportenClient("my-app--MaskinportenSettings");
                }
                """
            )
            .WithFile(
                "App/appsettings.Development.json",
                """
                {
                  "my-app--MaskinportenSettings": {
                    "authority": "https://test.maskinporten.no/",
                    "clientId": "dev-client"
                  }
                }
                """
            );

        var step = await Inspect(app);

        Assert.Equal(2, step.Findings.Count);
        Assert.All(step.Findings, f => Assert.Equal("maskinporten.boundSections", f.Code));
        var sectionSite = Assert.Single(step.Findings[1].Evidence);
        Assert.Equal(AppPath.Parse("App/appsettings.Development.json"), sectionSite.Path);
        Assert.Equal("my-app--MaskinportenSettings", sectionSite.Symbol);
        Assert.Contains(
            Warnings(step),
            w => w.Contains("appsettings.Development.json: my-app--MaskinportenSettings", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(Warnings(step), w => w.Contains("look like credentials", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NestedSectionPath_IsResolved()
    {
        var app = TestApp
            .Empty()
            .WithFile("App/Program.cs", """services.ConfigureMaskinportenClient("integrations:fiks:maskinporten");""")
            .WithFile(
                "App/appsettings.json",
                """
                {
                  "Integrations": {
                    "Fiks": {
                      "Maskinporten": { "authority": "https://test.maskinporten.no/", "clientId": "fiks-client" }
                    }
                  }
                }
                """
            );

        Assert.Contains(
            Warnings(await Inspect(app)),
            w => w.Contains("appsettings.json: Integrations:Fiks:Maskinporten", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task FlattenedPrefixKey_IsResolved()
    {
        var app = TestApp
            .Empty()
            .WithFile("App/Program.cs", """services.ConfigureMaskinportenClient("Integrations:Fiks:Maskinporten");""")
            .WithFile(
                "App/appsettings.json",
                """
                {
                  "Integrations:Fiks": {
                    "Maskinporten": { "authority": "https://test.maskinporten.no/", "clientId": "fiks-client" }
                  }
                }
                """
            );

        Assert.Contains(
            Warnings(await Inspect(app)),
            w => w.Contains("appsettings.json: Integrations:Fiks:Maskinporten", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task NamedSection_WithExternalShape_IsStillReported()
    {
        var app = TestApp
            .Empty()
            .WithFile("App/Program.cs", """services.ConfigureMaskinportenClient("my-client");""")
            .WithFile(
                "App/appsettings.json",
                """{ "my-client": { "ClientId": "x", "Environment": "test", "EncodedJwk": "eyJraWQiOiJ0ZXN0In0=" } }"""
            );

        Assert.Contains(
            Warnings(await Inspect(app)),
            w => w.Contains("appsettings.json: my-client", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task NamedSection_AbsentFromTheFiles_ReportsNothing()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/Program.cs",
                """services.ConfigureMaskinportenClient("KeyVault:Only:MaskinportenSettings");"""
            )
            .WithFile("App/appsettings.json", """{ "Logging": {} }""");

        Assert.Empty((await Inspect(app)).Findings);
    }

    [Fact]
    public async Task UnboundObjectWithABuiltInKey_IsAdvisedAsLeftover()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/appsettings.json",
                """{ "old-reporting": { "clientId": "old-client", "jwkBase64": "eyJraWQiOiJ0ZXN0In0=" } }"""
            );

        var warnings = Warnings(await Inspect(app));

        Assert.Contains(warnings, w => w.Contains("look like credentials", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("appsettings.json: old-reporting", StringComparison.Ordinal));
        Assert.DoesNotContain(warnings, w => w.Contains("which v9 never reads", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UnboundAuthorityUnderAMaskinportenName_IsAdvisedAsLeftover()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/appsettings.json",
                """
                {
                  "Integrations": {
                    "MaskinportenReporting": { "authority": "https://maskinporten.no/", "clientId": "rep-client" }
                  }
                }
                """
            );

        Assert.Contains(
            Warnings(await Inspect(app)),
            w => w.Contains("appsettings.json: Integrations:MaskinportenReporting", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task OpenIdConnectOptions_AreNotMistakenForMaskinporten()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/appsettings.json",
                """
                {
                  "Authentication": {
                    "Authority": "https://login.microsoftonline.com/common/v2.0",
                    "ClientId": "11111111-2222-3333-4444-555555555555",
                    "ClientSecret": "not-a-jwk"
                  }
                }
                """
            );

        Assert.Empty((await Inspect(app)).Findings);
    }

    [Fact]
    public async Task UnboundObjectWithBuiltInKeyBesideExternalKeys_IsAdvisedAsLeftover()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/appsettings.json",
                """{ "reporting": { "clientId": "x", "Scope": "s", "jwkBase64": "eyJraWQiOiJ0ZXN0In0=" } }"""
            );

        Assert.Contains(
            Warnings(await Inspect(app)),
            w => w.Contains("appsettings.json: reporting", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task UnboundObjectWithExternalKeys_IsNotReportedAsDeadSection()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/appsettings.json",
                """{ "reporting": { "ClientId": "x", "Environment": "test", "EncodedJwk": "eyJraWQiOiJ0ZXN0In0=", "Scope": "s" } }"""
            );

        var step = await Inspect(app);

        Assert.DoesNotContain(
            step.Findings,
            f => f.Code is "maskinporten.boundSections" or "maskinporten.unboundSections"
        );
        // Parity with the old inventory: only the default MaskinportenSettings section exempts external-shaped scopes.
        Assert.Contains(ScopeRows(step), row => row.StartsWith("s - ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeadSection_DoesNotBlockTheUpgrade()
    {
        var app = TestApp
            .Empty()
            .WithFile("App/appsettings.json", """{ "MaskinportenSettings": { "clientId": "some-client-id" } }""");

        var step = await Inspect(app);

        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.NotEmpty(Warnings(step));
        Assert.DoesNotContain(step.Findings, f => f.Kind == FindingKind.Manual);
    }

    [Fact]
    public async Task VendoredDependencySettings_AreIgnored()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/ui/node_modules/some-pkg/appsettings.json",
                """{ "MaskinportenSettings": { "clientId": "some-client-id", "jwkBase64": "eyJraWQiOiJ0ZXN0In0=" } }"""
            );

        Assert.Empty((await Inspect(app)).Findings);
    }

    [Fact]
    public async Task NoMaskinportenConfiguration_ReportsNothing()
    {
        var app = TestApp
            .Empty()
            .WithFile("App/appsettings.json", """{ "Logging": { "LogLevel": { "Default": "Information" } } }""");

        Assert.Empty((await Inspect(app)).Findings);
    }

    [Fact]
    public async Task AppSettingsWithCommentsAndTrailingCommas_IsStillParsed()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/appsettings.json",
                """
                {
                  // credentials for our reporting integration
                  "MaskinportenSettings": {
                    "clientId": "some-client-id",
                  },
                }
                """
            );

        Assert.NotEmpty(Warnings(await Inspect(app)));
    }

    // --- wiring and boundary with RemovedMaskinportenApis ----------------------------------------

    [Fact]
    public async Task RegisteredAfterServiceTaskElementsAndBeforeSettingsAndComplementsRemovedApis()
    {
        var migrations = new V8ToV9Upgrade()
            .Migrations(UpgradeRun.Snapshot(TestApp.Empty()).Description)
            .Select(migration => migration.Id)
            .ToList();

        var serviceTasks = migrations.IndexOf("app.serviceTaskElements");
        var maskinporten = migrations.IndexOf("app.maskinportenSettingsSection");
        var settings = migrations.IndexOf("app.settings");

        Assert.True(serviceTasks >= 0 && maskinporten > serviceTasks);
        Assert.True(settings > maskinporten);

        // A v8 bpmn:task with fiksArkiv is promoted to serviceTask before MaskinportenSettingsSection reads it,
        // and RemovedApis reports the C# override call while MaskinportenSettingsSection reports the section & scopes.
        var app = TestApp
            .Empty()
            .WithFile("App/Program.cs", """services.AddFiksArkiv().WithMaskinportenConfig("MyOwnMaskinporten");""")
            .WithFile(
                "App/appsettings.json",
                """{ "MyOwnMaskinporten": { "authority": "https://test.maskinporten.no/", "clientId": "abc" } }"""
            )
            .WithFile(
                AppPaths.Process,
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <bpmn:definitions xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL"
                                  xmlns:altinn="http://altinn.no/process">
                  <bpmn:process id="p">
                    <bpmn:task id="Task_Archive">
                      <bpmn:extensionElements>
                        <altinn:taskExtension>
                          <altinn:taskType>fiksArkiv</altinn:taskType>
                        </altinn:taskExtension>
                      </bpmn:extensionElements>
                    </bpmn:task>
                  </bpmn:process>
                </bpmn:definitions>
                """
            );

        var run = await UpgradeRun.Of(
            app,
            new RemovedApis(RemovedMaskinportenApis.ClientOverride),
            new ServiceTaskElements(),
            new MaskinportenSettingsSection()
        );

        var apiStep = run.Step("csharp.removedApis");
        Assert.Single(apiStep.Findings, f => f.Code == "v9.api.removeClientOverride");

        var settingsStep = run.Step("app.maskinportenSettingsSection");
        Assert.DoesNotContain(settingsStep.Findings, f => f.Code == "v9.api.removeClientOverride");
        Assert.Contains(settingsStep.Findings, f => f.Code == "maskinporten.boundSections");
        var fiksFinding = Assert.Single(
            settingsStep.Findings,
            f => f.Code == "maskinporten.reviewScopes" && f.Message.StartsWith("ks:fiks - ", StringComparison.Ordinal)
        );
        Assert.Contains(fiksFinding.Evidence, e => e.Symbol == "AddFiksArkiv");
        Assert.Contains(fiksFinding.Evidence, e => e.Symbol == "Task_Archive");

        // Quiet app stays quiet across both RemovedApis and MaskinportenSettingsSection.
        var quiet = TestApp
            .Empty()
            .WithFile("App/logic/MyService.cs", "public class MyService { }")
            .WithFile("App/appsettings.json", """{ "Logging": { "LogLevel": { "Default": "Information" } } }""");

        var quietRun = await UpgradeRun.Of(quiet, new RemovedApis(), new MaskinportenSettingsSection());
        Assert.Empty(quietRun.Step("csharp.removedApis").Findings);
        Assert.Empty(quietRun.Step("app.maskinportenSettingsSection").Findings);
    }
}
