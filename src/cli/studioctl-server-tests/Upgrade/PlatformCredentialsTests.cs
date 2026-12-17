using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

/// <summary>
/// The subscription key, the platform access token and JWTCookieAuthentication, which v8 brought to the app and v9
/// does not: <see cref="PlatformCredentialSettings"/>, <see cref="SubscriptionKeyHeaders"/>,
/// <see cref="AuthenticationPackageApis"/> and the detectors of <see cref="RemovedPlatformCredentialApis"/>.
/// </summary>
public sealed class PlatformCredentialsTests
{
    private const string Settings = "App/appsettings.json";
    private const string Path = "App/logic/Handler.cs";

    // What the migrations ask the compiler about: v8's PlatformSettings and General, and the packages' types.
    private static readonly Lazy<CSharpProject> _v8 = new(() =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                """
                namespace Altinn.App.Core.Configuration
                {
                    public class PlatformSettings { public string SubscriptionKey { get; set; } = ""; }
                }
                namespace Altinn.App.Core.Constants
                {
                    public static class General
                    {
                        public const string SubscriptionKeyHeaderName = "Ocp-Apim-Subscription-Key";
                        public const string EFormidlingAccessTokenHeaderName = "AltinnIntegrationPointToken";
                    }
                }
                """
            ),
            (
                "Altinn.Common.Authentication",
                """
                namespace AltinnCore.Authentication.Constants
                {
                    public static class AltinnCoreClaimTypes
                    {
                        public const string UserId = "urn:altinn:userid";
                        public const string PartyID = "urn:altinn:partyid";
                        public const string Developer = "urn:altinn:developer";
                    }
                }
                """
            )
        )
    );

    private static Evidence At(int line, string symbol, string path = Path) => new(AppPath.Parse(path), line, symbol);

    private static TestApp Code(string code) => TestApp.Empty().WithFile(Path, code);

    // --- Settings ---

    [Fact]
    public async Task TheSubscriptionKeyGoesWithTheSectionItLeavesEmpty()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Settings,
                """
                {
                  "AppSettings": { "OpenIdWellKnownEndpoint": "http://localhost" },
                  "PlatformSettings": {
                    "SubscriptionKey": "retrieved from environment at runtime"
                  }
                }
                """
            )
            .WithFile(
                "App/appsettings.Development.json",
                """{"PlatformSettings":{"ApiStorageEndpoint":"http://localhost/","SubscriptionKey":"key"},"AccessTokenSettings":{"AccessTokenSigningKeysFolder":"x"}}"""
            );

        var run = await UpgradeRun.Of(app, new PlatformCredentialSettings());

        Assert.Equal(
            """
            {
              "AppSettings": { "OpenIdWellKnownEndpoint": "http://localhost" }
            }
            """,
            run.Text(Settings)
        );
        Assert.Equal(
            """{"PlatformSettings":{"ApiStorageEndpoint":"http://localhost/"}}""",
            run.Text("App/appsettings.Development.json")
        );
        var findings = run.Step("app.platformCredentialSettings").Findings;
        Assert.Equal(
            [
                ("settings.review", "App/appsettings.Development.json", "PlatformSettings:SubscriptionKey"),
                ("settings.removed", "App/appsettings.Development.json", "AccessTokenSettings"),
                ("settings.removed", Settings, "PlatformSettings:SubscriptionKey"),
            ],
            findings.Select(finding => (finding.Code, finding.Evidence[0].Path.Value, finding.Evidence[0].Symbol ?? ""))
        );
        Assert.All(findings, finding => Assert.Equal(FindingKind.Changed, finding.Kind));
        Assert.Contains("platform proxy", findings[2].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SettingsWithoutTheKeyStayAsTheyAre()
    {
        const string text = """{"PlatformSettings":{"ApiStorageEndpoint":"http://localhost/"}}""";

        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(Settings, text), new PlatformCredentialSettings());

        Assert.Equal(text, run.Text(Settings));
        Assert.Empty(run.Step("app.platformCredentialSettings").Findings);
    }

    // --- Claim types and using directives ---

    [Fact]
    public async Task ClaimTypesMoveToAltinnClaimTypesAndTheUsingDirectiveFollows()
    {
        var run = await UpgradeRun.Of(
            Code(
                """
                using System.Security.Claims;
                using AltinnCore.Authentication.Constants;
                using AltinnCore.Authentication.Utils;

                public class Handler
                {
                    public string? Id(ClaimsPrincipal user) => user.FindFirst(AltinnCoreClaimTypes.UserId)?.Value;
                    public Claim Party(string id) => new(AltinnCore.Authentication.Constants.AltinnCoreClaimTypes.PartyID, id);
                }
                """
            ),
            new AuthenticationPackageApis()
        );

        Assert.Equal(
            """
            using System.Security.Claims;
            using Altinn.App.Core.Constants;

            public class Handler
            {
                public string? Id(ClaimsPrincipal user) => user.FindFirst(AltinnClaimTypes.UserId)?.Value;
                public Claim Party(string id) => new(AltinnClaimTypes.PartyId, id);
            }
            """,
            run.Text(Path)
        );
        var findings = run.Step("csharp.authenticationPackageApis").Findings;
        Assert.Equal(
            ["v9.csharp.altinnClaimTypes", "v9.csharp.authenticationPackageUsings"],
            findings.Select(finding => finding.Code)
        );
        Assert.Equal(
            [At(7, "AltinnCoreClaimTypes.UserId"), At(8, "AltinnCoreClaimTypes.PartyID")],
            findings[0].Evidence
        );
        Assert.Equal(
            [At(2, "using AltinnCore.Authentication.Constants"), At(3, "using AltinnCore.Authentication.Utils")],
            findings[1].Evidence
        );
    }

    [Fact]
    public async Task AClaimTypeIsWrittenWithItsNamespaceWhereAUsingDirectiveCouldMakeANameAmbiguous()
    {
        var run = await UpgradeRun.Of(
            Code(
                """
                using AltinnCore.Authentication.Constants;
                using Other;

                public class Handler { string a = AltinnCoreClaimTypes.UserId; string b = General.Name; }
                """
            ),
            new AuthenticationPackageApis()
        );

        Assert.Equal(
            """
            using Other;

            public class Handler { string a = Altinn.App.Core.Constants.AltinnClaimTypes.UserId; string b = General.Name; }
            """,
            run.Text(Path)
        );
    }

    [Fact]
    public async Task AFileThatImportsTheNamespaceGetsNoSecondUsingDirective()
    {
        var run = await UpgradeRun.Of(
            Code(
                """
                using Altinn.App.Core.Constants;
                using AltinnCore.Authentication.Constants;

                public class Handler { string a = AltinnCoreClaimTypes.UserId + General.AppTokenName; }
                """
            ),
            new AuthenticationPackageApis()
        );

        Assert.Equal(
            """
            using Altinn.App.Core.Constants;

            public class Handler { string a = AltinnClaimTypes.UserId + General.AppTokenName; }
            """,
            run.Text(Path)
        );
    }

    [Theory]
    // A claim type v9 has no constant for.
    [InlineData(
        "using AltinnCore.Authentication.Constants;\n\npublic class H { string a = AltinnCoreClaimTypes.Developer; }"
    )]
    // A type of the namespace that v9 does not have, which the Key Vault code uses.
    [InlineData("using AltinnCore.Authentication.Constants;\n\npublic class H { KeyVaultSettings? s; }")]
    // The app's own type of that name.
    [InlineData(
        "public class H { string a = AltinnCoreClaimTypes.UserId; }\npublic static class AltinnCoreClaimTypes { public const string UserId = \"u\"; }"
    )]
    // A name only in code a preprocessor condition leaves out.
    [InlineData(
        "using AltinnCore.Authentication.Utils;\n\npublic class H {\n#if NEVER\n    string t = JwtTokenUtil.GetTokenFromContext(null, \"c\");\n#endif\n}"
    )]
    // A global using, for code elsewhere.
    [InlineData("global using AltinnCore.Authentication.JwtCookie;")]
    public async Task CodeThatStillNeedsThePackageIsLeftForAPerson(string code)
    {
        var run = await UpgradeRun.Of(Code(code), new AuthenticationPackageApis());

        Assert.Equal(code, run.Text(Path));
        Assert.Empty(run.Step("csharp.authenticationPackageApis").Findings);
    }

    [Fact]
    public async Task OnlyTheUnusedUsingDirectivesOfAccessTokenClientGo()
    {
        var run = await UpgradeRun.Of(
            Code(
                """
                using Altinn.Common.AccessTokenClient.Configuration;
                using Altinn.Common.AccessTokenClient.Services;

                public class Handler { IAccessTokenGenerator? generator; }
                """
            ),
            new AuthenticationPackageApis()
        );

        Assert.Equal(
            """
            using Altinn.Common.AccessTokenClient.Services;

            public class Handler { IAccessTokenGenerator? generator; }
            """,
            run.Text(Path)
        );
    }

    // --- Subscription key headers ---

    private const string HeaderCode = """
        using System.Net.Http;
        using Altinn.App.Core.Configuration;
        using Altinn.App.Core.Constants;

        public class Client
        {
            public Client(HttpClient client, PlatformSettings settings, Mine mine, HttpRequestMessage request)
            {
                client.DefaultRequestHeaders.Add(General.SubscriptionKeyHeaderName, settings.SubscriptionKey);
                request.Headers.TryAddWithoutValidation("ocp-apim-subscription-key", settings.SubscriptionKey);
                client.DefaultRequestHeaders.Add("Ocp-Apim-Subscription-Key", mine.SubscriptionKey);
                // The platform's key.
                client.DefaultRequestHeaders.Add(General.SubscriptionKeyHeaderName, settings.SubscriptionKey);
            }
        }

        public class Mine { public string SubscriptionKey { get; set; } = ""; }
        """;

    [Fact]
    public async Task TheStatementsThatAddThePlatformsKeyGoAndAKeyOfTheAppsOwnStays()
    {
        var run = await UpgradeRun.Of(
            V8App.Snapshot(Code(HeaderCode), compiled: true, () => _v8.Value),
            new SubscriptionKeyHeaders()
        );

        Assert.Equal(
            """
            using System.Net.Http;
            using Altinn.App.Core.Configuration;
            using Altinn.App.Core.Constants;

            public class Client
            {
                public Client(HttpClient client, PlatformSettings settings, Mine mine, HttpRequestMessage request)
                {
                    client.DefaultRequestHeaders.Add("Ocp-Apim-Subscription-Key", mine.SubscriptionKey);
                    // The platform's key.
                    client.DefaultRequestHeaders.Add(General.SubscriptionKeyHeaderName, settings.SubscriptionKey);
                }
            }

            public class Mine { public string SubscriptionKey { get; set; } = ""; }
            """,
            run.Text(Path)
        );
        var finding = Assert.Single(run.Step("csharp.subscriptionKeyHeaders").Findings);
        Assert.Equal(FindingKind.Changed, finding.Kind);
        Assert.Equal([9, 10], finding.Evidence.Select(evidence => evidence.Line));
    }

    [Fact]
    public async Task WithoutTheProjectNoHeaderIsRemoved()
    {
        var run = await UpgradeRun.Of(
            V8App.Snapshot(Code(HeaderCode), compiled: false, () => _v8.Value),
            new SubscriptionKeyHeaders()
        );

        Assert.Equal(HeaderCode, run.Text(Path));
        Assert.Empty(run.Step("csharp.subscriptionKeyHeaders").Findings);
    }

    // --- What is left for a person ---

    private static async Task<IReadOnlyList<Evidence>> Left(
        RemovedApi detector,
        TestApp app,
        bool compiled,
        params IMigration[] before
    )
    {
        var run = await UpgradeRun.Of(
            V8App.Snapshot(app, compiled, () => _v8.Value),
            [.. before, new RemovedApis(detector)]
        );
        return [.. run.Step("csharp.removedApis").Findings.SelectMany(finding => finding.Evidence)];
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheSubscriptionKeyLeftIsFoundAsTheLibrarysWithTheProjectAndByNameWithout(bool compiled)
    {
        var app = Code(HeaderCode);

        var left = await Left(
            RemovedPlatformCredentialApis.SubscriptionKey,
            app,
            compiled,
            new SubscriptionKeyHeaders()
        );

        Assert.Equal(
            compiled
                ? [At(11, "SubscriptionKey"), At(11, "SubscriptionKeyHeaderName")]
                :
                [
                    At(9, "SubscriptionKey"),
                    At(9, "SubscriptionKeyHeaderName"),
                    At(10, "SubscriptionKey"),
                    At(11, "SubscriptionKey"),
                    At(13, "SubscriptionKey"),
                    At(13, "SubscriptionKeyHeaderName"),
                ],
            left
        );
    }

    [Fact]
    public async Task ThePlatformAccessTokenIsFoundInTheCodeAndTheProject()
    {
        var app = Code(
                """
                using Altinn.Common.AccessTokenClient.Services;

                public class Client(IAccessTokenGenerator generator)
                {
                    public void Send(System.Net.Http.HttpRequestMessage request) =>
                        request.Headers.Add("PlatformAccessToken", generator.GenerateAccessToken("ttd", "app"));
                }
                """
            )
            .WithFile(
                AppPaths.Project,
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <ItemGroup><PackageReference Include="Altinn.Common.AccessTokenClient" Version="1.1.5" /></ItemGroup>
                </Project>
                """
            );

        var left = await Left(RemovedPlatformCredentialApis.AccessToken, app, compiled: false);

        Assert.Equal(
            [
                new Evidence(AppPath.Parse(AppPaths.Project), 0, "PackageReference Altinn.Common.AccessTokenClient"),
                At(1, "using Altinn.Common.AccessTokenClient.Services"),
                At(3, "IAccessTokenGenerator"),
                At(6, "PlatformAccessToken"),
            ],
            left
        );
    }

    [Fact]
    public async Task WhatTheRewriteLeavesOfJwtCookieAuthenticationIsFound()
    {
        var app = Code(
            """
            using AltinnCore.Authentication.Constants;
            using AltinnCore.Authentication.JwtCookie;
            using AltinnCore.Authentication.Utils;

            public class Setup
            {
                string id = AltinnCoreClaimTypes.UserId;
                string developer = AltinnCoreClaimTypes.Developer;
                public void Add(Services services) => services.AddAuthentication().AddJwtCookie(o => { });
                public string Token(object context) => JwtTokenUtil.GetTokenFromContext(context, "c");
            }
            """
        );

        var left = await Left(
            RemovedPlatformCredentialApis.AuthenticationPackage,
            app,
            compiled: false,
            new AuthenticationPackageApis()
        );

        Assert.Equal(
            // The rewrite of the user id claim type added a using directive at the top.
            [
                At(2, "using AltinnCore.Authentication.Constants"),
                At(3, "using AltinnCore.Authentication.JwtCookie"),
                At(4, "using AltinnCore.Authentication.Utils"),
                At(9, "AltinnCoreClaimTypes"),
                At(10, "AddJwtCookie"),
                At(11, "GetTokenFromContext"),
                At(11, "JwtTokenUtil"),
            ],
            left
        );
    }
}
