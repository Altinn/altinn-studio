using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

public sealed class AuthenticationPackageDependencyUsingsTests
{
    private const string Id = "csharp.authenticationPackageDependencyUsings";
    private const string Path = "App/logic/Handler.cs";
    private const string Project = """<Project Sdk="Microsoft.NET.Sdk.Web"></Project>""";

    // The namespaces as v8 brought them to an app.
    private static readonly Lazy<CSharpProject> _v8 = new(() =>
        TestProject.Referencing(
            (
                "Microsoft.Azure.KeyVault",
                """
                namespace Microsoft.Azure.KeyVault { public class KeyVaultClient { } }
                namespace Microsoft.Azure.KeyVault.Models { public class SecretBundle { public string Value = ""; } }
                """
            ),
            (
                "Microsoft.Rest.ClientRuntime",
                """
                namespace Microsoft.Rest { public class ServiceClientCredentials { } }
                namespace Microsoft.Rest.Serialization { public static class SafeJsonConvert { } }
                """
            ),
            (
                "Microsoft.Azure.Services.AppAuthentication",
                """
                namespace Microsoft.Azure.Services.AppAuthentication { public class AzureServiceTokenProvider { } }
                """
            ),
            ("Microsoft.Identity.Client", "namespace Microsoft.Identity.Client.RP { public class Telemetry { } }"),
            (
                "Azure.Core",
                """
                namespace Azure { public class Response { } }
                namespace Azure.Core { public abstract class TokenCredential { } }
                """
            ),
            (
                "Azure.Identity",
                "namespace Azure.Identity { public class DefaultAzureCredential : Azure.Core.TokenCredential { } }"
            ),
            (
                "Azure.Security.KeyVault.Secrets",
                """
                namespace Microsoft.Extensions.Azure
                {
                    public static class SecretClientBuilderExtensions
                    {
                        public static void AddSecretClient(this System.IServiceProvider builder, string uri) { }
                    }
                }
                """
            ),
            (
                "System.Configuration.ConfigurationManager",
                """
                namespace System.Configuration
                {
                    public class ConfigurationErrorsException : System.Exception
                    {
                        public ConfigurationErrorsException(string message) : base(message) { }
                    }
                }
                """
            ),
            (
                "System.Drawing.Common",
                """
                namespace System.Drawing { public class Bitmap { } }
                namespace System.Drawing.Imaging { public class ImageFormat { } }
                """
            )
        )
    );

    private static Task<UpgradeRun> Run(TestApp app, bool compiled = true) =>
        UpgradeRun.Of(
            V8App.Snapshot(app, compiled, () => _v8.Value),
            new AuthenticationPackageDependencyUsings(),
            new RemovedApis(RemovedPlatformCredentialApis.AuthenticationPackageDependencies)
        );

    private static Evidence At(int line, string symbol, string path = Path) => new(AppPath.Parse(path), line, symbol);

    private static TestApp App(string code, string project = Project) =>
        TestApp.Empty().WithFile(AppPaths.Project, project).WithFile(Path, code);

    [Fact]
    public async Task RemovesTheDirectivesOfAFileThatUsesNothingOfTheNamespaces()
    {
        var run = await Run(
            App(
                """
                using System;
                using Microsoft.Azure.KeyVault.Models;
                using Microsoft.Rest;
                using global::Microsoft.Rest.Serialization;

                namespace Altinn.App;

                public class Handler { public string Name => nameof(Handler); }
                """
            )
        );

        Assert.Equal(
            """
            using System;

            namespace Altinn.App;

            public class Handler { public string Name => nameof(Handler); }
            """,
            run.Text(Path)
        );
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(
            ("v9.csharp.authenticationPackageDependencyUsings", FindingKind.Changed),
            (finding.Code, finding.Kind)
        );
        Assert.Equal(
            [
                At(2, "using Microsoft.Azure.KeyVault.Models"),
                At(3, "using Microsoft.Rest"),
                At(4, "using global::Microsoft.Rest.Serialization"),
            ],
            finding.Evidence
        );
        Assert.Empty(run.Step("csharp.removedApis").Findings);
    }

    [Fact]
    public async Task KeepsTheDirectivesOfANamespaceTheFileUsesAndReportsThem()
    {
        var run = await Run(
            App(
                """
                using Microsoft.Azure.KeyVault.Models;
                using Microsoft.Rest;

                public class C { SecretBundle? secret; }
                """
            )
        );

        Assert.Equal(
            """
            using Microsoft.Azure.KeyVault.Models;

            public class C { SecretBundle? secret; }
            """,
            run.Text(Path)
        );
        Assert.Equal([At(2, "using Microsoft.Rest")], Assert.Single(run.Step(Id).Findings).Evidence);
        var reported = Assert.Single(run.Step("csharp.removedApis").Findings);
        Assert.Equal(("v9.api.authenticationPackageDependencies", FindingKind.Manual), (reported.Code, reported.Kind));
        Assert.Equal([At(1, "using Microsoft.Azure.KeyVault.Models (Microsoft.Azure.KeyVault)")], reported.Evidence);
    }

    [Theory]
    [InlineData("public class C { Missing? broken; }")]
    [InlineData("public class C {\n#if NEVER\n    SecretBundle? secret;\n#endif\n}")]
    public async Task KeepsAndReportsTheDirectivesOfAFileTheCompilerCannotSpeakFor(string code)
    {
        var source = "using Microsoft.Azure.KeyVault.Models;\n\n" + code;

        var run = await Run(App(source));

        Assert.Equal(source, run.Text(Path));
        Assert.Empty(run.Step(Id).Findings);
        Assert.Equal(
            [At(1, "using Microsoft.Azure.KeyVault.Models (Microsoft.Azure.KeyVault)")],
            Assert.Single(run.Step("csharp.removedApis").Findings).Evidence
        );
    }

    [Fact]
    public async Task WithoutTheProjectNothingIsRemovedAndTheDirectivesAreReported()
    {
        const string code = "using Microsoft.Rest;\n\npublic class C { }";

        var run = await Run(App(code), compiled: false);

        Assert.Equal(code, run.Text(Path));
        Assert.Empty(run.Step(Id).Findings);
        Assert.Equal(
            [At(1, "using Microsoft.Rest (Microsoft.Rest.ClientRuntime)")],
            Assert.Single(run.Step("csharp.removedApis").Findings).Evidence
        );
    }

    [Fact]
    public async Task ReportsAQualifiedUseAndAnAlias()
    {
        var run = await Run(
            App(
                """
                using Credentials = Microsoft.Rest.ServiceClientCredentials;

                public class C { Microsoft.Azure.KeyVault.KeyVaultClient? client; Credentials? credentials; }
                """
            )
        );

        Assert.Empty(run.Step(Id).Findings);
        Assert.Equal(
            [
                At(1, "using Microsoft.Rest.ServiceClientCredentials (Microsoft.Rest.ClientRuntime)"),
                At(3, "Microsoft.Azure.KeyVault.KeyVaultClient (Microsoft.Azure.KeyVault)"),
            ],
            Assert.Single(run.Step("csharp.removedApis").Findings).Evidence
        );
    }

    [Fact]
    public async Task LeavesTheNamespaceOfAPackageTheAppReferencesItself()
    {
        const string code = """
            using Microsoft.Azure.KeyVault.Models;
            using Microsoft.Rest;

            public class C { }
            """;
        var project = """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="microsoft.rest.clientruntime.azure" Version="3.3.19" />
              </ItemGroup>
            </Project>
            """;

        var run = await Run(App(code, project));

        Assert.Equal(
            """
            using Microsoft.Rest;

            public class C { }
            """,
            run.Text(Path)
        );
        Assert.Equal([At(1, "using Microsoft.Azure.KeyVault.Models")], Assert.Single(run.Step(Id).Findings).Evidence);
        Assert.Empty(run.Step("csharp.removedApis").Findings);
    }

    [Fact]
    public async Task RemovesTheUnusedDirectivesOfTheAzureSdkAndOfAuthenticationLibraries()
    {
        var run = await Run(
            App(
                """
                using System;
                using Azure;
                using Azure.Identity;
                using Microsoft.Azure.Services.AppAuthentication;
                using Microsoft.Identity.Client.RP;
                using System.Drawing.Imaging;

                public class C { }
                """
            )
        );

        Assert.Equal(
            """
            using System;

            public class C { }
            """,
            run.Text(Path)
        );
        Assert.Equal(
            [
                At(2, "using Azure"),
                At(3, "using Azure.Identity"),
                At(4, "using Microsoft.Azure.Services.AppAuthentication"),
                At(5, "using Microsoft.Identity.Client.RP"),
                At(6, "using System.Drawing.Imaging"),
            ],
            Assert.Single(run.Step(Id).Findings).Evidence
        );
        Assert.Empty(run.Step("csharp.removedApis").Findings);
    }

    [Fact]
    public async Task KeepsAndReportsTheDirectivesOfTheAzureSdkTheFileUses()
    {
        var run = await Run(
            App(
                """
                using Azure;
                using Azure.Core;
                using Azure.Identity;
                using Azure.Extensions.AspNetCore.Configuration.Secrets;

                public class C { Response? response; TokenCredential credential = new DefaultAzureCredential(); }
                """
            )
        );

        Assert.Empty(run.Step(Id).Findings);
        Assert.Equal(
            [
                At(1, "using Azure (Azure.Core)"),
                At(2, "using Azure.Core (Azure.Core)"),
                At(3, "using Azure.Identity (Azure.Identity)"),
            ],
            Assert.Single(run.Step("csharp.removedApis").Findings).Evidence
        );
    }

    [Fact]
    public async Task ReportsTheTypesOfAPackageInANamespaceThatDotnetHasToo()
    {
        var run = await Run(
            App(
                """
                using System.Configuration;
                using System.Drawing;

                public class C
                {
                    Bitmap? image;
                    System.Drawing.Imaging.ImageFormat? format;
                    void Check() => throw new ConfigurationErrorsException("Missing key");
                }
                """
            )
        );

        Assert.Equal(
            """
            using System.Configuration;
            using System.Drawing;

            public class C
            {
                Bitmap? image;
                System.Drawing.Imaging.ImageFormat? format;
                void Check() => throw new ConfigurationErrorsException("Missing key");
            }
            """,
            run.Text(Path)
        );
        Assert.Empty(run.Step(Id).Findings);
        Assert.Equal(
            [
                At(6, "Bitmap (System.Drawing.Common)"),
                At(7, "System.Drawing.Imaging.ImageFormat (System.Drawing.Common)"),
                At(8, "ConfigurationErrorsException (System.Configuration.ConfigurationManager)"),
            ],
            Assert.Single(run.Step("csharp.removedApis").Findings).Evidence
        );
    }

    [Fact]
    public async Task ReportsAnExtensionMethodOfAPackage()
    {
        var run = await Run(
            App(
                """
                using Microsoft.Extensions.Azure;

                public class C { void Add(System.IServiceProvider services) => services.AddSecretClient("https://vault"); }
                """
            )
        );

        Assert.Empty(run.Step(Id).Findings);
        Assert.Equal(
            [At(3, "AddSecretClient (Azure.Security.KeyVault.Secrets)")],
            Assert.Single(run.Step("csharp.removedApis").Findings).Evidence
        );
    }

    [Fact]
    public async Task WithoutTheProjectReportsTheDirectivesOfTheAzureSdkAndMsal()
    {
        const string code = """
            using Azure;
            using Azure.Monitor.OpenTelemetry.Exporter;
            using Microsoft.Identity.Client.RP;

            public class C { Azure.Identity.DefaultAzureCredential? credential; }
            """;

        var run = await Run(App(code), compiled: false);

        Assert.Equal(code, run.Text(Path));
        Assert.Empty(run.Step(Id).Findings);
        Assert.Equal(
            [
                At(1, "using Azure (Azure.Core)"),
                At(3, "using Microsoft.Identity.Client.RP (Microsoft.Identity.Client)"),
                At(5, "Azure.Identity.DefaultAzureCredential (Azure.Identity)"),
            ],
            Assert.Single(run.Step("csharp.removedApis").Findings).Evidence
        );
    }

    [Fact]
    public async Task LeavesWhatAPackageTheAppReferencesBrings()
    {
        const string code = """
            using Azure;
            using Azure.Identity;
            using Microsoft.Azure.Services.AppAuthentication;
            using Microsoft.Identity.Client.RP;

            public class C { Response? response; }
            """;
        var project = """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Azure.Storage.Blobs" Version="12.24.0" />
                <PackageReference Include="Microsoft.Extensions.Configuration.AzureKeyVault" Version="3.1.24" />
              </ItemGroup>
            </Project>
            """;

        var run = await Run(App(code, project));

        Assert.Equal(
            """
            using Azure;
            using Microsoft.Azure.Services.AppAuthentication;

            public class C { Response? response; }
            """,
            run.Text(Path)
        );
        Assert.Equal(
            [At(2, "using Azure.Identity"), At(4, "using Microsoft.Identity.Client.RP")],
            Assert.Single(run.Step(Id).Findings).Evidence
        );
        Assert.Empty(run.Step("csharp.removedApis").Findings);
    }

    [Fact]
    public async Task ASecondRunChangesNothing()
    {
        var first = await Run(
            App(
                """
                using Azure.Identity;
                using System.Configuration;

                public class C { void Check() => throw new ConfigurationErrorsException("Missing key"); }
                """
            )
        );

        var second = await Run(App(first.Text(Path)));

        Assert.Equal(first.Text(Path), second.Text(Path));
        Assert.Empty(second.Step(Id).Findings);
    }
}
