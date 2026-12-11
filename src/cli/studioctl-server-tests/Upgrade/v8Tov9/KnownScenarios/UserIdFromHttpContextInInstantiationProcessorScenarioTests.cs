using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.KnownScenarios;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Studioctl.Tests.Upgrade.v8Tov9.KnownScenarios;

public sealed class UserIdFromHttpContextInInstantiationProcessorScenarioTests : IDisposable
{
    /// <summary>
    /// The library an app compiles against.
    /// </summary>
    public enum Sdk
    {
        /// <summary>
        /// 8.0 to 8.5: no <c>IAuthenticationContext</c>.
        /// </summary>
        V8,

        /// <summary>
        /// 8.6 and later: <c>IAuthenticationContext</c> and <c>Authenticated.User</c>.
        /// </summary>
        V8WithAuthenticationContext,

        /// <summary>
        /// 9: also <c>Authenticated.App</c> and <c>InitiatingClient</c>.
        /// </summary>
        V9,
    }

    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private string AppFolder => Path.Combine(_app.Root, "App");

    private static readonly string ProcessorPath = Path.Combine("logic", "InstantiationProcessor.cs");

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

    private static readonly Lazy<MetadataReference> _v8 = new(static () =>
        SemanticScannerFactory.EmitStubAssembly("Altinn.App.Core", StubTypes)
    );

    private static readonly Lazy<MetadataReference> _v8WithAuthenticationContext = new(static () =>
        SemanticScannerFactory.EmitStubAssembly("Altinn.App.Core", StubTypes + AuthenticationContext + V8Authenticated)
    );

    private static readonly Lazy<MetadataReference> _v9 = new(static () =>
        SemanticScannerFactory.EmitStubAssembly("Altinn.App.Core", StubTypes + AuthenticationContext + V9Authenticated)
    );

    private static MetadataReference Stub(Sdk sdk) =>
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

    /// <summary>
    /// A prefill of the submitter's email in DataCreation, as the apps the scenario was seen in have.
    /// </summary>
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

    private const string Rewritten =
        "now reads the user id from IAuthenticationContext instead of the HTTP context. v9 runs "
        + "IInstantiationProcessor.DataCreation in a workflow engine callback, whose HTTP context holds no user.";

    private const string Added = " Added an IAuthenticationContext parameter to the constructor.";
    private const string Replaced =
        " Replaced the constructor's IHttpContextAccessor parameter with an IAuthenticationContext.";
    private const string Removed =
        " Removed the constructor's IHttpContextAccessor parameter, which nothing else used.";

    private static UpgradeMessage Warning(string source, string read, string note = "") =>
        new($"{ProcessorPath}:{LineOf(source, read)}: {Rewritten}{note}", UpgradeMessageStatus.Warning);

    /// <summary>
    /// The line <paramref name="text"/> first occurs on in <paramref name="source"/>.
    /// </summary>
    private static int LineOf(string source, string text)
    {
        var index = source.IndexOf(text, StringComparison.Ordinal);
        return index < 0
            ? throw new ArgumentException($"Not in the fixture: {text}", nameof(text))
            : source[..index].Count(static c => c == '\n') + 1;
    }

    /// <summary>
    /// <paramref name="text"/> with <paramref name="old"/> replaced, which must occur in it.
    /// </summary>
    private static string Replace(string text, string old, string replacement) =>
        text.Contains(old, StringComparison.Ordinal)
            ? text.Replace(old, replacement, StringComparison.Ordinal)
            : throw new ArgumentException($"Not in the fixture: {old}", nameof(old));

    /// <summary>
    /// Writes the models and the file at <paramref name="path"/>, and scans the app.
    /// </summary>
    private CSharpSourceScanner Scanner(Sdk sdk, string path, string source)
    {
        _app.Write("Models.cs", Models);
        _app.Write(path, source);
        return SemanticScannerFactory.CreateScanner(AppFolder, Stub(sdk));
    }

    private static MigrationResult Apply(CSharpSourceScanner scanner) =>
        new UserIdFromHttpContextInInstantiationProcessorScenario().Apply(scanner);

    /// <summary>
    /// Asserts that the scenario turns <paramref name="source"/> into <paramref name="expected"/>, which parses, with
    /// <paramref name="messages"/>, and that the app then compiles against v9.
    /// </summary>
    private void AssertRewritten(Sdk sdk, string source, string expected, params UpgradeMessage[] messages)
    {
        var scanner = Scanner(sdk, ProcessorPath, source);

        var result = Apply(scanner);

        var migrated = _app.Read(ProcessorPath);
        Assert.Equal(expected, migrated);
        Assert.Empty(CSharpSyntaxTree.ParseText(migrated).GetDiagnostics());
        Assert.Equal(messages, result.Messages);
        var errors = SemanticScannerFactory.CompileErrors(AppFolder, Stub(Sdk.V9));
        Assert.True(errors.Count == 0, "The rewritten app does not compile against v9:\n" + string.Join("\n", errors));
    }

    /// <summary>
    /// Asserts that the scenario leaves <paramref name="source"/> as it is, without a message.
    /// </summary>
    private void AssertLeftAlone(Sdk sdk, string source)
    {
        var scanner = Scanner(sdk, ProcessorPath, source);

        var result = Apply(scanner);

        Assert.Empty(result.Messages);
        Assert.Equal(source, _app.Read(ProcessorPath));
    }

    // --- B1: the issue's prefill -----------------------------------------------------------------

    [Fact]
    public void ThePrefill_ReadsTheUserIdFromTheAuthenticationContext_InPlaceOfTheAccessorNothingElseUses()
    {
        AssertRewritten(Sdk.V8, Prefill, Prefilled, Warning(Prefill, Read, Replaced));
    }

    private const string TraceMethod = """

                private string TraceId() => _httpContextAccessor.HttpContext?.TraceIdentifier;
        """;

    private const string Constructor = """
                    _profileClient = profileClient;
                }
        """;

    /// <summary>
    /// <paramref name="prefilled"/> with the accessor's field, declared as <paramref name="field"/>, its parameter and
    /// its assignment kept before those of the new dependency.
    /// </summary>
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
    public void AnAccessorUsedElsewhere_IsKept_AndTheAuthenticationContextAddedNextToIt()
    {
        var source = Replace(Prefill, Constructor, Constructor + "\n" + TraceMethod);

        AssertRewritten(
            Sdk.V8,
            source,
            WithTheAccessorKept(
                Replace(Prefilled, Constructor, Constructor + "\n" + TraceMethod),
                "private readonly IHttpContextAccessor _httpContextAccessor;"
            ),
            Warning(source, Read, Added)
        );
    }

    [Theory]
    [InlineData("protected")]
    [InlineData("internal")]
    public void AnAccessorOtherCodeCanReach_IsKept_AndTheAuthenticationContextAddedNextToIt(string accessibility)
    {
        var field = $"{accessibility} readonly IHttpContextAccessor _httpContextAccessor;";
        var source = Replace(Prefill, "private readonly IHttpContextAccessor _httpContextAccessor;", field);

        AssertRewritten(Sdk.V8, source, WithTheAccessorKept(Prefilled, field), Warning(source, Read, Added));
    }

    [Fact]
    public void AGuardedAssignmentAndConstructorParametersOnTheirOwnLines_KeepTheirLayout()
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

        AssertRewritten(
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
            Warning(kept, Read, Added)
        );
    }

    [Fact]
    public void AGuardedAssignment_IsReplacedWhenTheAccessorIsNotUsedElsewhere()
    {
        var source = Replace(
            Replace(Prefill, "using System.Collections.Generic;", "using System;\nusing System.Collections.Generic;"),
            "_httpContextAccessor = httpContextAccessor;",
            "_httpContextAccessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));"
        );

        AssertRewritten(
            Sdk.V8,
            source,
            Replace(Prefilled, "using System.Collections.Generic;", "using System;\nusing System.Collections.Generic;"),
            Warning(source, Read, Replaced)
        );
    }

    // --- B2: other shapes of the same read and dependency ----------------------------------------

    [Fact]
    public void AnAutoPropertyAccessor_IsReplacedWithAField()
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

        AssertRewritten(Sdk.V8, source, Prefilled, Warning(source, "HttpContextAccessor.HttpContext", Replaced));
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

    private const string PrimaryParameters = "(IHttpContextAccessor httpContextAccessor, IProfileClient profileClient)";

    [Fact]
    public void APrimaryConstructorParameter_IsReplaced()
    {
        AssertRewritten(
            Sdk.V8,
            PrimaryPrefill,
            Replace(
                Replace(PrimaryPrefill, PrimaryRead, PrimarySwitch),
                PrimaryParameters,
                "(global::Altinn.App.Core.Features.Auth.IAuthenticationContext authenticationContext, IProfileClient profileClient)"
            ),
            Warning(PrimaryPrefill, PrimaryRead, Replaced)
        );
    }

    [Fact]
    public void APrimaryConstructorParameterUsedElsewhere_IsKept_AndOneAddedAfterIt()
    {
        var source = Replace(
            PrimaryPrefill,
            "form.Email = profile.Email;",
            "form.Email = profile.Email;\n            form.TraceId = httpContextAccessor.HttpContext?.TraceIdentifier;"
        );

        AssertRewritten(
            Sdk.V8,
            source,
            Replace(
                Replace(source, PrimaryRead, PrimarySwitch),
                PrimaryParameters,
                "(IHttpContextAccessor httpContextAccessor, global::Altinn.App.Core.Features.Auth.IAuthenticationContext authenticationContext, IProfileClient profileClient)"
            ),
            Warning(source, PrimaryRead, Added)
        );
    }

    [Fact]
    public void AFieldInitializedFromAPrimaryConstructorParameter_IsRemoved_AndTheParameterReplaced()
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

        AssertRewritten(
            Sdk.V8,
            source,
            Replace(
                Replace(PrimaryPrefill, PrimaryRead, PrimarySwitch),
                PrimaryParameters,
                "(global::Altinn.App.Core.Features.Auth.IAuthenticationContext authenticationContext, IProfileClient profileClient)"
            ),
            Warning(source, "_" + PrimaryRead, Replaced)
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
    public void AnExistingAuthenticationContext_IsUsed_AndTheAccessorRemoved()
    {
        AssertRewritten(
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
            """,
            Warning(WithAuthenticationContext, Read, Removed)
        );
    }

    [Fact]
    public void AnExistingAuthenticationContext_IsUsed_AndAnAccessorUsedElsewhereKept()
    {
        const string constructor = """
                        _httpContextAccessor = httpContextAccessor;
                    }
            """;
        var source = Replace(WithAuthenticationContext, constructor, constructor + "\n" + TraceMethod);

        AssertRewritten(
            Sdk.V8WithAuthenticationContext,
            source,
            Replace(source, Read, Replace(Switch, "_authenticationContext", "_auth")),
            Warning(source, Read)
        );
    }

    [Fact]
    public void AnExistingAuthenticationContextInAPrimaryConstructor_IsUsed_AndTheAccessorRemoved()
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

        AssertRewritten(
            Sdk.V8WithAuthenticationContext,
            source,
            Replace(
                Replace(source, PrimaryRead, Replace(PrimarySwitch, "authenticationContext.Current", "auth.Current")),
                ", IHttpContextAccessor httpContextAccessor)",
                ")"
            ),
            Warning(source, PrimaryRead, Removed)
        );
    }

    [Fact]
    public void AStaticAuthenticationContext_IsNotUsed()
    {
        const string profileClient = "private readonly IProfileClient _profileClient;";
        const string shared =
            "\n        private static readonly global::Altinn.App.Core.Features.Auth.IAuthenticationContext Shared = null;";
        var source = Replace(Prefill, profileClient, profileClient + shared);

        AssertRewritten(
            Sdk.V8WithAuthenticationContext,
            source,
            Replace(Prefilled, profileClient, profileClient + shared),
            Warning(source, Read, Replaced)
        );
    }

    [Theory]
    [InlineData("_httpContextAccessor.HttpContext.User.GetUserIdAsInt()")]
    [InlineData("_httpContextAccessor.HttpContext!.User.GetUserIdAsInt()")]
    [InlineData("_httpContextAccessor?.HttpContext?.User?.GetUserIdAsInt()")]
    [InlineData("this._httpContextAccessor.HttpContext?.User!.GetUserIdAsInt()")]
    [InlineData("(_httpContextAccessor.HttpContext)?.User.GetUserIdAsInt()")]
    public void EveryNullHandlingOfTheRead_IsRewritten(string read)
    {
        var source = Replace(Prefill, Read, read);

        AssertRewritten(Sdk.V8, source, Prefilled, Warning(source, read, Replaced));
    }

    [Fact]
    public void AReadInsideALargerExpression_IsParenthesized()
    {
        const string read = "_httpContextAccessor.HttpContext.User.GetUserIdAsInt()";
        var source = Replace(
            Prefill,
            "await _profileClient.GetUserProfile(userId.Value);",
            $"await _profileClient.GetUserProfile({read}.Value);"
        );

        AssertRewritten(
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
            Warning(source, Read, Replaced),
            Warning(source, read)
        );
    }

    [Fact]
    public void TwoReadsInOneClass_AreBothRewritten_WithTheConstructorChangeSaidOnce()
    {
        const string helper = """

                    private int UserIdOrZero() => _httpContextAccessor.HttpContext?.User.GetUserIdAsInt() ?? 0;
            """;
        var source = Replace(Prefill, Constructor, Constructor + "\n" + helper);

        AssertRewritten(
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
            Warning(source, "_httpContextAccessor.HttpContext?.User.GetUserIdAsInt() ?? 0", Replaced),
            Warning(source, $"int? userId = {Read}")
        );
    }

    [Theory]
    [InlineData("user", "Authenticated.User user => user.UserId", "Authenticated.User user2 => user2.UserId")]
    [InlineData("app", "Authenticated.App app => (app.OnBehalfOf", "Authenticated.App app2 => (app2.OnBehalfOf")]
    public void TheSwitchVariables_TakeNamesTheMethodDoesNotUse(string name, string arm, string renamed)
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

        AssertRewritten(Sdk.V8, source, expected, Warning(source, Read, Replaced));
    }

    [Fact]
    public void WindowsLineEndings_AreKept()
    {
        var source = Prefill.Replace("\n", "\r\n", StringComparison.Ordinal);

        AssertRewritten(
            Sdk.V8,
            source,
            Prefilled.Replace("\n", "\r\n", StringComparison.Ordinal),
            Warning(source, Read, Replaced)
        );
    }

    // --- Red team: constructor shapes the output must compile in --------------------------------

    /// <summary>
    /// Asserts that the app compiles against v9 once the scenario has run on <paramref name="source"/>.
    /// </summary>
    private void AssertCompilesAfterTheRewrite(string source)
    {
        Apply(Scanner(Sdk.V8, ProcessorPath, source));

        var errors = SemanticScannerFactory.CompileErrors(AppFolder, Stub(Sdk.V9));
        Assert.True(errors.Count == 0, "The rewritten app does not compile against v9:\n" + string.Join("\n", errors));
    }

    [Theory]
    [InlineData("(IProfileClient profileClient, IHttpContextAccessor httpContextAccessor = null)", true)]
    [InlineData("(IProfileClient profileClient = null, IHttpContextAccessor httpContextAccessor = null)", false)]
    public void AnOptionalAccessorParameter_LeavesAConstructorThatCompiles(string parameters, bool usedElsewhere)
    {
        var source = Replace(
            Prefill,
            "(IHttpContextAccessor httpContextAccessor, IProfileClient profileClient)",
            parameters
        );
        if (usedElsewhere)
        {
            source = Replace(source, Constructor, Constructor + "\n" + TraceMethod);
        }

        AssertCompilesAfterTheRewrite(source);
    }

    [Fact]
    public void AnAccessorFieldDeclaredTogetherWithAnother_KeepsTheOther()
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

        AssertCompilesAfterTheRewrite(source);
    }

    [Fact]
    public void AReadInAnExpressionTree_LeavesCodeThatCompiles()
    {
        AssertCompilesAfterTheRewrite(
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
    public void AReadInAQueryOverAnIQueryable_LeavesCodeThatCompiles(string query)
    {
        var read = "_httpContextAccessor.HttpContext.User.GetUserIdAsInt()";
        AssertCompilesAfterTheRewrite(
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
    public void AClassWithTwoConstructors_IsLeftAlone()
    {
        AssertLeftAlone(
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
    public void APrimaryConstructorWithAnotherConstructor_IsLeftAlone()
    {
        AssertLeftAlone(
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
    public void ReadsThroughTwoAccessors_AreLeftAlone()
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

        AssertLeftAlone(Sdk.V8, source);
    }

    [Theory]
    [InlineData($"int? userId = {Read};", $"var _auth = prefill;\n                int? userId = {Read};")]
    [InlineData("Dictionary<string, string> prefill)", "Dictionary<string, string> _auth)")]
    public void AnAuthenticationContextHiddenWhereTheReadIs_IsLeftAlone(string old, string replacement)
    {
        AssertLeftAlone(Sdk.V8WithAuthenticationContext, Replace(WithAuthenticationContext, old, replacement));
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
    public void AClassThatUsesTheNamesOfTheNewFieldOrParameter_IsLeftAlone(bool primary, string old, string replacement)
    {
        AssertLeftAlone(Sdk.V8, Replace(primary ? PrimaryPrefill : Prefill, old, replacement));
    }

    [Fact]
    public void APartialClassSplitAcrossFiles_IsLeftAlone()
    {
        var source = Replace(
            Prefill,
            "public class InstantiationProcessor",
            "public partial class InstantiationProcessor"
        );
        _app.Write(
            Path.Combine("logic", "InstantiationProcessor.Helpers.cs"),
            "namespace Altinn.App.logic { public partial class InstantiationProcessor { } }"
        );

        AssertLeftAlone(Sdk.V8, source);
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
    public void AnAccessorThatIsNotAnInstanceMemberOfTheClass_IsLeftAlone(string read, string old, string replacement)
    {
        AssertLeftAlone(Sdk.V8, Replace(Replace(Prefill, $"int? userId = {Read};", read), old, replacement));
    }

    [Theory]
    [InlineData("int? userId = _httpContextAccessor.HttpContext?.User.GetPartyIdAsInt();")]
    [InlineData(
        "int? userId = int.TryParse(_httpContextAccessor.HttpContext?.User.FindFirst(\"urn:altinn:userid\")?.Value, out var id) ? id : null;"
    )]
    [InlineData(
        "int? userId = (await Altinn.App.Core.Helpers.UserHelper.GetUserContext(_httpContextAccessor.HttpContext)).UserId;"
    )]
    [InlineData(
        "int? userId = _httpContextAccessor.HttpContext.Request.Headers[\"Authorization\"].Count == 0 ? null : 0;"
    )]
    [InlineData("int? userId = ClaimsPrincipalExtensions.GetUserIdAsInt(_httpContextAccessor.HttpContext.User);")]
    [InlineData("int? userId = _httpContextAccessor.HttpContext?.User.GetUserIdAsInt().GetValueOrDefault();")]
    public void OtherReadsOfTheUser_AreLeftAlone(string read)
    {
        AssertLeftAlone(Sdk.V8, Replace(Prefill, $"int? userId = {Read};", read));
    }

    [Fact]
    public void AnAuthenticatedUserTest_IsLeftAlone()
    {
        AssertLeftAlone(
            Sdk.V8WithAuthenticationContext,
            Replace(
                WithAuthenticationContext,
                $"int? userId = {Read};",
                "int? userId = _auth.Current is Authenticated.User user ? user.UserId : null;"
            )
        );
    }

    [Fact]
    public void AClassThatIsNotAnInstantiationProcessor_IsLeftAlone()
    {
        AssertLeftAlone(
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
    public void AReadInAConstructorOrWhoseValueIsDiscarded_IsLeftAlone(string old, string replacement)
    {
        AssertLeftAlone(
            Sdk.V8,
            Replace(Replace(Prefill, $"int? userId = {Read};", "int? userId = null;"), old, replacement)
        );
    }

    [Fact]
    public void AReadInAnInitializer_IsLeftAlone()
    {
        AssertLeftAlone(
            Sdk.V8,
            Replace(
                Replace(PrimaryPrefill, PrimaryRead, "UserId"),
                "{\n    public async Task",
                $"{{\n    private int? UserId {{ get; }} = {PrimaryRead};\n\n    public async Task"
            )
        );
    }

    [Fact]
    public void AClassTheAppConstructs_IsLeftAlone()
    {
        _app.Write(
            "Program.cs",
            "namespace Altinn.App { public static class Factory { public static object Create() => new Altinn.App.logic.InstantiationProcessor(null, null); } }"
        );

        AssertLeftAlone(Sdk.V8, Prefill);
    }

    [Fact]
    public void AClassTheAppDerivesFrom_IsLeftAlone()
    {
        _app.Write(
            "Program.cs",
            "namespace Altinn.App { public class Derived : Altinn.App.logic.InstantiationProcessor { public Derived() : base(null, null) { } } }"
        );

        AssertLeftAlone(Sdk.V8, Prefill);
    }

    [Fact]
    public void AClassWithCodeExcludedByAPreprocessorCondition_IsLeftAlone()
    {
        AssertLeftAlone(
            Sdk.V8,
            Replace(
                Prefill,
                Constructor,
                Constructor
                    + "\n\n#if NEVER\n        private string Trace() => _httpContextAccessor.HttpContext.TraceIdentifier;\n#endif"
            )
        );
    }

    // --- Finalized names, without a compilation, and once more -----------------------------------

    [Fact]
    public async Task TheGeneratedNames_AreShortenedAgainstV9()
    {
        var scanner = Scanner(Sdk.V8, ProcessorPath, Prefill);
        Apply(scanner);
        using var workspace = new AdhocWorkspace();
        var compilation = SemanticScannerFactory.Compile(AppFolder, Stub(Sdk.V9));
        var id = ProjectId.CreateNewId();
        var solution = workspace.CurrentSolution.AddProject(
            ProjectInfo.Create(
                id,
                VersionStamp.Create(),
                "App",
                "App",
                LanguageNames.CSharp,
                compilationOptions: compilation.Options,
                parseOptions: CSharpParseOptions.Default,
                metadataReferences: compilation.References
            )
        );
        foreach (var tree in compilation.SyntaxTrees)
        {
            solution = solution.AddDocument(
                DocumentId.CreateNewId(id),
                Path.GetFileName(tree.FilePath),
                SourceText.From(await File.ReadAllTextAsync(tree.FilePath, TestContext.Current.CancellationToken)),
                filePath: tree.FilePath
            );
        }

        var project = solution.GetProject(id) ?? throw new InvalidOperationException("No project");

        var result = await GeneratedTypeReferenceFinalizer.FinalizeAsync(
            scanner,
            [project],
            TestContext.Current.CancellationToken
        );

        Assert.Equal(new TypeReferenceFinalizationResult(1), result);
        Assert.Equal(
            Replace(
                    Prefilled,
                    "using Altinn.App.Core.Features;",
                    "using Altinn.App.Core.Features;\nusing Altinn.App.Core.Features.Auth;"
                )
                .Replace("global::Altinn.App.Core.Features.Auth.", "", StringComparison.Ordinal),
            _app.Read(ProcessorPath)
        );
    }

    [Fact]
    public void WithoutSemanticModels_ChangesNothing()
    {
        _app.Write("Models.cs", Models);
        _app.Write(ProcessorPath, Prefill);

        var result = Apply(new CSharpSourceScanner(AppFolder));

        Assert.Empty(result.Messages);
        Assert.Equal(Prefill, _app.Read(ProcessorPath));
    }

    [Fact]
    public void RunningAgain_FindsNothing()
    {
        var scanner = Scanner(Sdk.V8, ProcessorPath, Prefill);
        Assert.Single(Apply(scanner).Messages);

        Assert.Empty(Apply(scanner).Messages);
        Assert.Empty(Apply(SemanticScannerFactory.CreateScanner(AppFolder, Stub(Sdk.V9))).Messages);
        Assert.Equal(Prefilled, _app.Read(ProcessorPath));
    }
}
