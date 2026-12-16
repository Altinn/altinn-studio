using System.Text;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Studioctl.Tests.Upgrade;

public sealed class UserIdFromHttpContextInCallbackCodeTests
{
    private const string Id = "csharp.knownScenarios";
    private const string ModelsPath = "App/Models.cs";
    private const string ProcessorPath = "App/logic/InstantiationProcessor.cs";
    private const string HookPath = "App/logic/Hook.cs";

    /// <summary>The library an app compiles against.</summary>
    public enum Sdk
    {
        /// <summary>8.0 to 8.5: no <c>IAuthenticationContext</c>.</summary>
        V8,

        /// <summary>8.6 and later: <c>IAuthenticationContext</c> and <c>Authenticated.User</c>.</summary>
        V8WithAuthenticationContext,

        /// <summary>9: also <c>Authenticated.App</c> and <c>InitiatingClient</c>.</summary>
        V9,
    }

    private const string StubTypes = """
        using System.Collections.Generic;
        using System.Security.Claims;
        using System.Threading.Tasks;

        namespace Altinn.Platform.Storage.Interface.Models
        {
            public class Instance { }
        }

        namespace Altinn.Platform.Profile.Models
        {
            public class UserProfile
            {
                public string Email { get; set; }
            }
        }

        namespace Altinn.App.Core.Features
        {
            using Altinn.Platform.Storage.Interface.Models;

            public interface IInstantiationProcessor
            {
                Task DataCreation(Instance instance, object data, Dictionary<string, string> prefill);
            }
        }

        namespace Altinn.App.Core.Extensions
        {
            public static class ClaimsPrincipalExtensions
            {
                public static int? GetUserIdAsInt(this ClaimsPrincipal user) => null;

                public static int? GetPartyIdAsInt(this ClaimsPrincipal user) => null;
            }
        }

        namespace Altinn.App.Core.Internal.Profile
        {
            using Altinn.Platform.Profile.Models;

            public interface IProfileClient
            {
                Task<UserProfile> GetUserProfile(int userId);
            }
        }

        namespace Altinn.App.Core.Helpers
        {
            using Microsoft.AspNetCore.Http;

            public class UserContext
            {
                public int UserId { get; set; }
            }

            public static class UserHelper
            {
                public static Task<UserContext> GetUserContext(HttpContext context) => Task.FromResult(new UserContext());
            }

            public static class AuthenticationHelper
            {
                public static int GetUserId(HttpContext context) => 0;
            }
        }

        namespace AltinnCore.Authentication.Constants
        {
            public static class AltinnCoreClaimTypes
            {
                public const string UserId = "urn:altinn:userid";

                public const string PartyID = "urn:altinn:partyid";
            }
        }

        namespace Altinn.Common.EFormidlingClient.Models.SBD
        {
            public class Receiver { }
        }

        namespace Altinn.App.Core.Features
        {
            using Altinn.Platform.Storage.Interface.Models;

            public interface IInstanceDataAccessor
            {
                Instance Instance { get; }
            }

            public interface IProcessExclusiveGateway
            {
                Task<List<object>> FilterAsync(List<object> outgoingFlows, Instance instance);
            }
        }

        namespace Altinn.App.Core.Features.Payment.Processors
        {
            using Altinn.Platform.Storage.Interface.Models;

            public interface IPaymentProcessor
            {
                Task<object> StartPayment(Instance instance, object orderDetails, string language);
            }
        }

        namespace Altinn.App.Core.Features.Signing
        {
            public class GetSigneesParameters { }

            public class SigneeProviderResult { }

            public interface ISigneeProvider
            {
                Task<SigneeProviderResult> GetSignees(GetSigneesParameters parameters);
            }
        }

        """;

    private const string V8EFormidling = """
        namespace Altinn.App.Core.EFormidling.Interface
        {
            using System.IO;
            using Altinn.Common.EFormidlingClient.Models.SBD;
            using Altinn.Platform.Storage.Interface.Models;

            public interface IEFormidlingMetadata
            {
                Task<(string MetadataFilename, Stream Metadata)> GenerateEFormidlingMetadata(Instance instance);
            }

            public interface IEFormidlingReceivers
            {
                Task<List<Receiver>> GetEFormidlingReceivers(Instance instance);
            }
        }

        """;

    private const string V9EFormidlingMetadata = """
        namespace Altinn.App.Core.EFormidling.Interface
        {
            using System.IO;
            using Altinn.App.Core.Features;

            public interface IEFormidlingMetadata
            {
                Task<(string MetadataFilename, Stream Metadata)> GenerateEFormidlingMetadata(
                    IInstanceDataAccessor dataAccessor
                );
            }
        }

        """;

    private const string AuthenticationContext = """
        namespace Altinn.App.Core.Features.Auth
        {
            public interface IAuthenticationContext
            {
                Authenticated Current { get; }
            }
        }

        """;

    private const string V8Authenticated = """
        namespace Altinn.App.Core.Features.Auth
        {
            public abstract class Authenticated
            {
                public sealed class User : Authenticated
                {
                    public int UserId { get; }
                }
            }
        }
        """;

    private const string V9Authenticated = """
        namespace Altinn.App.Core.Features.Auth
        {
            public abstract class Authenticated
            {
                public sealed class User : Authenticated
                {
                    public int UserId { get; }
                }

                public sealed class App : Authenticated
                {
                    public InitiatingClient OnBehalfOf { get; }
                }
            }

            public abstract class InitiatingClient
            {
                public sealed class User : InitiatingClient
                {
                    public int UserId { get; }
                }
            }
        }
        """;

    private const string FiksStub = """
        namespace Altinn.App.Clients.Fiks.FiksArkiv
        {
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;

            public interface IFiksArkivPayloadGenerator
            {
                Task<IEnumerable<object>> GeneratePayload(
                    string taskId,
                    object instance,
                    object recipient,
                    string messageType,
                    CancellationToken cancellationToken = default
                );
            }
        }
        """;

    private static readonly Lazy<CSharpProject> _v8 = new(() =>
        TestProject.Referencing(("Altinn.App.Core", StubTypes + V8EFormidling), ("Altinn.App.Clients.Fiks", FiksStub))
    );

    private static readonly Lazy<CSharpProject> _v8WithAuthenticationContext = new(() =>
        TestProject.Referencing(
            ("Altinn.App.Core", StubTypes + V8EFormidling + AuthenticationContext + V8Authenticated),
            ("Altinn.App.Clients.Fiks", FiksStub)
        )
    );

    private static readonly Lazy<CSharpProject> _v9 = new(() =>
        TestProject.Referencing(
            ("Altinn.App.Core", StubTypes + V8EFormidling + AuthenticationContext + V9Authenticated),
            ("Altinn.App.Clients.Fiks", FiksStub)
        )
    );

    private static readonly Lazy<CSharpProject> _v9WithItsEFormidlingMetadata = new(() =>
        TestProject.Referencing(
            ("Altinn.App.Core", StubTypes + V9EFormidlingMetadata + AuthenticationContext + V9Authenticated),
            ("Altinn.App.Clients.Fiks", FiksStub)
        )
    );

    private static CSharpProject Project(Sdk sdk) =>
        sdk switch
        {
            Sdk.V8 => _v8.Value,
            Sdk.V8WithAuthenticationContext => _v8WithAuthenticationContext.Value,
            _ => _v9.Value,
        };

    private const string Models = """
        namespace Altinn.App.Models
        {
            public class Form
            {
                public string Email { get; set; }

                public int? UserId { get; set; }

                public string TraceId { get; set; }
            }
        }
        """;

    // --- The issue's prefill, and what it becomes ------------------------------------------------

    private const string Read = "_httpContextAccessor.HttpContext?.User.GetUserIdAsInt()";

    private const string Prefill = """
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Altinn.App.Core.Extensions;
        using Altinn.App.Core.Features;
        using Altinn.App.Core.Internal.Profile;
        using Altinn.App.Models;
        using Altinn.Platform.Profile.Models;
        using Altinn.Platform.Storage.Interface.Models;
        using Microsoft.AspNetCore.Http;

        namespace Altinn.App.logic
        {
            public class InstantiationProcessor : IInstantiationProcessor
            {
                private readonly IHttpContextAccessor _httpContextAccessor;
                private readonly IProfileClient _profileClient;

                public InstantiationProcessor(IHttpContextAccessor httpContextAccessor, IProfileClient profileClient)
                {
                    _httpContextAccessor = httpContextAccessor;
                    _profileClient = profileClient;
                }

                public async Task DataCreation(Instance instance, object data, Dictionary<string, string> prefill)
                {
                    if (data is Form form)
                    {
                        int? userId = _httpContextAccessor.HttpContext?.User.GetUserIdAsInt();
                        if (userId is null)
                        {
                            return;
                        }

                        UserProfile profile = await _profileClient.GetUserProfile(userId.Value);
                        form.Email = profile.Email;
                    }
                }
            }
        }
        """;

    private const string Switch = """
        _authenticationContext.Current switch
                        {
                            global::Altinn.App.Core.Features.Auth.Authenticated.User user => user.UserId,
                            global::Altinn.App.Core.Features.Auth.Authenticated.App app => (app.OnBehalfOf as global::Altinn.App.Core.Features.Auth.InitiatingClient.User)?.UserId,
                            _ => null,
                        }
        """;

    private const string ShortSwitch = """
        _authenticationContext.Current switch
                        {
                            Authenticated.User user => user.UserId,
                            Authenticated.App app => (app.OnBehalfOf as InitiatingClient.User)?.UserId,
                            _ => null,
                        }
        """;

    private const string Prefilled = """
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Altinn.App.Core.Extensions;
        using Altinn.App.Core.Features;
        using Altinn.App.Core.Internal.Profile;
        using Altinn.App.Models;
        using Altinn.Platform.Profile.Models;
        using Altinn.Platform.Storage.Interface.Models;
        using Microsoft.AspNetCore.Http;

        namespace Altinn.App.logic
        {
            public class InstantiationProcessor : IInstantiationProcessor
            {
                private readonly global::Altinn.App.Core.Features.Auth.IAuthenticationContext _authenticationContext;
                private readonly IProfileClient _profileClient;

                public InstantiationProcessor(global::Altinn.App.Core.Features.Auth.IAuthenticationContext authenticationContext, IProfileClient profileClient)
                {
                    _authenticationContext = authenticationContext;
                    _profileClient = profileClient;
                }

                public async Task DataCreation(Instance instance, object data, Dictionary<string, string> prefill)
                {
                    if (data is Form form)
                    {
                        int? userId = _authenticationContext.Current switch
                        {
                            global::Altinn.App.Core.Features.Auth.Authenticated.User user => user.UserId,
                            global::Altinn.App.Core.Features.Auth.Authenticated.App app => (app.OnBehalfOf as global::Altinn.App.Core.Features.Auth.InitiatingClient.User)?.UserId,
                            _ => null,
                        };
                        if (userId is null)
                        {
                            return;
                        }

                        UserProfile profile = await _profileClient.GetUserProfile(userId.Value);
                        form.Email = profile.Email;
                    }
                }
            }
        }
        """;

    private static string Rewritten(string runs) =>
        "now reads the user id from IAuthenticationContext instead of the HTTP context. v9 runs "
        + runs
        + " in a workflow engine callback, whose HTTP context holds no user.";

    private const string Added = " Added an IAuthenticationContext parameter to the constructor.";
    private const string Replaced =
        " Replaced the constructor's IHttpContextAccessor parameter with an IAuthenticationContext.";
    private const string Removed =
        " Removed the constructor's IHttpContextAccessor parameter, which nothing else used.";

    private static Finding ExpectedWarning(
        string source,
        string read,
        string note = "",
        string method = "GetUserIdAsInt"
    ) => ExpectedWarning(ProcessorPath, "IInstantiationProcessor.DataCreation", source, read, note, method);

    private static Finding ExpectedWarning(
        string path,
        string runs,
        string source,
        string read,
        string note,
        string method = "GetUserIdAsInt"
    )
    {
        var line = LineOf(source, read);
        return Finding.Warning(
            "csharp.rewrite.readUserIdFromAuthenticationContext",
            $"{path}:{line}: {Rewritten(runs)}{note}",
            [new Evidence(AppPath.Parse(path), line, method)]
        );
    }

    private static int LineOf(string source, string text)
    {
        var index = source.IndexOf(text, StringComparison.Ordinal);
        return index < 0
            ? throw new ArgumentException($"Not in the fixture: {text}", nameof(text))
            : source[..index].Count(static c => c == '\n') + 1;
    }

    private static string Replace(string text, string old, string replacement) =>
        text.Contains(old, StringComparison.Ordinal)
            ? text.Replace(old, replacement, StringComparison.Ordinal)
            : throw new ArgumentException($"Not in the fixture: {old}", nameof(old));

    private static Task<UpgradeRun> Run(Sdk sdk, TestApp app, params IMigration[] migrations) =>
        UpgradeRun.Of(
            UpgradeRun.Snapshot(app).Given(V8Code.Analysis, Project(sdk)),
            migrations.Length > 0 ? migrations : [new KnownScenarios(new UserIdFromHttpContextInCallbackCode())]
        );

    private static void AssertCompilesAgainst(UpgradeRun run, CSharpProject target, params string[] paths) =>
        AssertCompilesAgainst(run, target, CSharpDocument.WithoutProject, paths);

    private static void AssertCompilesAgainst(
        UpgradeRun run,
        CSharpProject target,
        CSharpParseOptions parseOptions,
        params string[] paths
    )
    {
        var compilation = UpgradedApp.Compile(
            target.WithoutCode,
            paths.Select(path =>
                CSharpSyntaxTree.ParseText(
                    run.Text(path),
                    parseOptions,
                    path,
                    cancellationToken: TestContext.Current.CancellationToken
                )
            )
        );
        var errors = compilation
            .GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0, "The rewritten app does not compile against v9:\n" + string.Join("\n", errors));
    }

    private static async Task<UpgradeRun> AssertRewritten(
        Sdk sdk,
        string source,
        string expected,
        params Finding[] findings
    ) => await AssertRewritten(sdk, ProcessorPath, source, expected, findings);

    private static async Task<UpgradeRun> AssertRewritten(
        Sdk sdk,
        string path,
        string source,
        string expected,
        params Finding[] findings
    )
    {
        var app = TestApp.Empty().WithFile(ModelsPath, Models).WithFile(path, source);
        var run = await Run(sdk, app);

        Assert.Equal(expected, run.Text(path));
        Assert.Equal(findings, run.Step(Id).Findings);
        AssertCompilesAgainst(run, Project(Sdk.V9), ModelsPath, path);
        return run;
    }

    private static Task AssertLeftAlone(Sdk sdk, string source, TestApp? extra = null) =>
        AssertLeftAlone(sdk, ProcessorPath, source, extra);

    private static async Task AssertLeftAlone(Sdk sdk, string path, string source, TestApp? extra = null)
    {
        var app = (extra ?? TestApp.Empty()).WithFile(ModelsPath, Models).WithFile(path, source);
        var run = await Run(sdk, app);

        Assert.Empty(run.Step(Id).Findings);
        Assert.Equal(source, run.Text(path));
    }

    // --- B1: the issue's prefill -----------------------------------------------------------------

    [Fact]
    public async Task ThePrefill_ReadsTheUserIdFromTheAuthenticationContext_InPlaceOfTheAccessorNothingElseUses()
    {
        await AssertRewritten(Sdk.V8, Prefill, Prefilled, ExpectedWarning(Prefill, Read, Replaced));
    }

    [Theory]
    [InlineData(Sdk.V8WithAuthenticationContext)]
    [InlineData(Sdk.V9)]
    public async Task TheHookPortDoesNotAskForOnBehalfOfOnTheRewrittenPrefill(Sdk sdk)
    {
        var app = TestApp
            .Empty()
            .WithFile(ModelsPath, Models)
            .WithFile(ProcessorPath, Prefill)
            .WithFile(
                "App/config/applicationmetadata.json",
                """{"dataTypes":[{"id":"form","appLogic":{"autoCreate":true}}]}"""
            );
        var run = await Run(
            sdk,
            app,
            new KnownScenarios(new UserIdFromHttpContextInCallbackCode()),
            new ProcessHooks()
        );
        Assert.Contains(".OnBehalfOf", run.Text(ProcessorPath));
        Assert.Empty(run.Step("csharp.processHooks").Findings);
    }

    private const string TraceMethod = """

                private string TraceId() => _httpContextAccessor.HttpContext?.TraceIdentifier;
        """;

    private const string Constructor = """
                    _profileClient = profileClient;
                }
        """;

    private static string WithTheAccessorKept(string prefilled, string field) =>
        Replace(
            Replace(
                Replace(
                    prefilled,
                    "private readonly global::Altinn.App.Core.Features.Auth.IAuthenticationContext _authenticationContext;",
                    field
                        + "\n        private readonly global::Altinn.App.Core.Features.Auth.IAuthenticationContext _authenticationContext;"
                ),
                "(global::Altinn.App.Core.Features.Auth.IAuthenticationContext authenticationContext,",
                "(IHttpContextAccessor httpContextAccessor, global::Altinn.App.Core.Features.Auth.IAuthenticationContext authenticationContext,"
            ),
            "            _authenticationContext = authenticationContext;",
            "            _httpContextAccessor = httpContextAccessor;\n"
                + "            _authenticationContext = authenticationContext;"
        );

    [Fact]
    public async Task AnAccessorUsedElsewhere_IsKept_AndTheAuthenticationContextAddedNextToIt()
    {
        var source = Replace(Prefill, Constructor, Constructor + "\n" + TraceMethod);

        await AssertRewritten(
            Sdk.V8,
            source,
            WithTheAccessorKept(
                Replace(Prefilled, Constructor, Constructor + "\n" + TraceMethod),
                "private readonly IHttpContextAccessor _httpContextAccessor;"
            ),
            ExpectedWarning(source, Read, Added)
        );
    }

    [Theory]
    [InlineData("protected")]
    [InlineData("internal")]
    public async Task AnAccessorOtherCodeCanReach_IsKept_AndTheAuthenticationContextAddedNextToIt(string accessibility)
    {
        var field = $"{accessibility} readonly IHttpContextAccessor _httpContextAccessor;";
        var source = Replace(Prefill, "private readonly IHttpContextAccessor _httpContextAccessor;", field);

        await AssertRewritten(
            Sdk.V8,
            source,
            WithTheAccessorKept(Prefilled, field),
            ExpectedWarning(source, Read, Added)
        );
    }

    [Fact]
    public async Task AGuardedAssignmentAndConstructorParametersOnTheirOwnLines_KeepTheirLayout()
    {
        var source = Replace(
            Replace(
                Prefill,
                "(IHttpContextAccessor httpContextAccessor, IProfileClient profileClient)",
                "(\n            IProfileClient profileClient,\n            IHttpContextAccessor httpContextAccessor\n        )"
            ),
            "_httpContextAccessor = httpContextAccessor;",
            "_httpContextAccessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));"
        );
        source = Replace(
            source,
            "using System.Collections.Generic;",
            "using System;\nusing System.Collections.Generic;"
        );
        var kept = Replace(source, Constructor, Constructor + "\n" + TraceMethod);

        await AssertRewritten(
            Sdk.V8,
            kept,
            Replace(
                Replace(
                    Replace(
                        Replace(kept, Read, Switch),
                        "    private readonly IHttpContextAccessor _httpContextAccessor;",
                        "    private readonly IHttpContextAccessor _httpContextAccessor;\n"
                            + "        private readonly global::Altinn.App.Core.Features.Auth.IAuthenticationContext _authenticationContext;"
                    ),
                    "            IHttpContextAccessor httpContextAccessor\n",
                    "            IHttpContextAccessor httpContextAccessor,\n"
                        + "            global::Altinn.App.Core.Features.Auth.IAuthenticationContext authenticationContext\n"
                ),
                "nameof(httpContextAccessor));",
                "nameof(httpContextAccessor));\n            _authenticationContext = authenticationContext;"
            ),
            ExpectedWarning(kept, Read, Added)
        );
    }

    [Fact]
    public async Task AnAssignmentThroughThis_IsReplaced()
    {
        var source = Replace(
            Prefill,
            "_httpContextAccessor = httpContextAccessor;",
            "this._httpContextAccessor = httpContextAccessor;"
        );

        await AssertRewritten(Sdk.V8, source, Prefilled, ExpectedWarning(source, Read, Replaced));
    }

    [Fact]
    public async Task AGuardedAssignment_IsReplacedWhenTheAccessorIsNotUsedElsewhere()
    {
        var source = Replace(
            Replace(Prefill, "using System.Collections.Generic;", "using System;\nusing System.Collections.Generic;"),
            "_httpContextAccessor = httpContextAccessor;",
            "_httpContextAccessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));"
        );

        await AssertRewritten(
            Sdk.V8,
            source,
            Replace(Prefilled, "using System.Collections.Generic;", "using System;\nusing System.Collections.Generic;"),
            ExpectedWarning(source, Read, Replaced)
        );
    }

    // --- B2: other shapes of the same read and dependency ----------------------------------------

    [Fact]
    public async Task AnAutoPropertyAccessor_IsReplacedWithAField()
    {
        var source = Replace(
            Replace(
                Replace(
                    Prefill,
                    "private readonly IHttpContextAccessor _httpContextAccessor;",
                    "private IHttpContextAccessor HttpContextAccessor { get; }"
                ),
                "_httpContextAccessor = httpContextAccessor;",
                "HttpContextAccessor = httpContextAccessor;"
            ),
            Read,
            "HttpContextAccessor.HttpContext?.User.GetUserIdAsInt()"
        );

        await AssertRewritten(
            Sdk.V8,
            source,
            Prefilled,
            ExpectedWarning(source, "HttpContextAccessor.HttpContext", Replaced)
        );
    }

    private const string PrimaryPrefill = """
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Altinn.App.Core.Extensions;
        using Altinn.App.Core.Features;
        using Altinn.App.Core.Internal.Profile;
        using Altinn.App.Models;
        using Altinn.Platform.Profile.Models;
        using Altinn.Platform.Storage.Interface.Models;
        using Microsoft.AspNetCore.Http;

        namespace Altinn.App.logic;

        public class InstantiationProcessor(IHttpContextAccessor httpContextAccessor, IProfileClient profileClient)
            : IInstantiationProcessor
        {
            public async Task DataCreation(Instance instance, object data, Dictionary<string, string> prefill)
            {
                if (data is Form form && httpContextAccessor.HttpContext?.User.GetUserIdAsInt() is int userId)
                {
                    UserProfile profile = await profileClient.GetUserProfile(userId);
                    form.Email = profile.Email;
                }
            }
        }
        """;

    private const string PrimaryRead = "httpContextAccessor.HttpContext?.User.GetUserIdAsInt()";

    private const string PrimarySwitch = """
        (authenticationContext.Current switch
                {
                    global::Altinn.App.Core.Features.Auth.Authenticated.User user => user.UserId,
                    global::Altinn.App.Core.Features.Auth.Authenticated.App app => (app.OnBehalfOf as global::Altinn.App.Core.Features.Auth.InitiatingClient.User)?.UserId,
                    _ => null,
                })
        """;

    private const string PrimaryShortSwitch = """
        (authenticationContext.Current switch
                {
                    Authenticated.User user => user.UserId,
                    Authenticated.App app => (app.OnBehalfOf as InitiatingClient.User)?.UserId,
                    _ => null,
                })
        """;

    private const string PrimaryParameters = "(IHttpContextAccessor httpContextAccessor, IProfileClient profileClient)";

    [Fact]
    public async Task APrimaryConstructorParameter_IsReplaced()
    {
        await AssertRewritten(
            Sdk.V8,
            PrimaryPrefill,
            Replace(
                Replace(PrimaryPrefill, PrimaryRead, PrimarySwitch),
                PrimaryParameters,
                "(global::Altinn.App.Core.Features.Auth.IAuthenticationContext authenticationContext, IProfileClient profileClient)"
            ),
            ExpectedWarning(PrimaryPrefill, PrimaryRead, Replaced)
        );
    }

    [Fact]
    public async Task APrimaryConstructorParameterUsedElsewhere_IsKept_AndOneAddedAfterIt()
    {
        var source = Replace(
            PrimaryPrefill,
            "form.Email = profile.Email;",
            "form.Email = profile.Email;\n            form.TraceId = httpContextAccessor.HttpContext?.TraceIdentifier;"
        );

        await AssertRewritten(
            Sdk.V8,
            source,
            Replace(
                Replace(source, PrimaryRead, PrimarySwitch),
                PrimaryParameters,
                "(IHttpContextAccessor httpContextAccessor, global::Altinn.App.Core.Features.Auth.IAuthenticationContext authenticationContext, IProfileClient profileClient)"
            ),
            ExpectedWarning(source, PrimaryRead, Added)
        );
    }

    [Fact]
    public async Task AFieldInitializedFromAPrimaryConstructorParameter_IsRemoved_AndTheParameterReplaced()
    {
        var source = Replace(
            Replace(
                PrimaryPrefill,
                "{\n    public async Task",
                "{\n    private readonly IHttpContextAccessor _httpContextAccessor = httpContextAccessor;\n\n    public async Task"
            ),
            PrimaryRead,
            "_" + PrimaryRead
        );

        await AssertRewritten(
            Sdk.V8,
            source,
            Replace(
                Replace(PrimaryPrefill, PrimaryRead, PrimarySwitch),
                PrimaryParameters,
                "(global::Altinn.App.Core.Features.Auth.IAuthenticationContext authenticationContext, IProfileClient profileClient)"
            ),
            ExpectedWarning(source, "_" + PrimaryRead, Replaced)
        );
    }

    private const string WithAuthenticationContext = """
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Altinn.App.Core.Extensions;
        using Altinn.App.Core.Features;
        using Altinn.App.Core.Features.Auth;
        using Altinn.App.Core.Internal.Profile;
        using Altinn.App.Models;
        using Altinn.Platform.Profile.Models;
        using Altinn.Platform.Storage.Interface.Models;
        using Microsoft.AspNetCore.Http;

        namespace Altinn.App.logic
        {
            public class InstantiationProcessor : IInstantiationProcessor
            {
                private readonly IAuthenticationContext _auth;
                private readonly IProfileClient _profileClient;
                private readonly IHttpContextAccessor _httpContextAccessor;

                public InstantiationProcessor(
                    IAuthenticationContext auth,
                    IProfileClient profileClient,
                    IHttpContextAccessor httpContextAccessor
                )
                {
                    _auth = auth;
                    _profileClient = profileClient;
                    _httpContextAccessor = httpContextAccessor;
                }

                public async Task DataCreation(Instance instance, object data, Dictionary<string, string> prefill)
                {
                    if (data is Form form)
                    {
                        int? userId = _httpContextAccessor.HttpContext?.User.GetUserIdAsInt();
                        if (userId is null)
                        {
                            return;
                        }

                        UserProfile profile = await _profileClient.GetUserProfile(userId.Value);
                        form.Email = profile.Email;
                    }
                }
            }
        }
        """;

    [Fact]
    public async Task AnExistingAuthenticationContext_IsUsed_AndTheAccessorRemoved()
    {
        await AssertRewritten(
            Sdk.V8WithAuthenticationContext,
            WithAuthenticationContext,
            """
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Altinn.App.Core.Extensions;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Features.Auth;
            using Altinn.App.Core.Internal.Profile;
            using Altinn.App.Models;
            using Altinn.Platform.Profile.Models;
            using Altinn.Platform.Storage.Interface.Models;
            using Microsoft.AspNetCore.Http;

            namespace Altinn.App.logic
            {
                public class InstantiationProcessor : IInstantiationProcessor
                {
                    private readonly IAuthenticationContext _auth;
                    private readonly IProfileClient _profileClient;

                    public InstantiationProcessor(
                        IAuthenticationContext auth,
                        IProfileClient profileClient
                    )
                    {
                        _auth = auth;
                        _profileClient = profileClient;
                    }

                    public async Task DataCreation(Instance instance, object data, Dictionary<string, string> prefill)
                    {
                        if (data is Form form)
                        {
                            int? userId = _auth.Current switch
                            {
                                Authenticated.User user => user.UserId,
                                Authenticated.App app => (app.OnBehalfOf as InitiatingClient.User)?.UserId,
                                _ => null,
                            };
                            if (userId is null)
                            {
                                return;
                            }

                            UserProfile profile = await _profileClient.GetUserProfile(userId.Value);
                            form.Email = profile.Email;
                        }
                    }
                }
            }
            """,
            ExpectedWarning(WithAuthenticationContext, Read, Removed)
        );
    }

    [Fact]
    public async Task AnExistingAuthenticationContext_IsUsed_AndAnAccessorUsedElsewhereKept()
    {
        const string constructor = """
                        _httpContextAccessor = httpContextAccessor;
                    }
            """;
        var source = Replace(WithAuthenticationContext, constructor, constructor + "\n" + TraceMethod);

        await AssertRewritten(
            Sdk.V8WithAuthenticationContext,
            source,
            Replace(source, Read, Replace(ShortSwitch, "_authenticationContext", "_auth")),
            ExpectedWarning(source, Read)
        );
    }

    [Theory]
    [InlineData("@event", "@event")]
    [InlineData("await", "@await")]
    public async Task AnExistingAuthenticationContextNamedAsAKeyword_IsUsedWithItsNameEscaped(
        string name,
        string escaped
    )
    {
        const string constructor = """
                        _httpContextAccessor = httpContextAccessor;
                    }
            """;
        var source = Replace(
            Replace(WithAuthenticationContext, constructor, constructor + "\n" + TraceMethod),
            "_auth",
            name
        );

        await AssertRewritten(
            Sdk.V8WithAuthenticationContext,
            source,
            Replace(source, Read, Replace(ShortSwitch, "_authenticationContext", escaped)),
            ExpectedWarning(source, Read)
        );
    }

    [Fact]
    public async Task AnExistingAuthenticationContextInAPrimaryConstructor_IsUsed_AndTheAccessorRemoved()
    {
        var source = Replace(
            Replace(
                PrimaryPrefill,
                "using Altinn.App.Core.Features;",
                "using Altinn.App.Core.Features;\nusing Altinn.App.Core.Features.Auth;"
            ),
            PrimaryParameters,
            "(IProfileClient profileClient, IAuthenticationContext auth, IHttpContextAccessor httpContextAccessor)"
        );

        await AssertRewritten(
            Sdk.V8WithAuthenticationContext,
            source,
            Replace(
                Replace(
                    source,
                    PrimaryRead,
                    Replace(PrimaryShortSwitch, "authenticationContext.Current", "auth.Current")
                ),
                ", IHttpContextAccessor httpContextAccessor)",
                ")"
            ),
            ExpectedWarning(source, PrimaryRead, Removed)
        );
    }

    [Fact]
    public async Task AStaticAuthenticationContext_IsNotUsed()
    {
        const string profileClient = "private readonly IProfileClient _profileClient;";
        const string shared =
            "\n        private static readonly global::Altinn.App.Core.Features.Auth.IAuthenticationContext Shared = null;";
        var source = Replace(Prefill, profileClient, profileClient + shared);

        await AssertRewritten(
            Sdk.V8WithAuthenticationContext,
            source,
            Replace(Prefilled, profileClient, profileClient + shared),
            ExpectedWarning(source, Read, Replaced)
        );
    }

    [Theory]
    [InlineData("private readonly global::Altinn.App.Core.Features.Auth.IAuthenticationContext _auth;")]
    [InlineData("private readonly global::Altinn.App.Core.Features.Auth.IAuthenticationContext _auth = null;")]
    [InlineData("private readonly global::Altinn.App.Core.Features.Auth.IAuthenticationContext _auth = null!;")]
    [InlineData("private readonly global::Altinn.App.Core.Features.Auth.IAuthenticationContext _auth = default;")]
    [InlineData("public global::Altinn.App.Core.Features.Auth.IAuthenticationContext Auth { get; set; }")]
    public async Task AnAuthenticationContextNotSetOnConstruction_IsNotUsed(string member)
    {
        const string profileClient = "private readonly IProfileClient _profileClient;";
        var source = Replace(Prefill, profileClient, profileClient + "\n        " + member);

        await AssertRewritten(
            Sdk.V8WithAuthenticationContext,
            source,
            Replace(Prefilled, profileClient, profileClient + "\n        " + member),
            ExpectedWarning(source, Read, Replaced)
        );
    }

    [Fact]
    public async Task AnAuthenticationContextFieldInitializedFromAPrimaryConstructorParameter_IsUsed()
    {
        var source = Replace(
            Replace(
                Replace(
                    PrimaryPrefill,
                    "using Altinn.App.Core.Features;",
                    "using Altinn.App.Core.Features;\nusing Altinn.App.Core.Features.Auth;"
                ),
                PrimaryParameters,
                "(IHttpContextAccessor httpContextAccessor, IProfileClient profileClient, IAuthenticationContext auth)"
            ),
            "{\n    public async Task",
            "{\n    private readonly IAuthenticationContext _auth = auth;\n\n    public async Task"
        );

        await AssertRewritten(
            Sdk.V8WithAuthenticationContext,
            source,
            Replace(
                Replace(
                    source,
                    PrimaryRead,
                    Replace(PrimaryShortSwitch, "authenticationContext.Current", "_auth.Current")
                ),
                "(IHttpContextAccessor httpContextAccessor, ",
                "("
            ),
            ExpectedWarning(source, PrimaryRead, Removed)
        );
    }

    [Theory]
    [InlineData("_httpContextAccessor.HttpContext.User.GetUserIdAsInt()")]
    [InlineData("_httpContextAccessor.HttpContext!.User.GetUserIdAsInt()")]
    [InlineData("_httpContextAccessor?.HttpContext?.User?.GetUserIdAsInt()")]
    [InlineData("this._httpContextAccessor.HttpContext?.User!.GetUserIdAsInt()")]
    [InlineData("(_httpContextAccessor.HttpContext)?.User.GetUserIdAsInt()")]
    public async Task EveryNullHandlingOfTheRead_IsRewritten(string read)
    {
        var source = Replace(Prefill, Read, read);

        await AssertRewritten(Sdk.V8, source, Prefilled, ExpectedWarning(source, read, Replaced));
    }

    [Fact]
    public async Task AReadInsideALargerExpression_IsParenthesized()
    {
        const string read = "_httpContextAccessor.HttpContext.User.GetUserIdAsInt()";
        var source = Replace(
            Prefill,
            "await _profileClient.GetUserProfile(userId.Value);",
            $"await _profileClient.GetUserProfile({read}.Value);"
        );

        await AssertRewritten(
            Sdk.V8,
            source,
            Replace(
                Prefilled,
                "await _profileClient.GetUserProfile(userId.Value);",
                """
                await _profileClient.GetUserProfile((_authenticationContext.Current switch
                                {
                                    global::Altinn.App.Core.Features.Auth.Authenticated.User user => user.UserId,
                                    global::Altinn.App.Core.Features.Auth.Authenticated.App app => (app.OnBehalfOf as global::Altinn.App.Core.Features.Auth.InitiatingClient.User)?.UserId,
                                    _ => null,
                                }).Value);
                """
            ),
            ExpectedWarning(source, Read, Replaced),
            ExpectedWarning(source, read)
        );
    }

    [Fact]
    public async Task AReadInAnInterpolatedString_IsRewrittenOnOneLine_WhichCSharp10Compiles()
    {
        const string email = "form.Email = profile.Email;";
        const string traced = "\n                form.TraceId = $\"Prefilled for user {";
        var source = Replace(Prefill, email, email + traced + Read + "}\";");

        var run = await AssertRewritten(
            Sdk.V8,
            source,
            Replace(
                Prefilled,
                email,
                email
                    + traced
                    + "(_authenticationContext.Current switch { "
                    + "global::Altinn.App.Core.Features.Auth.Authenticated.User user => user.UserId, "
                    + "global::Altinn.App.Core.Features.Auth.Authenticated.App app => (app.OnBehalfOf as global::Altinn.App.Core.Features.Auth.InitiatingClient.User)?.UserId, "
                    + "_ => null, })}\";"
            ),
            ExpectedWarning(source, Read, Replaced),
            ExpectedWarning(source, "form.TraceId")
        );
        // The compiler, not the parser, rejects a line break in the hole before C# 11.
        AssertCompilesAgainst(
            run,
            Project(Sdk.V9),
            new CSharpParseOptions(LanguageVersion.CSharp10),
            ModelsPath,
            ProcessorPath
        );
    }

    [Fact]
    public async Task TwoReadsInOneClass_AreBothRewritten_WithTheConstructorChangeSaidOnce()
    {
        const string helper = """

                    private int UserIdOrZero() => _httpContextAccessor.HttpContext?.User.GetUserIdAsInt() ?? 0;
            """;
        var source = Replace(Prefill, Constructor, Constructor + "\n" + helper);

        await AssertRewritten(
            Sdk.V8,
            source,
            Replace(
                Prefilled,
                Constructor,
                Constructor
                    + "\n"
                    + """

                            private int UserIdOrZero() => _authenticationContext.Current switch
                            {
                                global::Altinn.App.Core.Features.Auth.Authenticated.User user => user.UserId,
                                global::Altinn.App.Core.Features.Auth.Authenticated.App app => (app.OnBehalfOf as global::Altinn.App.Core.Features.Auth.InitiatingClient.User)?.UserId,
                                _ => null,
                            } ?? 0;
                    """
            ),
            ExpectedWarning(source, "_httpContextAccessor.HttpContext?.User.GetUserIdAsInt() ?? 0", Replaced),
            ExpectedWarning(source, $"int? userId = {Read}")
        );
    }

    [Theory]
    [InlineData("user", "Authenticated.User user => user.UserId", "Authenticated.User user2 => user2.UserId")]
    [InlineData("app", "Authenticated.App app => (app.OnBehalfOf", "Authenticated.App app2 => (app2.OnBehalfOf")]
    public async Task TheSwitchVariables_TakeNamesTheMethodDoesNotUse(string name, string arm, string renamed)
    {
        var source = Replace(
            Replace(Prefill, "UserProfile profile", $"UserProfile {name}"),
            "profile.Email",
            $"{name}.Email"
        );
        var expected = Replace(
            Replace(Replace(Prefilled, "UserProfile profile", $"UserProfile {name}"), "profile.Email", $"{name}.Email"),
            arm,
            renamed
        );

        await AssertRewritten(Sdk.V8, source, expected, ExpectedWarning(source, Read, Replaced));
    }

    [Fact]
    public async Task WindowsLineEndings_AreKept()
    {
        var source = Prefill.Replace("\n", "\r\n", StringComparison.Ordinal);

        await AssertRewritten(
            Sdk.V8,
            source,
            Prefilled.Replace("\n", "\r\n", StringComparison.Ordinal),
            ExpectedWarning(source, Read, Replaced)
        );
    }

    // --- B7: other code v9 runs only in a callback ------------------------------------------------

    private const string HookPrefill = """
        using System.Collections.Generic;
        using System.IO;
        using System.Threading;
        using System.Threading.Tasks;
        using Altinn.App.Clients.Fiks.FiksArkiv;
        using Altinn.App.Core.EFormidling.Interface;
        using Altinn.App.Core.Extensions;
        using Altinn.App.Core.Features;
        using Altinn.App.Core.Features.Payment.Processors;
        using Altinn.App.Core.Features.Signing;
        using Altinn.App.Core.Internal.Profile;
        using Altinn.Common.EFormidlingClient.Models.SBD;
        using Altinn.Platform.Profile.Models;
        using Altinn.Platform.Storage.Interface.Models;
        using Microsoft.AspNetCore.Http;

        namespace Altinn.App.logic
        {
            public class Hook : IHook
            {
                private readonly IHttpContextAccessor _httpContextAccessor;
                private readonly IProfileClient _profileClient;

                public Hook(IHttpContextAccessor httpContextAccessor, IProfileClient profileClient)
                {
                    _httpContextAccessor = httpContextAccessor;
                    _profileClient = profileClient;
                }

                public string Email { get; private set; }

                public async HookMethod
                {
                    int? userId = _httpContextAccessor.HttpContext?.User.GetUserIdAsInt();
                    if (userId is not null)
                    {
                        UserProfile profile = await _profileClient.GetUserProfile(userId.Value);
                        Email = profile.Email;
                    }

                    return default;
                }
            }
        }
        """;

    private const string HookPrefilled = """
        using System.Collections.Generic;
        using System.IO;
        using System.Threading;
        using System.Threading.Tasks;
        using Altinn.App.Clients.Fiks.FiksArkiv;
        using Altinn.App.Core.EFormidling.Interface;
        using Altinn.App.Core.Extensions;
        using Altinn.App.Core.Features;
        using Altinn.App.Core.Features.Payment.Processors;
        using Altinn.App.Core.Features.Signing;
        using Altinn.App.Core.Internal.Profile;
        using Altinn.Common.EFormidlingClient.Models.SBD;
        using Altinn.Platform.Profile.Models;
        using Altinn.Platform.Storage.Interface.Models;
        using Microsoft.AspNetCore.Http;

        namespace Altinn.App.logic
        {
            public class Hook : IHook
            {
                private readonly global::Altinn.App.Core.Features.Auth.IAuthenticationContext _authenticationContext;
                private readonly IProfileClient _profileClient;

                public Hook(global::Altinn.App.Core.Features.Auth.IAuthenticationContext authenticationContext, IProfileClient profileClient)
                {
                    _authenticationContext = authenticationContext;
                    _profileClient = profileClient;
                }

                public string Email { get; private set; }

                public async HookMethod
                {
                    int? userId = _authenticationContext.Current switch
                    {
                        global::Altinn.App.Core.Features.Auth.Authenticated.User user => user.UserId,
                        global::Altinn.App.Core.Features.Auth.Authenticated.App app => (app.OnBehalfOf as global::Altinn.App.Core.Features.Auth.InitiatingClient.User)?.UserId,
                        _ => null,
                    };
                    if (userId is not null)
                    {
                        UserProfile profile = await _profileClient.GetUserProfile(userId.Value);
                        Email = profile.Email;
                    }

                    return default;
                }
            }
        }
        """;

    private static string Hook(string hook, string contract, string method) =>
        Replace(Replace(hook, "IHook", contract), "HookMethod", method);

    private const string MetadataMethod =
        "Task<(string MetadataFilename, Stream Metadata)> GenerateEFormidlingMetadata(Instance instance)";

    [Theory]
    [InlineData(
        "ISigneeProvider",
        "Task<SigneeProviderResult> GetSignees(GetSigneesParameters parameters)",
        "ISigneeProvider.GetSignees"
    )]
    [InlineData("IEFormidlingMetadata", MetadataMethod, "IEFormidlingMetadata.GenerateEFormidlingMetadata")]
    [InlineData(
        "IEFormidlingReceivers",
        "Task<List<Receiver>> GetEFormidlingReceivers(Instance instance)",
        "IEFormidlingReceivers.GetEFormidlingReceivers"
    )]
    [InlineData(
        "IFiksArkivPayloadGenerator",
        "Task<IEnumerable<object>> GeneratePayload(string taskId, object instance, object recipient, string messageType, CancellationToken cancellationToken)",
        "IFiksArkivPayloadGenerator.GeneratePayload"
    )]
    public async Task ThePrefillInOtherCodeThatRunsInACallback_IsRewritten_AndTheMessageSaysWhatItRunsFor(
        string contract,
        string method,
        string runs
    )
    {
        var source = Hook(HookPrefill, contract, method);

        await AssertRewritten(
            Sdk.V8,
            HookPath,
            source,
            Hook(HookPrefilled, contract, method),
            ExpectedWarning(HookPath, runs, source, "int? userId", Replaced)
        );
    }

    [Fact]
    public async Task AClassThatImplementsSeveral_IsReportedWithTheFirstInTheScenariosOrder()
    {
        const string email = "public string Email { get; private set; }";
        const string metadata =
            "\n\n        public Task<(string MetadataFilename, Stream Metadata)> GenerateEFormidlingMetadata("
            + "Instance instance) => Task.FromResult<(string, Stream)>(default);";
        const string contract = "IEFormidlingReceivers, IEFormidlingMetadata";
        const string method = "Task<List<Receiver>> GetEFormidlingReceivers(Instance instance)";
        var source = Replace(Hook(HookPrefill, contract, method), email, email + metadata);

        await AssertRewritten(
            Sdk.V8,
            HookPath,
            source,
            Replace(Hook(HookPrefilled, contract, method), email, email + metadata),
            ExpectedWarning(
                HookPath,
                "IEFormidlingMetadata.GenerateEFormidlingMetadata",
                source,
                "int? userId",
                Replaced
            )
        );
    }

    [Theory]
    [InlineData(
        "IProcessExclusiveGateway",
        "Task<List<object>> FilterAsync(List<object> outgoingFlows, Instance instance)"
    )]
    [InlineData(
        "IPaymentProcessor",
        "Task<object> StartPayment(Instance instance, object orderDetails, string language)"
    )]
    public async Task CodeThatAlsoRunsInAUsersRequest_IsLeftAlone(string contract, string method)
    {
        await AssertLeftAlone(Sdk.V8, HookPath, Hook(HookPrefill, contract, method));
    }

    [Fact]
    public async Task AnEFormidlingMetadataClass_KeepsItsRewrite_ThroughTheSignatureMigrationAfterIt()
    {
        const string result = "return (instance.ToString(), Stream.Null);";
        var source = Replace(Hook(HookPrefill, "IEFormidlingMetadata", MetadataMethod), "return default;", result);
        var app = TestApp.Empty().WithFile(ModelsPath, Models).WithFile(HookPath, source);

        var run = await Run(
            Sdk.V8,
            app,
            new KnownScenarios(new UserIdFromHttpContextInCallbackCode()),
            new EFormidlingHookSignatures()
        );

        Assert.Equal(
            [
                ExpectedWarning(
                    HookPath,
                    "IEFormidlingMetadata.GenerateEFormidlingMetadata",
                    source,
                    "int? userId",
                    Replaced
                ),
            ],
            run.Step(Id).Findings
        );
        const string signature =
            "Task<(string MetadataFilename, Stream Metadata)> GenerateEFormidlingMetadata(IInstanceDataAccessor dataAccessor)";
        Assert.Equal(
            Replace(
                Replace(Hook(HookPrefilled, "IEFormidlingMetadata", signature), "return default;", result),
                "        {\n            int? userId",
                "        {\n            var instance = dataAccessor.Instance;\n            int? userId"
            ),
            run.Text(HookPath)
        );
        AssertCompilesAgainst(run, _v9WithItsEFormidlingMetadata.Value, ModelsPath, HookPath);
    }

    // --- B8: other reads of the user id -----------------------------------------------------------

    private static string WithClaimUsings(string source) =>
        Replace(
            Replace(
                source,
                "using System.Collections.Generic;",
                "using System.Collections.Generic;\nusing System.Linq;\nusing System.Security.Claims;"
            ),
            "using Microsoft.AspNetCore.Http;",
            "using AltinnCore.Authentication.Constants;\nusing Microsoft.AspNetCore.Http;"
        );

    private static string FromTheClaim(string prefill, string userId, string claim) =>
        Replace(
            WithClaimUsings(prefill),
            $"int? userId = {userId};",
            $"string claim = {claim};\n                int? userId = int.TryParse(claim, out var id) ? id : null;"
        );

    private const string ClaimSwitch =
        $"({Switch})?.ToString(global::System.Globalization.CultureInfo.InvariantCulture)";

    [Theory]
    [InlineData("Altinn.App.Core.Helpers.AuthenticationHelper.GetUserId(_httpContextAccessor.HttpContext)")]
    [InlineData("Altinn.App.Core.Helpers.AuthenticationHelper.GetUserId(_httpContextAccessor.HttpContext!)")]
    [InlineData("Altinn.App.Core.Helpers.AuthenticationHelper.GetUserId(this._httpContextAccessor?.HttpContext)")]
    public async Task AuthenticationHelperGetUserId_IsRewritten_ToAnIntThatIsZeroWithoutAUserId(string read)
    {
        var source = Replace(
            Prefill,
            $"int? userId = {Read};",
            $"int id = {read};\n                int? userId = id == 0 ? null : id;"
        );

        await AssertRewritten(
            Sdk.V8,
            source,
            Replace(
                Prefilled,
                $"int? userId = {Switch};",
                $"int id = ({Switch}) ?? 0;\n                int? userId = id == 0 ? null : id;"
            ),
            ExpectedWarning(source, read, Replaced, method: "GetUserId")
        );
    }

    [Theory]
    [InlineData("_httpContextAccessor.HttpContext?.User.FindFirst(\"urn:altinn:userid\")?.Value", "FindFirst")]
    [InlineData("_httpContextAccessor.HttpContext.User.FindFirst(AltinnCoreClaimTypes.UserId)?.Value", "FindFirst")]
    [InlineData("_httpContextAccessor.HttpContext?.User.FindFirstValue(AltinnCoreClaimTypes.UserId)", "FindFirstValue")]
    [InlineData("_httpContextAccessor.HttpContext!.User.FindFirstValue(\"urn:altinn:userid\")", "FindFirstValue")]
    public async Task TheUserIdClaimsValue_IsRewritten_ToTheUserIdsDigits(string read, string method)
    {
        var source = FromTheClaim(Prefill, Read, read);

        await AssertRewritten(
            Sdk.V8,
            source,
            FromTheClaim(Prefilled, Switch, ClaimSwitch),
            ExpectedWarning(source, read, Replaced, method: method)
        );
    }

    // --- Red team: constructor shapes the output must compile in --------------------------------

    private static async Task AssertCompilesAfterTheRewrite(string source)
    {
        var app = TestApp.Empty().WithFile(ModelsPath, Models).WithFile(ProcessorPath, source);
        var run = await Run(Sdk.V8, app);

        AssertCompilesAgainst(run, Project(Sdk.V9), ModelsPath, ProcessorPath);
    }

    [Theory]
    [InlineData("(IProfileClient profileClient, IHttpContextAccessor httpContextAccessor = null)", true)]
    [InlineData("(IProfileClient profileClient = null, IHttpContextAccessor httpContextAccessor = null)", false)]
    public async Task AnOptionalAccessorParameter_LeavesAConstructorThatCompiles(string parameters, bool usedElsewhere)
    {
        var source = Replace(
            Prefill,
            "(IHttpContextAccessor httpContextAccessor, IProfileClient profileClient)",
            parameters
        );
        if (usedElsewhere)
            source = Replace(source, Constructor, Constructor + "\n" + TraceMethod);

        await AssertCompilesAfterTheRewrite(source);
    }

    [Fact]
    public async Task AnAccessorFieldDeclaredTogetherWithAnother_KeepsTheOther()
    {
        var source = Replace(
            Prefill,
            Constructor,
            Constructor + "\n\n        private string TraceId() => _fallback.HttpContext?.TraceIdentifier;"
        );
        source = Replace(
            source,
            "private readonly IHttpContextAccessor _httpContextAccessor;",
            "private readonly IHttpContextAccessor _httpContextAccessor, _fallback;"
        );
        source = Replace(
            source,
            "(IHttpContextAccessor httpContextAccessor, IProfileClient profileClient)",
            "(IHttpContextAccessor httpContextAccessor, IProfileClient profileClient, IHttpContextAccessor fallback)"
        );
        source = Replace(
            source,
            "_httpContextAccessor = httpContextAccessor;",
            "_httpContextAccessor = httpContextAccessor;\n            _fallback = fallback;"
        );

        await AssertCompilesAfterTheRewrite(source);
    }

    [Fact]
    public async Task AReadInAnExpressionTree_LeavesCodeThatCompiles()
    {
        await AssertCompilesAfterTheRewrite(
            Replace(
                Prefill,
                Constructor,
                Constructor
                    + "\n\n        private System.Linq.Expressions.Expression<System.Func<Form, bool>> IsSubmitter() =>"
                    + "\n            form => form.UserId == _httpContextAccessor.HttpContext.User.GetUserIdAsInt();"
            )
        );
    }

    [Theory]
    [InlineData("from form in forms where form.UserId == {0} select form")]
    [InlineData("from form in forms let id = {0} where form.UserId == id select form")]
    [InlineData("from form in forms orderby form.UserId == {0} select form")]
    public async Task AReadInAQueryOverAnIQueryable_LeavesCodeThatCompiles(string query)
    {
        const string read = "_httpContextAccessor.HttpContext.User.GetUserIdAsInt()";
        await AssertCompilesAfterTheRewrite(
            Replace(
                Replace(
                    Prefill,
                    "using System.Collections.Generic;",
                    "using System.Collections.Generic;\nusing System.Linq;"
                ),
                Constructor,
                Constructor
                    + "\n\n        private IQueryable<Form> Submitted(IQueryable<Form> forms) =>"
                    + "\n            "
                    + string.Format(System.Globalization.CultureInfo.InvariantCulture, query, read)
                    + ";"
            )
        );
    }

    // --- B3: left alone -------------------------------------------------------------------------

    [Fact]
    public async Task AClassWithTwoConstructors_IsLeftAlone()
    {
        await AssertLeftAlone(
            Sdk.V8,
            Replace(
                Prefill,
                Constructor,
                Constructor
                    + """


                            public InstantiationProcessor(IHttpContextAccessor httpContextAccessor)
                                : this(httpContextAccessor, null) { }
                    """
            )
        );
    }

    [Fact]
    public async Task APrimaryConstructorWithAnotherConstructor_IsLeftAlone()
    {
        await AssertLeftAlone(
            Sdk.V8,
            Replace(
                PrimaryPrefill,
                "{\n    public async Task",
                "{\n    public InstantiationProcessor(IHttpContextAccessor httpContextAccessor)\n"
                    + "        : this(httpContextAccessor, null) { }\n\n    public async Task"
            )
        );
    }

    [Fact]
    public async Task ReadsThroughTwoAccessors_AreLeftAlone()
    {
        var source = Replace(
            Replace(
                Replace(
                    Prefill,
                    "private readonly IProfileClient _profileClient;",
                    "private readonly IProfileClient _profileClient;\n        private readonly IHttpContextAccessor _fallback;"
                ),
                "(IHttpContextAccessor httpContextAccessor, IProfileClient profileClient)",
                "(IHttpContextAccessor httpContextAccessor, IProfileClient profileClient, IHttpContextAccessor fallback)"
            ),
            Constructor,
            "            _profileClient = profileClient;\n            _fallback = fallback;\n        }\n\n"
                + "        private int? FallbackUserId() => _fallback.HttpContext?.User.GetUserIdAsInt();"
        );

        await AssertLeftAlone(Sdk.V8, source);
    }

    [Theory]
    [InlineData($"int? userId = {Read};", $"var _auth = prefill;\n                int? userId = {Read};")]
    [InlineData("Dictionary<string, string> prefill)", "Dictionary<string, string> _auth)")]
    public async Task AnAuthenticationContextHiddenWhereTheReadIs_IsLeftAlone(string old, string replacement)
    {
        await AssertLeftAlone(Sdk.V8WithAuthenticationContext, Replace(WithAuthenticationContext, old, replacement));
    }

    [Theory]
    [InlineData(
        false,
        "private readonly IProfileClient _profileClient;",
        "private readonly IProfileClient _profileClient;\n        private readonly string _authenticationContext = \"\";"
    )]
    [InlineData(
        false,
        "    public class InstantiationProcessor : IInstantiationProcessor",
        "    public class Base\n    {\n        protected string _authenticationContext;\n    }\n\n"
            + "    public class InstantiationProcessor : Base, IInstantiationProcessor"
    )]
    [InlineData(true, "if (data is Form form", "var authenticationContext = prefill;\n        if (data is Form form")]
    public async Task AClassThatUsesTheNamesOfTheNewFieldOrParameter_IsLeftAlone(
        bool primary,
        string old,
        string replacement
    )
    {
        await AssertLeftAlone(Sdk.V8, Replace(primary ? PrimaryPrefill : Prefill, old, replacement));
    }

    [Fact]
    public async Task APartialClassSplitAcrossFiles_IsLeftAlone()
    {
        var source = Replace(
            Prefill,
            "public class InstantiationProcessor",
            "public partial class InstantiationProcessor"
        );
        var extra = TestApp
            .Empty()
            .WithFile(
                "App/logic/InstantiationProcessor.Helpers.cs",
                "namespace Altinn.App.logic { public partial class InstantiationProcessor { } }"
            );

        await AssertLeftAlone(Sdk.V8, source, extra);
    }

    [Theory]
    [InlineData(
        "int? userId = accessor.HttpContext?.User.GetUserIdAsInt();",
        "public async Task DataCreation(Instance instance, object data, Dictionary<string, string> prefill)",
        "public async Task DataCreation(Instance instance, object data, Dictionary<string, string> prefill) { await Create(_httpContextAccessor, data); }\n\n        private async Task Create(IHttpContextAccessor accessor, object data)"
    )]
    [InlineData(
        "int? userId = Shared.HttpContext?.User.GetUserIdAsInt();",
        "private readonly IProfileClient _profileClient;",
        "private readonly IProfileClient _profileClient;\n        private static IHttpContextAccessor Shared;"
    )]
    [InlineData(
        "int? userId = UserId(_httpContextAccessor);",
        "private readonly IProfileClient _profileClient;",
        "private readonly IProfileClient _profileClient;\n\n        private static int? UserId(IHttpContextAccessor accessor) => accessor.HttpContext?.User.GetUserIdAsInt();"
    )]
    public async Task AnAccessorThatIsNotAnInstanceMemberOfTheClass_IsLeftAlone(
        string read,
        string old,
        string replacement
    )
    {
        await AssertLeftAlone(Sdk.V8, Replace(Replace(Prefill, $"int? userId = {Read};", read), old, replacement));
    }

    [Theory]
    [InlineData("int? userId = _httpContextAccessor.HttpContext?.User.GetPartyIdAsInt();")]
    [InlineData(
        "int? userId = (await Altinn.App.Core.Helpers.UserHelper.GetUserContext(_httpContextAccessor.HttpContext)).UserId;"
    )]
    [InlineData(
        "int? userId = _httpContextAccessor.HttpContext.Request.Headers[\"Authorization\"].Count == 0 ? null : 0;"
    )]
    [InlineData("int? userId = ClaimsPrincipalExtensions.GetUserIdAsInt(_httpContextAccessor.HttpContext.User);")]
    [InlineData("int? userId = _httpContextAccessor.HttpContext?.User.GetUserIdAsInt().GetValueOrDefault();")]
    [InlineData(
        "int? userId = int.TryParse(_httpContextAccessor.HttpContext?.User.FindFirst(\"urn:altinn:partyid\")?.Value, out var id) ? id : null;"
    )]
    [InlineData(
        "int? userId = int.TryParse(_httpContextAccessor.HttpContext?.User.FindFirstValue(AltinnCoreClaimTypes.PartyID), out var id) ? id : null;"
    )]
    [InlineData(
        "int? userId = int.TryParse(_httpContextAccessor.HttpContext.User.FindFirst(AltinnCoreClaimTypes.UserId).Value, out var id) ? id : null;"
    )]
    [InlineData(
        "int? userId = int.TryParse(_httpContextAccessor.HttpContext.User.FindFirst(AltinnCoreClaimTypes.UserId)?.Value.Trim(), out var id) ? id : null;"
    )]
    [InlineData(
        "int? userId = _httpContextAccessor.HttpContext.User.FindFirst(AltinnCoreClaimTypes.UserId) is null ? null : 0;"
    )]
    [InlineData(
        "int? userId = _httpContextAccessor.HttpContext.User.FindFirst(AltinnCoreClaimTypes.UserId)?.Issuer == \"\" ? null : 0;"
    )]
    [InlineData(
        "int? userId = int.TryParse(_httpContextAccessor.HttpContext.User.FindFirst(claim => claim.Type == AltinnCoreClaimTypes.UserId)?.Value, out var id) ? id : null;"
    )]
    [InlineData(
        "int? userId = int.TryParse(_httpContextAccessor.HttpContext.User.Claims.FirstOrDefault(claim => claim.Type == AltinnCoreClaimTypes.UserId)?.Value, out var id) ? id : null;"
    )]
    public async Task OtherReadsOfTheUser_AreLeftAlone(string read)
    {
        await AssertLeftAlone(Sdk.V8, Replace(WithClaimUsings(Prefill), $"int? userId = {Read};", read));
    }

    [Fact]
    public async Task AnAuthenticatedUserTest_IsLeftAlone()
    {
        await AssertLeftAlone(
            Sdk.V8WithAuthenticationContext,
            Replace(
                WithAuthenticationContext,
                $"int? userId = {Read};",
                "int? userId = _auth.Current is Authenticated.User user ? user.UserId : null;"
            )
        );
    }

    [Fact]
    public async Task AClassThatIsNotAnInstantiationProcessor_IsLeftAlone()
    {
        await AssertLeftAlone(
            Sdk.V8,
            Replace(
                Prefill,
                "public class InstantiationProcessor : IInstantiationProcessor",
                "public class InstantiationProcessor"
            )
        );
    }

    [Theory]
    [InlineData(
        "_profileClient = profileClient;",
        "_profileClient = profileClient;\n            _ = _httpContextAccessor.HttpContext?.User.GetUserIdAsInt();"
    )]
    [InlineData(
        "int? userId = null;",
        "int? userId = null;\n                _httpContextAccessor.HttpContext?.User.GetUserIdAsInt();"
    )]
    public async Task AReadInAConstructorOrWhoseValueIsDiscarded_IsLeftAlone(string old, string replacement)
    {
        await AssertLeftAlone(
            Sdk.V8,
            Replace(Replace(Prefill, $"int? userId = {Read};", "int? userId = null;"), old, replacement)
        );
    }

    [Fact]
    public async Task AReadInAnInitializer_IsLeftAlone()
    {
        await AssertLeftAlone(
            Sdk.V8,
            Replace(
                Replace(PrimaryPrefill, PrimaryRead, "UserId"),
                "{\n    public async Task",
                $"{{\n    private int? UserId {{ get; }} = {PrimaryRead};\n\n    public async Task"
            )
        );
    }

    [Fact]
    public async Task AClassTheAppConstructs_IsLeftAlone()
    {
        var extra = TestApp
            .Empty()
            .WithFile(
                "App/Program.cs",
                "namespace Altinn.App { public static class Factory { public static object Create() => new Altinn.App.logic.InstantiationProcessor(null, null); } }"
            );

        await AssertLeftAlone(Sdk.V8, Prefill, extra);
    }

    [Theory]
    [InlineData("ActivatorUtilities.CreateInstance<Altinn.App.logic.InstantiationProcessor>(services, accessor)")]
    [InlineData(
        "ActivatorUtilities.CreateInstance(services, typeof(Altinn.App.logic.InstantiationProcessor), accessor)"
    )]
    public async Task AClassTheAppConstructsThroughActivatorUtilities_IsLeftAlone(string creation)
    {
        var extra = TestApp
            .Empty()
            .WithFile(
                "App/Program.cs",
                "using System; using Microsoft.AspNetCore.Http; using Microsoft.Extensions.DependencyInjection; "
                    + "namespace Altinn.App { public static class Factory { "
                    + $"public static object Create(IServiceProvider services, IHttpContextAccessor accessor) => {creation}; }} }}"
            );

        await AssertLeftAlone(Sdk.V8, Prefill, extra);
    }

    [Fact]
    public async Task AClassTheAppDerivesFrom_IsLeftAlone()
    {
        var extra = TestApp
            .Empty()
            .WithFile(
                "App/Program.cs",
                "namespace Altinn.App { public class Derived : Altinn.App.logic.InstantiationProcessor { public Derived() : base(null, null) { } } }"
            );

        await AssertLeftAlone(Sdk.V8, Prefill, extra);
    }

    [Fact]
    public async Task AnAccessorAssignedThroughAnExpressionOtherThanThis_IsLeftAlone()
    {
        var source = Replace(
            Replace(
                Replace(
                    Prefill,
                    "private readonly IHttpContextAccessor _httpContextAccessor;",
                    "private IHttpContextAccessor _httpContextAccessor;"
                ),
                "_httpContextAccessor = httpContextAccessor;",
                "Registered()._httpContextAccessor = httpContextAccessor;"
            ),
            Constructor,
            Constructor + "\n\n        private InstantiationProcessor Registered() => this;"
        );

        await AssertLeftAlone(Sdk.V8, source);
    }

    [Fact]
    public async Task AClassWithCodeExcludedByAPreprocessorCondition_IsLeftAlone()
    {
        await AssertLeftAlone(
            Sdk.V8,
            Replace(
                Prefill,
                Constructor,
                Constructor
                    + "\n\n#if NEVER\n        private string Trace() => _httpContextAccessor.HttpContext.TraceIdentifier;\n#endif"
            )
        );
    }

    // --- Added type names, legacy encoding, without a compilation, and once more -----------------

    [Fact]
    public async Task WritesShortTypeNamesWhenTheirNamespacesAreImported_AndQualifiesWhenShadowed()
    {
        const string read = "_httpContextAccessor.HttpContext?.User.FindFirstValue(AltinnCoreClaimTypes.UserId)";
        var source = Replace(
            Replace(
                FromTheClaim(Prefill, Read, read),
                "using System.Collections.Generic;",
                "using System.Collections.Generic;\nusing System.Globalization;"
            ),
            "using Altinn.App.Core.Features;",
            "using Altinn.App.Core.Features;\nusing Altinn.App.Core.Features.Auth;"
        );
        var expected = Replace(
                Replace(
                    FromTheClaim(Prefilled, Switch, ClaimSwitch),
                    "using System.Collections.Generic;",
                    "using System.Collections.Generic;\nusing System.Globalization;"
                ),
                "using Altinn.App.Core.Features;",
                "using Altinn.App.Core.Features;\nusing Altinn.App.Core.Features.Auth;"
            )
            .Replace("global::Altinn.App.Core.Features.Auth.", "", StringComparison.Ordinal)
            .Replace("global::System.Globalization.", "", StringComparison.Ordinal);

        await AssertRewritten(
            Sdk.V8WithAuthenticationContext,
            source,
            expected,
            ExpectedWarning(source, read, Replaced, method: "FindFirstValue")
        );

        // When the app declares a type of the same name, TypeNames.Written falls back to global::.
        var shadowed = TestApp
            .Empty()
            .WithFile(ModelsPath, Models)
            .WithFile(ProcessorPath, source)
            .WithFile("App/Shadow.cs", "namespace Altinn.App.Other { public class InitiatingClient { } }");
        var run = await Run(Sdk.V8WithAuthenticationContext, shadowed);
        Assert.Contains("global::Altinn.App.Core.Features.Auth.InitiatingClient.User", run.Text(ProcessorPath));
        AssertCompilesAgainst(run, Project(Sdk.V9), ModelsPath, ProcessorPath, "App/Shadow.cs");
    }

    [Theory]
    [InlineData(
        "private readonly IHttpContextAccessor _httpContextAccessor;",
        "private readonly IHttpContextAccessor _httpContextAccessor; // brukerens økt"
    )]
    [InlineData(
        "if (data is Form form)",
        "// Fyll ut e-posten til innsenderen før skjemaet åpnes\n                if (data is Form form)"
    )]
    public async Task ALatin1FileWithNonAsciiComments_IsRewrittenAndKeepsItsEncoding(string old, string replacement)
    {
        var source = Replace(Prefill, old, replacement);
        var bytes = Encoding.Latin1.GetBytes(source);
        var app = TestApp.Empty().WithFile(ModelsPath, Models).WithFile(ProcessorPath, bytes);

        var run = await Run(Sdk.V8, app);

        Assert.Single(run.Step(Id).Findings);
        var expectedText = Replace(
            Prefilled,
            old == "private readonly IHttpContextAccessor _httpContextAccessor;"
                ? "private readonly global::Altinn.App.Core.Features.Auth.IAuthenticationContext _authenticationContext;"
                : old,
            old == "private readonly IHttpContextAccessor _httpContextAccessor;"
                ? "private readonly global::Altinn.App.Core.Features.Auth.IAuthenticationContext _authenticationContext; // brukerens økt"
                : replacement
        );
        Assert.Equal(
            Encoding.Latin1.GetBytes(expectedText),
            run.Result.Find(AppPath.Parse(ProcessorPath))?.Content.Bytes.ToArray()
        );
    }

    [Fact]
    public async Task WithoutSemanticModels_ChangesNothingAndSaysNotChecked()
    {
        var app = TestApp.Empty().WithFile(ModelsPath, Models).WithFile(ProcessorPath, Prefill);
        var snapshot = UpgradeRun.Snapshot(app).Given(V8Code.Analysis, null);

        var run = await UpgradeRun.Of(snapshot, new KnownScenarios(new UserIdFromHttpContextInCallbackCode()));

        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("csharp.rewrite.scenariosNotChecked", finding.Code);
        Assert.Equal(FindingKind.Unchanged, finding.Kind);
        Assert.Equal(Prefill, run.Text(ProcessorPath));
    }

    [Fact]
    public async Task RunningAgain_FindsNothing()
    {
        var app = TestApp.Empty().WithFile(ModelsPath, Models).WithFile(ProcessorPath, Prefill);
        var first = await Run(Sdk.V8, app);
        Assert.Single(first.Step(Id).Findings);

        var secondV8 = await UpgradeRun.Of(
            first.Result.Given(V8Code.Analysis, Project(Sdk.V8)),
            new KnownScenarios(new UserIdFromHttpContextInCallbackCode())
        );
        var secondV9 = await UpgradeRun.Of(
            first.Result.Given(V8Code.Analysis, Project(Sdk.V9)),
            new KnownScenarios(new UserIdFromHttpContextInCallbackCode())
        );

        Assert.Empty(secondV8.Step(Id).Findings);
        Assert.Empty(secondV9.Step(Id).Findings);
        Assert.Equal(Prefilled, secondV9.Text(ProcessorPath));
    }

    [Fact]
    public async Task CultureInfoProperty_QualifiesCultureInfoInToString()
    {
        var source = """
            using System.Collections.Generic;
            using System.Globalization;
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.Platform.Storage.Interface.Models;
            using Microsoft.AspNetCore.Http;

            public class Processor(IHttpContextAccessor accessor) : IInstantiationProcessor
            {
                public string CultureInfo => "nb";

                public Task DataCreation(Instance instance, object data, Dictionary<string, string> prefill)
                {
                    prefill["id"] = accessor.HttpContext.User.FindFirst("urn:altinn:userid")?.Value;
                    return Task.CompletedTask;
                }
            }
            """;

        var run = await Run(Sdk.V8, TestApp.Empty().WithFile(ProcessorPath, source));

        Assert.Contains(
            "?.ToString(global::System.Globalization.CultureInfo.InvariantCulture)",
            run.Text(ProcessorPath),
            StringComparison.Ordinal
        );
        AssertCompilesAgainst(run, Project(Sdk.V9), ProcessorPath);
    }
}
