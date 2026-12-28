using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

/// <summary>
/// The subscription key, the platform access token and JWTCookieAuthentication, which v8 brought to the app and v9
/// does not: <see cref="PlatformCredentialSettings"/>, <see cref="SubscriptionKeyHeaders"/>,
/// <see cref="AuthenticationPackageUsings"/> and the detectors of <see cref="RemovedPlatformCredentialApis"/>.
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
        Assert.Equal([true, false, false], findings.Select(finding => finding.NeedsReview));
    }

    [Fact]
    public async Task SettingsWithoutTheKeyStayAsTheyAre()
    {
        const string text = """{"PlatformSettings":{"ApiStorageEndpoint":"http://localhost/"}}""";

        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(Settings, text), new PlatformCredentialSettings());

        Assert.Equal(text, run.Text(Settings));
        Assert.Empty(run.Step("app.platformCredentialSettings").Findings);
    }

    // --- Using directives ---

    [Fact]
    public async Task AUsingDirectiveGoesWhenNothingInTheFileUsesItsNamespace()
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
                }
                """
            ),
            new AuthenticationPackageUsings()
        );

        Assert.Equal(
            """
            using System.Security.Claims;
            using AltinnCore.Authentication.Constants;

            public class Handler
            {
                public string? Id(ClaimsPrincipal user) => user.FindFirst(AltinnCoreClaimTypes.UserId)?.Value;
            }
            """,
            run.Text(Path)
        );
        var finding = Assert.Single(run.Step("csharp.authenticationPackageUsings").Findings);
        Assert.Equal("v9.csharp.authenticationPackageUsings", finding.Code);
        Assert.Equal([At(3, "using AltinnCore.Authentication.Utils")], finding.Evidence);
    }

    [Theory]
    // A claim type, which the upgrade does not rewrite.
    [InlineData(
        "using AltinnCore.Authentication.Constants;\n\npublic class H { string a = AltinnCoreClaimTypes.UserId; }"
    )]
    // A type of the namespace, which the Key Vault code uses.
    [InlineData("using AltinnCore.Authentication.Constants;\n\npublic class H { KeyVaultSettings? s; }")]
    // A name only in code a preprocessor condition leaves out.
    [InlineData(
        "using AltinnCore.Authentication.Utils;\n\npublic class H {\n#if NEVER\n    string t = JwtTokenUtil.GetTokenFromContext(null, \"c\");\n#endif\n}"
    )]
    // A global using, for code elsewhere.
    [InlineData("global using AltinnCore.Authentication.JwtCookie;")]
    public async Task CodeThatStillNeedsThePackageIsLeftForAPerson(string code)
    {
        var run = await UpgradeRun.Of(Code(code), new AuthenticationPackageUsings());

        Assert.Equal(code, run.Text(Path));
        Assert.Empty(run.Step("csharp.authenticationPackageUsings").Findings);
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
            new AuthenticationPackageUsings()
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
    public async Task ARemovedHeaderLeavesTheDirectivesAroundItBalanced()
    {
        const string code = """
            using System.Net.Http;
            using Altinn.App.Core.Configuration;
            using Altinn.App.Core.Constants;

            public class Client
            {
                public Client(HttpClient client, PlatformSettings settings)
                {
            #if true
                    client.DefaultRequestHeaders.Add(General.SubscriptionKeyHeaderName, settings.SubscriptionKey);
                    client.Timeout = System.TimeSpan.FromSeconds(5);
            #endif
                }
            }
            """;

        var run = await UpgradeRun.Of(
            V8App.Snapshot(Code(code), compiled: true, () => _v8.Value),
            new SubscriptionKeyHeaders()
        );

        string text = run.Text(Path);
        Assert.DoesNotContain("SubscriptionKey", text, StringComparison.Ordinal);
        Assert.Contains("#if true", text, StringComparison.Ordinal);
        Assert.Contains("#endif", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AHeaderBesideAnInactiveBranchStays()
    {
        const string code = """
            using System.Net.Http;
            using Altinn.App.Core.Configuration;
            using Altinn.App.Core.Constants;

            public class Client
            {
                public Client(HttpClient client, PlatformSettings settings)
                {
            #if NOT_DEFINED
                    client.Timeout = System.TimeSpan.FromSeconds(5);
            #else
                    client.DefaultRequestHeaders.Add(General.SubscriptionKeyHeaderName, settings.SubscriptionKey);
            #endif
                }
            }
            """;

        var run = await UpgradeRun.Of(
            V8App.Snapshot(Code(code), compiled: true, () => _v8.Value),
            new SubscriptionKeyHeaders()
        );

        Assert.Equal(code, run.Text(Path));
        Assert.Empty(run.Step("csharp.subscriptionKeyHeaders").Findings);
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
    public async Task WhatIsLeftOfJwtCookieAuthenticationIsFoundAndEachClaimTypeOnItsOwn()
    {
        var app = Code(
            """
            using AltinnCore.Authentication.Constants;
            using AltinnCore.Authentication.JwtCookie;
            using AltinnCore.Authentication.Utils;

            public class Setup
            {
                string id = AltinnCoreClaimTypes.UserId;
                string party = AltinnCore.Authentication.Constants.AltinnCoreClaimTypes.PartyID;
                string type = nameof(AltinnCoreClaimTypes);
                public void Add(Services services) => services.AddAuthentication().AddJwtCookie(o => { });
                public string Token(object context) => JwtTokenUtil.GetTokenFromContext(context, "c");
            }
            """
        );

        var run = await UpgradeRun.Of(
            V8App.Snapshot(app, compiled: false, () => _v8.Value),
            new AuthenticationPackageUsings(),
            new RemovedApis(
                RemovedPlatformCredentialApis.AuthenticationPackage,
                RemovedPlatformCredentialApis.ClaimTypes
            )
        );

        var findings = run.Step("csharp.removedApis").Findings;
        Assert.Equal(
            ["v9.api.replaceJwtCookieAuthentication", "v9.api.altinnCoreClaimTypes"],
            findings.Select(f => f.Code)
        );
        Assert.Equal(
            [
                At(1, "using AltinnCore.Authentication.Constants"),
                At(2, "using AltinnCore.Authentication.JwtCookie"),
                At(3, "using AltinnCore.Authentication.Utils"),
                At(10, "AddJwtCookie"),
                At(11, "GetTokenFromContext"),
                At(11, "JwtTokenUtil"),
            ],
            findings[0].Evidence
        );
        Assert.Equal(
            [
                At(7, "AltinnCoreClaimTypes.UserId"),
                At(8, "AltinnCoreClaimTypes.PartyID"),
                At(9, "AltinnCoreClaimTypes"),
            ],
            findings[1].Evidence
        );
        Assert.Equal(FindingKind.Manual, findings[1].Kind);
        Assert.Contains("the UserId of Authenticated.User", findings[1].Message, StringComparison.Ordinal);
        Assert.Contains("the UserPartyId of Authenticated.User", findings[1].Message, StringComparison.Ordinal);
        Assert.Contains("the Name of Authenticated.ServiceOwner", findings[1].Message, StringComparison.Ordinal);
        Assert.Contains(
            "references the JWTCookieAuthentication package 4.x",
            findings[1].Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task AClaimTypeOfTheAppsOwnTypeOfThatNameIsNotFound()
    {
        var app = Code(
            """
            public static class AltinnCoreClaimTypes { public const string Org = "o"; }

            public class Reader { string org = AltinnCoreClaimTypes.Org; }
            """
        );

        var left = await Left(RemovedPlatformCredentialApis.ClaimTypes, app, compiled: false);

        Assert.Empty(left);
    }
}
