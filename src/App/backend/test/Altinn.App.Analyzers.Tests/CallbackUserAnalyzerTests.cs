using Altinn.App.Analyzers.Tests.Fixtures;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Altinn.App.Analyzers.Tests;

public class CallbackUserAnalyzerTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Security.Claims;
        using System.Threading.Tasks;
        using Altinn.App.Core.Extensions;
        using Altinn.App.Core.Features;
        using Altinn.App.Core.Features.Auth;
        using Altinn.App.Core.Features.Process;
        using Altinn.App.Core.Helpers;
        using Altinn.App.Core.Internal.Auth;
        using Altinn.App.Core.Internal.Process.ProcessTasks;
        using Altinn.Platform.Storage.Interface.Models;
        using Microsoft.AspNetCore.Http;

        """;

    private static readonly string _callbackRead = Diagnostics.Authorization.CallbackReadsHttpContextUser.Id;
    private static readonly string _callbackUser = Diagnostics.Authorization.CallbackExpectsOtherCaller.Id;
    private static readonly string _read = Diagnostics.Authorization.ReadsHttpContextUser.Id;

    [Fact]
    public async Task Reports_The_Issues_Prefill_In_DataCreation()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public sealed class Prefill(IHttpContextAccessor httpContextAccessor) : IInstantiationProcessor
                {
                    public Task DataCreation(Instance instance, object data, Dictionary<string, string>? prefill)
                    {
                        int? userId = httpContextAccessor.HttpContext?.User.GetUserIdAsInt();
                        if (userId is null)
                            return Task.CompletedTask;
                        return Task.CompletedTask;
                    }
                }
                """
        );

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(_callbackRead, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(".User", Text(diagnostic));
        Assert.Equal(
            "'Prefill.DataCreation' reads HttpContext.User, and v9 runs it in a workflow-engine callback for "
                + "IInstantiationProcessor.DataCreation. That HTTP context is the workflow engine's request, with no "
                + "user and no user token, so the read finds none or fails. Inject IAuthenticationContext and read "
                + "Current instead: in a callback it is Authenticated.App, whose OnBehalfOf says who started the work.",
            diagnostic.GetMessage()
        );
        Assert.Equal(
            "https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/analysis/rules/altinnapp0805",
            diagnostic.Descriptor.HelpLinkUri
        );
    }

    public static TheoryData<string, string> EntryPoints =>
        new()
        {
            {
                """
                    public sealed class Hook(IHttpContextAccessor accessor) : IInstantiationProcessor
                    {
                        public Task DataCreation(Instance instance, object data, Dictionary<string, string>? prefill)
                        {
                            var user = accessor.HttpContext?.User;
                            return Task.CompletedTask;
                        }
                    }
                    """,
                "'Hook.DataCreation' reads HttpContext.User, and v9 runs it in a workflow-engine callback for IInstantiationProcessor.DataCreation."
            },
            {
                """
                    public sealed class Hook(IHttpContextAccessor accessor) : IInstantiationProcessor
                    {
                        public Task DataCreation(Instance instance, object data, Dictionary<string, string>? prefill) =>
                            Task.CompletedTask;

                        public Task DataCreation(IInstanceDataMutator mutator, object data, Dictionary<string, string>? prefill)
                        {
                            var user = accessor.HttpContext?.User;
                            return Task.CompletedTask;
                        }
                    }
                    """,
                "'Hook.DataCreation' reads HttpContext.User, and v9 runs it in a workflow-engine callback for IInstantiationProcessor.DataCreation."
            },
            {
                """
                    public sealed class Hook(IHttpContextAccessor accessor) : IInstantiationProcessor
                    {
                        Task IInstantiationProcessor.DataCreation(Instance instance, object data, Dictionary<string, string>? prefill)
                        {
                            var user = accessor.HttpContext?.User;
                            return Task.CompletedTask;
                        }
                    }
                    """,
                "'Hook.DataCreation' reads HttpContext.User, and v9 runs it in a workflow-engine callback for IInstantiationProcessor.DataCreation."
            },
            {
                """
                    public class BaseHook : IInstantiationProcessor
                    {
                        public virtual Task DataCreation(Instance instance, object data, Dictionary<string, string>? prefill) =>
                            Task.CompletedTask;
                    }

                    public sealed class Hook(IHttpContextAccessor accessor) : BaseHook
                    {
                        public override Task DataCreation(Instance instance, object data, Dictionary<string, string>? prefill)
                        {
                            var user = accessor.HttpContext?.User;
                            return Task.CompletedTask;
                        }
                    }
                    """,
                "'Hook.DataCreation' reads HttpContext.User, and v9 runs it in a workflow-engine callback for IInstantiationProcessor.DataCreation."
            },
            {
                """
                    public sealed class Hook(IHttpContextAccessor accessor) : IOnTaskStartingHandler
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public Task<HandlerResult> Execute(OnTaskStartingContext context)
                        {
                            var user = accessor.HttpContext?.User;
                            return Task.FromResult(HandlerResult.Success());
                        }
                    }
                    """,
                "'Hook.Execute' reads HttpContext.User, and v9 runs it in a workflow-engine callback for IOnTaskStartingHandler.Execute."
            },
            {
                """
                    public sealed class Hook(IHttpContextAccessor accessor) : IOnTaskEndingHandler
                    {
                        public bool ShouldRunForTask(string taskId) => accessor.HttpContext?.User is not null;

                        public Task<HandlerResult> Execute(OnTaskEndingContext context) =>
                            Task.FromResult(HandlerResult.Success());
                    }
                    """,
                "'Hook.ShouldRunForTask' reads HttpContext.User, and v9 runs it in a workflow-engine callback for IOnTaskEndingHandler.ShouldRunForTask."
            },
            {
                """
                    public sealed class Hook(IHttpContextAccessor accessor) : IOnTaskAbandoningHandler
                    {
                        public ProcessStepOptions? StepOptions => accessor.HttpContext?.User is null ? null : new ProcessStepOptions();

                        public bool ShouldRunForTask(string taskId) => true;

                        public Task<HandlerResult> Execute(OnTaskAbandoningContext context) =>
                            Task.FromResult(HandlerResult.Success());
                    }
                    """,
                "'Hook.StepOptions' reads HttpContext.User, and v9 runs it in a workflow-engine callback for IOnTaskAbandoningHandler.StepOptions."
            },
            {
                """
                    public sealed class Hook(IHttpContextAccessor accessor) : IOnProcessEndedHandler
                    {
                        public Task<HandlerResult> Execute(OnProcessEndedContext context)
                        {
                            var user = accessor.HttpContext?.User;
                            return Task.FromResult(HandlerResult.Success());
                        }
                    }
                    """,
                "'Hook.Execute' reads HttpContext.User, and v9 runs it in a workflow-engine callback for IOnProcessEndedHandler.Execute."
            },
            {
                """
                    public sealed class Hook(IHttpContextAccessor accessor) : IServiceTask
                    {
                        public string Type => "custom";

                        public void DefineExecute(PipelineBuilder.ServiceTask pipeline) =>
                            pipeline.Stage(context =>
                            {
                                var user = accessor.HttpContext?.User;
                                return Task.FromResult(ServiceTaskResult.Completed());
                            });
                    }
                    """,
                "'Hook.DefineExecute' reads HttpContext.User, and v9 runs it in a workflow-engine callback for IServiceTask.DefineExecute."
            },
            {
                """
                    public sealed class Hook(IHttpContextAccessor accessor) : IProcessTask
                    {
                        public string Type => "custom";

                        public void DefineStart(PipelineBuilder.Lifecycle pipeline)
                        {
                            var user = accessor.HttpContext?.User;
                        }
                    }
                    """,
                "'Hook.DefineStart' reads HttpContext.User, and v9 runs it in a workflow-engine callback for IProcessTask.DefineStart."
            },
            {
                """
                    public sealed class Hook(IHttpContextAccessor accessor) : Altinn.App.Core.Features.Signing.ISigneeProvider
                    {
                        public string Id { get; init; } = "signees";

                        public Task<Altinn.App.Core.Features.Signing.SigneeProviderResult> GetSignees(
                            Altinn.App.Core.Features.Signing.GetSigneesParameters parameters
                        )
                        {
                            var user = accessor.HttpContext?.User;
                            return Task.FromResult(new Altinn.App.Core.Features.Signing.SigneeProviderResult { Signees = [] });
                        }
                    }
                    """,
                "'Hook.GetSignees' reads HttpContext.User, and v9 runs it in a workflow-engine callback for ISigneeProvider.GetSignees."
            },
            {
                """
                    public sealed class Hook(IHttpContextAccessor accessor) : Altinn.App.Core.EFormidling.Interface.IEFormidlingReceivers
                    {
                        public Task<List<Altinn.App.Core.EFormidling.Models.SBD.Receiver>> GetEFormidlingReceivers(
                            IInstanceDataAccessor dataAccessor,
                            string? receiverFromConfig
                        )
                        {
                            var user = accessor.HttpContext?.User;
                            return Task.FromResult(new List<Altinn.App.Core.EFormidling.Models.SBD.Receiver>());
                        }
                    }
                    """,
                "'Hook.GetEFormidlingReceivers' reads HttpContext.User, and v9 runs it in a workflow-engine callback for IEFormidlingReceivers.GetEFormidlingReceivers."
            },
            {
                """
                    public sealed class Hook(IHttpContextAccessor accessor) : Altinn.App.Clients.Fiks.FiksArkiv.IFiksArkivMessageHandler
                    {
                        public Task HandleMessage(
                            Altinn.App.Clients.Fiks.FiksArkiv.Models.FiksArkivReceivedMessage message,
                            StageContext context
                        )
                        {
                            var user = accessor.HttpContext?.User;
                            return Task.CompletedTask;
                        }
                    }
                    """,
                "'Hook.HandleMessage' reads HttpContext.User, and v9 runs it in a workflow-engine callback for IFiksArkivMessageHandler.HandleMessage."
            },
            {
                """
                    public sealed class Stages(IHttpContextAccessor accessor)
                    {
                        public Task<StageResult> Archive(StageContext context)
                        {
                            var user = accessor.HttpContext?.User;
                            return Task.FromResult(StageResult.Completed());
                        }
                    }
                    """,
                "'Stages.Archive' reads HttpContext.User, and v9 runs it in a workflow-engine callback for a process stage."
            },
        };

    [Theory]
    [MemberData(nameof(EntryPoints))]
    public async Task Reports_A_Read_In_Each_Kind_Of_Entry_Point(string source, string message)
    {
        var diagnostics = await Analyze(Usings + source);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(_callbackRead, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.StartsWith(message, diagnostic.GetMessage());
    }

    public static TheoryData<string, string> Reads =>
        new()
        {
            { "_ = context.User;", "context.User" },
            { "_ = context.Request.Headers.Authorization;", "context.Request.Headers.Authorization" },
            { "_ = context.Request.Headers[\"authorization\"];", "context.Request.Headers[\"authorization\"]" },
            {
                "_ = context.Request.Headers[HeaderNames.Authorization];",
                "context.Request.Headers[HeaderNames.Authorization]"
            },
            {
                "_ = context.Request.Headers.TryGetValue(\"Authorization\", out var value);",
                "context.Request.Headers.TryGetValue(\"Authorization\", out var value)"
            },
            {
                "_ = context.Request.Headers.TryGetValue(value: out var value, key: \"Authorization\");",
                "context.Request.Headers.TryGetValue(value: out var value, key: \"Authorization\")"
            },
            { "_ = await context.GetTokenAsync(\"access_token\");", "context.GetTokenAsync(\"access_token\")" },
            { "_ = await userHelper.GetUserContext(context);", "userHelper.GetUserContext(context)" },
            { "_ = AuthenticationHelper.GetUserId(context);", "AuthenticationHelper.GetUserId(context)" },
            { "_ = tokenProvider.GetUserToken();", "tokenProvider.GetUserToken()" },
            {
                "_ = context.Request.Cookies[General.RuntimeCookieName];",
                "context.Request.Cookies[General.RuntimeCookieName]"
            },
            {
                "_ = context.Request.Cookies[\"AltinnStudioRuntime\"];",
                "context.Request.Cookies[\"AltinnStudioRuntime\"]"
            },
            {
                "_ = context.Request.Cookies.TryGetValue(\"altinnstudioruntime\", out var cookie);",
                "context.Request.Cookies.TryGetValue(\"altinnstudioruntime\", out var cookie)"
            },
            {
                "_ = context.Request.Cookies.TryGetValue(General.RuntimeCookieName, out var cookie);",
                "context.Request.Cookies.TryGetValue(General.RuntimeCookieName, out var cookie)"
            },
        };

    [Theory]
    [MemberData(nameof(Reads))]
    public async Task Reports_Each_Read_Of_The_User(string statement, string read)
    {
        var diagnostics = await Analyze(ReadIn("public sealed class Prefill", "IInstantiationProcessor", statement));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(_callbackRead, diagnostic.Id);
        Assert.Equal(read, Text(diagnostic));
    }

    [Fact]
    public async Task Ignores_Other_Headers_Writes_And_Principals_From_Elsewhere()
    {
        var diagnostics = await Analyze(
            ReadIn(
                "public sealed class Prefill",
                "IInstantiationProcessor",
                """
                _ = context.Request.Headers["Accept"];
                _ = context.Request.Headers.TryGetValue("Accept", out var accept);
                _ = context.Request.Headers.Accept;
                _ = context.Request.Cookies["AltinnPartyId"];
                context.User = new ClaimsPrincipal();
                (context.User, var count) = (new ClaimsPrincipal(), 1);
                _ = new ClaimsPrincipal().GetUserIdAsInt();
                """
            )
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Ignores_The_Name_Of_A_Read()
    {
        var diagnostics = await Analyze(
            ReadIn(
                "public sealed class Prefill",
                "IInstantiationProcessor",
                """
                prefill?.Add("source", nameof(HttpContext.User));
                prefill?.Add("header", nameof(context.Request.Headers.Authorization));
                """
            )
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Does_Not_Reach_A_Member_The_Entry_Point_Only_Names()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public sealed class Processor(IHttpContextAccessor accessor) : IInstantiationProcessor, IDataProcessor
                {
                    private int? UserId => accessor.HttpContext?.User.GetUserIdAsInt();

                    public Task DataCreation(Instance instance, object data, Dictionary<string, string>? prefill)
                    {
                        prefill?.Add("source", nameof(UserId));
                        return Task.CompletedTask;
                    }

                    public Task ProcessDataRead(Instance instance, Guid? dataId, object data, string? language) =>
                        Task.CompletedTask;

                    public Task ProcessDataWrite(Instance instance, Guid? dataId, object data, object? previousData, string? language)
                    {
                        var userId = UserId;
                        return Task.CompletedTask;
                    }
                }
                """
        );

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(_read, diagnostic.Id);
    }

    [Fact]
    public async Task Reports_A_Type_Whose_Attribute_Names_A_Read()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                [System.Diagnostics.DebuggerDisplay(nameof(HttpContext.User))]
                public sealed class Prefill(IHttpContextAccessor accessor) : IInstantiationProcessor
                {
                    public Task DataCreation(Instance instance, object data, Dictionary<string, string>? prefill)
                    {
                        var user = accessor.HttpContext?.User;
                        return Task.CompletedTask;
                    }
                }

                [System.Diagnostics.DebuggerDisplay(nameof(HttpContext.User))]
                public sealed class Service { }
                """
        );

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(_callbackRead, diagnostic.Id);
        Assert.Equal(".User", Text(diagnostic));
    }

    [Fact]
    public async Task Reports_Reads_In_Code_The_Entry_Point_Reaches()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public sealed class Prefill(IHttpContextAccessor accessor) : IInstantiationProcessor
                {
                    public async Task DataCreation(Instance instance, object data, Dictionary<string, string>? prefill)
                    {
                        await Fill(data);
                        Func<ClaimsPrincipal?> principal = () => accessor.HttpContext?.User;
                        int? Local() => accessor.HttpContext?.User.GetUserIdAsInt();
                        Func<ClaimsPrincipal?> reader = ReadUser;
                    }

                    private async Task Fill(object data)
                    {
                        await Task.Yield();
                        var id = UserId();
                        var current = Current;
                    }

                    private int? UserId() => accessor.HttpContext?.User.GetUserIdAsInt();

                    private ClaimsPrincipal? ReadUser() => accessor.HttpContext?.User;

                    private ClaimsPrincipal? Current => accessor.HttpContext?.User;

                    public ClaimsPrincipal? Unreached() => accessor.HttpContext?.User;
                }
                """
        );

        Assert.Equal(6, diagnostics.Count);
        Assert.Equal(
            [
                (_callbackRead, "'Prefill.DataCreation'"),
                (_callbackRead, "'Prefill.DataCreation'"),
                (_callbackRead, "'Prefill.UserId'"),
                (_callbackRead, "'Prefill.ReadUser'"),
                (_callbackRead, "'Prefill.Current'"),
                (_read, "'Prefill.Unreached'"),
            ],
            diagnostics.Select(d => (d.Id, d.GetMessage().Split(' ')[0])).ToList()
        );
        Assert.All(
            diagnostics.Take(5),
            d => Assert.Contains("for IInstantiationProcessor.DataCreation.", d.GetMessage())
        );
    }

    [Fact]
    public async Task Reports_A_Stage_Passed_As_A_Method_Group_And_Its_Helpers()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public sealed class Archive(IHttpContextAccessor accessor) : IProcessTask
                {
                    public string Type => "archive";

                    public void DefineEnd(PipelineBuilder.Lifecycle pipeline) => pipeline.Stage(Send);

                    private Task<StageResult> Send(StageContext context)
                    {
                        var user = ReadUser();
                        return Task.FromResult(StageResult.Completed());
                    }

                    private ClaimsPrincipal? ReadUser() => accessor.HttpContext?.User;
                }
                """
        );

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(_callbackRead, diagnostic.Id);
        Assert.StartsWith(
            "'Archive.ReadUser' reads HttpContext.User, and v9 runs it in a workflow-engine callback for a process stage.",
            diagnostic.GetMessage()
        );
    }

    [Fact]
    public async Task Reports_Reads_In_Another_Part_Of_A_Partial_Class()
    {
        var diagnostics = await Analyze([
            Usings
                + """
                public sealed partial class Prefill : IInstantiationProcessor
                {
                    public Task DataCreation(Instance instance, object data, Dictionary<string, string>? prefill)
                    {
                        var id = UserId();
                        return Task.CompletedTask;
                    }
                }
                """,
            Usings
                + """
                public sealed partial class Prefill(IHttpContextAccessor accessor)
                {
                    private int? UserId() => accessor.HttpContext?.User.GetUserIdAsInt();
                }
                """,
        ]);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(_callbackRead, diagnostic.Id);
        Assert.Equal("/repo/App/Processor1.cs", diagnostic.Location.SourceTree?.FilePath);
        Assert.StartsWith("'Prefill.UserId' reads HttpContext.User", diagnostic.GetMessage());
    }

    [Fact]
    public async Task Warns_About_Members_Of_A_Callback_Type_That_No_Entry_Point_Reaches()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public sealed class Processor(IHttpContextAccessor accessor, IAuthenticationContext auth)
                    : IInstantiationProcessor, IDataProcessor
                {
                    public Task DataCreation(Instance instance, object data, Dictionary<string, string>? prefill)
                    {
                        var user = accessor.HttpContext?.User;
                        return Task.CompletedTask;
                    }

                    public Task ProcessDataRead(Instance instance, Guid? dataId, object data, string? language) =>
                        Task.CompletedTask;

                    public Task ProcessDataWrite(Instance instance, Guid? dataId, object data, object? previousData, string? language)
                    {
                        var user = accessor.HttpContext?.User;
                        var caller = (Authenticated.User)auth.Current;
                        return Task.CompletedTask;
                    }
                }
                """
        );

        Assert.Equal(2, diagnostics.Count);
        Assert.Equal(_callbackRead, diagnostics[0].Id);
        Assert.StartsWith("'Processor.DataCreation'", diagnostics[0].GetMessage());
        Assert.Equal(_read, diagnostics[1].Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostics[1].Severity);
        Assert.StartsWith("'Processor.ProcessDataWrite'", diagnostics[1].GetMessage());
    }

    [Fact]
    public async Task Reports_Reads_While_The_Callback_Type_Is_Built()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public sealed class Hook : IOnTaskStartingHandler
                {
                    private static readonly ClaimsPrincipal? _static = Static();
                    private readonly ClaimsPrincipal? _fromInitializer;
                    private readonly ClaimsPrincipal? _fromConstructor;
                    private readonly ClaimsPrincipal? _fromHelper;

                    public Hook(IHttpContextAccessor accessor)
                    {
                        _fromConstructor = accessor.HttpContext?.User;
                        _fromHelper = Helper(accessor);
                    }

                    public ClaimsPrincipal? FromProperty { get; } = new HttpContextAccessor().HttpContext?.User;

                    public Task<HandlerResult> Execute(OnTaskStartingContext context) =>
                        Task.FromResult(HandlerResult.Success());

                    public bool ShouldRunForTask(string taskId) => true;

                    private static ClaimsPrincipal? Helper(IHttpContextAccessor accessor) => accessor.HttpContext?.User;

                    private static ClaimsPrincipal? Static() => new HttpContextAccessor().HttpContext?.User;
                }
                """
        );

        Assert.Equal(4, diagnostics.Count);
        Assert.Equal(
            [
                (_callbackRead, "'Hook.Hook'"),
                (_callbackRead, "'Hook.FromProperty'"),
                (_callbackRead, "'Hook.Helper'"),
                (_read, "'Hook.Static'"),
            ],
            diagnostics.Select(d => (d.Id, d.GetMessage().Substring(0, d.GetMessage().IndexOf(' ')))).ToList()
        );
        Assert.Contains("for IOnTaskStartingHandler.Execute", diagnostics[0].GetMessage());
    }

    [Fact]
    public async Task Reports_What_Runs_While_The_Callback_Type_Is_Built_But_Not_What_It_Hands_Out()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public sealed class Hook : IOnTaskStartingHandler
                {
                    private readonly ClaimsPrincipal? _eager = new HttpContextAccessor().HttpContext?.User;
                    private readonly ClaimsPrincipal? _fromLocalFunction;
                    private readonly Func<ClaimsPrincipal?> _lambda;
                    private readonly Func<ClaimsPrincipal?> _methodGroup;

                    public Hook(IHttpContextAccessor accessor)
                    {
                        _fromLocalFunction = Read();
                        _lambda = () => accessor.HttpContext?.User;
                        _methodGroup = HandedOut;

                        ClaimsPrincipal? Read() => accessor.HttpContext?.User;
                    }

                    public Task<HandlerResult> Execute(OnTaskStartingContext context) =>
                        Task.FromResult(HandlerResult.Success());

                    public bool ShouldRunForTask(string taskId) => true;

                    private static ClaimsPrincipal? HandedOut() => new HttpContextAccessor().HttpContext?.User;
                }
                """
        );

        Assert.Equal(
            [
                (_callbackRead, "'Hook._eager'"),
                (_read, "'Hook.Hook'"),
                (_callbackRead, "'Hook.Hook'"),
                (_read, "'Hook.HandedOut'"),
            ],
            diagnostics.Select(d => (d.Id, d.GetMessage().Substring(0, d.GetMessage().IndexOf(' ')))).ToList()
        );
    }

    [Fact]
    public async Task Reports_A_Read_In_A_Partial_Method_Implemented_In_Another_File()
    {
        var diagnostics = await Analyze([
            Usings
                + """
                public sealed partial class Prefill(IHttpContextAccessor accessor) : IInstantiationProcessor
                {
                    private readonly IHttpContextAccessor _accessor = accessor;

                    public Task DataCreation(Instance instance, object data, Dictionary<string, string>? prefill)
                    {
                        Read();
                        return Task.CompletedTask;
                    }

                    private partial void Read();
                }
                """,
            Usings
                + """
                public sealed partial class Prefill
                {
                    private partial void Read()
                    {
                        var user = _accessor.HttpContext?.User;
                    }
                }
                """,
        ]);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(_callbackRead, diagnostic.Id);
        Assert.Equal("/repo/App/Processor1.cs", diagnostic.Location.SourceTree?.FilePath);
        Assert.StartsWith("'Prefill.Read' reads HttpContext.User", diagnostic.GetMessage());
    }

    [Fact]
    public async Task Warns_About_A_Read_The_Constructor_Defers_To_Code_No_Entry_Point_Reaches()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public sealed class Processor(IHttpContextAccessor accessor) : IInstantiationProcessor, IDataProcessor
                {
                    // Read on first use, which only ProcessDataWrite makes, in the user's request.
                    private readonly Lazy<int?> _userId = new(() => accessor.HttpContext?.User.GetUserIdAsInt());

                    public Task DataCreation(Instance instance, object data, Dictionary<string, string>? prefill) =>
                        Task.CompletedTask;

                    public Task ProcessDataRead(Instance instance, Guid? dataId, object data, string? language) =>
                        Task.CompletedTask;

                    public Task ProcessDataWrite(Instance instance, Guid? dataId, object data, object? previousData, string? language)
                    {
                        var userId = _userId.Value;
                        return Task.CompletedTask;
                    }
                }
                """
        );

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(_read, diagnostic.Id);
    }

    [Fact]
    public async Task Follows_Both_Accessors_Of_A_Property_That_Is_Read_And_Written()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public sealed class Hook : IOnTaskStartingHandler
                {
                    private string Label
                    {
                        get => "";
                        set => _ = new HttpContextAccessor().HttpContext?.User;
                    }

                    private int Count
                    {
                        get => 0;
                        set => _ = new HttpContextAccessor().HttpContext?.User;
                    }

                    private string? Name
                    {
                        get => null;
                        set => _ = new HttpContextAccessor().HttpContext?.User;
                    }

                    private string Title
                    {
                        get => "";
                        set => _ = new HttpContextAccessor().HttpContext?.User;
                    }

                    public Task<HandlerResult> Execute(OnTaskStartingContext context)
                    {
                        Label += "x";
                        Count++;
                        Name ??= "x";
                        (Title, var count) = ("x", 1);
                        return Task.FromResult(HandlerResult.Success());
                    }

                    public bool ShouldRunForTask(string taskId) => true;
                }
                """
        );

        Assert.Equal(
            [
                (_callbackRead, "'Hook.Label'"),
                (_callbackRead, "'Hook.Count'"),
                (_callbackRead, "'Hook.Name'"),
                (_callbackRead, "'Hook.Title'"),
            ],
            diagnostics.Select(d => (d.Id, d.GetMessage().Substring(0, d.GetMessage().IndexOf(' ')))).ToList()
        );
    }

    [Fact]
    public async Task Leaves_ValidateConfiguration_To_The_Warning_Since_It_Runs_At_Startup()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public sealed class Hook(IHttpContextAccessor accessor, IAuthenticationContext auth) : IServiceTask
                {
                    public string Type => "custom";

                    public void DefineExecute(PipelineBuilder.ServiceTask pipeline) =>
                        pipeline.Stage(context => Task.FromResult(ServiceTaskResult.Completed()));

                    public IEnumerable<string> ValidateConfiguration(ProcessTaskValidationContext context)
                    {
                        var isUser = auth.Current is Authenticated.User;
                        var user = accessor.HttpContext?.User;
                        return [];
                    }
                }
                """
        );

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(_read, diagnostic.Id);
        Assert.StartsWith("'Hook.ValidateConfiguration' reads HttpContext.User.", diagnostic.GetMessage());
    }

    [Fact]
    public async Task Reports_Reads_While_A_Type_That_Inherits_Its_Callback_Members_Is_Built()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public abstract class BaseHook : IOnTaskStartingHandler
                {
                    public Task<HandlerResult> Execute(OnTaskStartingContext context) =>
                        Task.FromResult(HandlerResult.Success());

                    public bool ShouldRunForTask(string taskId) => true;
                }

                public sealed class Hook : BaseHook
                {
                    private readonly ClaimsPrincipal? _user;

                    public Hook(IHttpContextAccessor accessor)
                    {
                        _user = accessor.HttpContext?.User;
                    }
                }
                """
        );

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(_callbackRead, diagnostic.Id);
        Assert.StartsWith(
            "'Hook.Hook' reads HttpContext.User, and v9 runs it in a workflow-engine callback for "
                + "IOnTaskStartingHandler.",
            diagnostic.GetMessage()
        );
    }

    [Fact]
    public async Task Leaves_Nested_Types_And_Base_Classes_To_Themselves()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public class UserReader(IHttpContextAccessor accessor)
                {
                    protected ClaimsPrincipal? ReadUser() => accessor.HttpContext?.User;
                }

                public sealed class Prefill(IHttpContextAccessor accessor) : UserReader(accessor), IInstantiationProcessor
                {
                    public Task DataCreation(Instance instance, object data, Dictionary<string, string>? prefill)
                    {
                        var fromBase = ReadUser();
                        var fromNested = new Reader(accessor).Read();
                        return Task.CompletedTask;
                    }

                    private sealed class Reader(IHttpContextAccessor accessor)
                    {
                        public ClaimsPrincipal? Read() => accessor.HttpContext?.User;
                    }
                }

                public sealed class Service
                {
                    private sealed class Inner(IHttpContextAccessor accessor)
                    {
                        public ClaimsPrincipal? Read() => accessor.HttpContext?.User;
                    }
                }
                """
        );

        Assert.Equal(3, diagnostics.Count);
        Assert.All(diagnostics, d => Assert.Equal(_read, d.Id));
        Assert.StartsWith("'UserReader.ReadUser'", diagnostics[0].GetMessage());
        Assert.StartsWith("'Reader.Read'", diagnostics[1].GetMessage());
        Assert.StartsWith("'Inner.Read'", diagnostics[2].GetMessage());
    }

    [Fact]
    public async Task Reports_Each_Test_For_A_User_In_Callback_Code()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public sealed class Hook(IAuthenticationContext auth) : IOnTaskEndingHandler
                {
                    public bool ShouldRunForTask(string taskId) => true;

                    public Task<HandlerResult> Execute(OnTaskEndingContext context)
                    {
                        var current = auth.Current;
                        var cast = (Authenticated.User)current;
                        var maybe = current as Authenticated.User;
                        var isUser = current is Authenticated.User;
                        if (current is Authenticated.User declared) { }
                        if (current is not Authenticated.User) { }
                        if (current is Authenticated.User { UserId: > 0 }) { }
                        var id = current switch
                        {
                            Authenticated.User arm => arm.UserId,
                            _ => 0,
                        };
                        switch (current)
                        {
                            case Authenticated.User label:
                                break;
                        }
                        var already = cast is Authenticated.User;
                        return Task.FromResult(HandlerResult.Success());
                    }
                }
                """
        );

        Assert.Equal(
            [
                "(Authenticated.User)current",
                "current as Authenticated.User",
                "current is Authenticated.User",
                "Authenticated.User declared",
                "Authenticated.User",
                "Authenticated.User { UserId: > 0 }",
                "Authenticated.User arm",
                "Authenticated.User label",
            ],
            diagnostics.Select(Text).ToList()
        );
        Assert.All(diagnostics, d => Assert.Equal(_callbackUser, d.Id));
        Assert.All(diagnostics, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        Assert.Equal(
            "'Hook.Execute' casts the caller to Authenticated.User, and v9 runs it in a workflow-engine callback for "
                + "IOnTaskEndingHandler.Execute, where IAuthenticationContext.Current is always Authenticated.App. "
                + "Handle Authenticated.App, whose OnBehalfOf says who started the work, such as InitiatingClient.User "
                + "or InitiatingClient.SystemUser.",
            diagnostics[0].GetMessage()
        );
        Assert.StartsWith(
            "'Hook.Execute' tests whether the caller is Authenticated.User,",
            diagnostics[2].GetMessage()
        );
    }

    [Fact]
    public async Task Reports_Tests_For_Every_Caller_A_Callback_Never_Has()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public sealed class Hook(IAuthenticationContext auth) : IOnTaskEndingHandler
                {
                    public bool ShouldRunForTask(string taskId) => true;

                    public Task<HandlerResult> Execute(OnTaskEndingContext context)
                    {
                        var current = auth.Current;
                        var systemUser = (Authenticated.SystemUser)current;
                        var isOrg = current is Authenticated.Org;
                        var name = current switch
                        {
                            Authenticated.ServiceOwner owner => owner.Name,
                            _ => "",
                        };
                        var isAnonymous = current is Authenticated.None;
                        var isUnknown = current is Authenticated.Unknown;
                        return Task.FromResult(HandlerResult.Success());
                    }
                }

                public sealed class Prefill(IAuthenticationContext auth) : IInstantiationProcessor
                {
                    public Task DataCreation(Instance instance, object data, Dictionary<string, string>? prefill)
                    {
                        var systemUserId = auth.Current switch
                        {
                            Authenticated.SystemUser systemUser => systemUser.SystemUserId[0],
                            Authenticated.App { OnBehalfOf: InitiatingClient.SystemUser onBehalfOf } =>
                                onBehalfOf.SystemUserId,
                            _ => default(Guid?),
                        };
                        return Task.CompletedTask;
                    }
                }
                """
        );

        Assert.Equal(
            [
                ("(Authenticated.SystemUser)current", "casts the caller to Authenticated.SystemUser"),
                ("current is Authenticated.Org", "tests whether the caller is Authenticated.Org"),
                ("Authenticated.ServiceOwner owner", "tests whether the caller is Authenticated.ServiceOwner"),
            ],
            diagnostics.Select(d => (Text(d), d.GetMessage().Split(", and v9")[0].Split("' ")[1])).ToList()
        );
        Assert.All(diagnostics, d => Assert.Equal(_callbackUser, d.Id));
    }

    [Fact]
    public async Task Allows_A_Test_For_A_User_Next_To_One_For_The_App()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public sealed class Prefill(IAuthenticationContext authenticationContext) : IInstantiationProcessor
                {
                    public Task DataCreation(Instance instance, object data, Dictionary<string, string>? prefill)
                    {
                        int? userId = authenticationContext.Current switch
                        {
                            Authenticated.User user => user.UserId, // the user's request
                            Authenticated.App app => (app.OnBehalfOf as InitiatingClient.User)?.UserId, // a workflow callback
                            _ => null,
                        };
                        return Task.CompletedTask;
                    }
                }

                public sealed class Hook(IAuthenticationContext auth) : IOnTaskStartingHandler
                {
                    public bool ShouldRunForTask(string taskId) => true;

                    public Task<HandlerResult> Execute(OnTaskStartingContext context)
                    {
                        Func<int?> userId = () =>
                        {
                            if (auth.Current is Authenticated.User user)
                                return user.UserId;
                            return auth.Current is Authenticated.App { OnBehalfOf: InitiatingClient.User onBehalfOf }
                                ? onBehalfOf.UserId
                                : null;
                        };
                        return Task.FromResult(HandlerResult.Success());
                    }
                }
                """
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task A_Test_For_The_App_Allows_A_Test_For_A_User_Only_In_Its_Own_Member()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public sealed class Prefill(IAuthenticationContext auth) : IInstantiationProcessor
                {
                    public Task DataCreation(Instance instance, object data, Dictionary<string, string>? prefill)
                    {
                        if (auth.Current is Authenticated.App)
                            return Task.CompletedTask;
                        var id = UserId();
                        return Task.CompletedTask;
                    }

                    private int UserId() => ((Authenticated.User)auth.Current).UserId;
                }
                """
        );

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(_callbackUser, diagnostic.Id);
        Assert.StartsWith("'Prefill.UserId' casts the caller to Authenticated.User", diagnostic.GetMessage());
    }

    [Fact]
    public async Task A_Test_For_The_App_In_A_Constructor_Allows_A_Test_For_A_User_In_Its_Local_Functions()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public sealed class Prefill : IInstantiationProcessor
                {
                    private readonly int? _userId;

                    public Prefill(IAuthenticationContext auth)
                    {
                        _userId = auth.Current is Authenticated.User user ? user.UserId : OnBehalfOf();

                        int? OnBehalfOf() =>
                            auth.Current is Authenticated.App { OnBehalfOf: InitiatingClient.User onBehalfOf }
                                ? onBehalfOf.UserId
                                : null;
                    }

                    public Task DataCreation(Instance instance, object data, Dictionary<string, string>? prefill) =>
                        Task.CompletedTask;
                }

                public sealed class Guarded : IInstantiationProcessor
                {
                    private readonly int? _userId;

                    public Guarded(IAuthenticationContext auth)
                    {
                        if (auth.Current is Authenticated.App)
                            return;
                        _userId = UserId();

                        int UserId() => ((Authenticated.User)auth.Current).UserId;
                    }

                    public Task DataCreation(Instance instance, object data, Dictionary<string, string>? prefill) =>
                        Task.CompletedTask;
                }
                """
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Warns_About_Reads_Outside_Callback_Code()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public sealed class UserService(IHttpContextAccessor accessor, IAuthenticationContext auth)
                {
                    public int? UserId() => accessor.HttpContext?.User.GetUserIdAsInt();

                    public int? CallerId() => auth.Current is Authenticated.User user ? user.UserId : null;
                }

                public sealed class Gateway(IHttpContextAccessor accessor) : IProcessExclusiveGateway
                {
                    public string GatewayId => "gateway";

                    public Task<List<Altinn.App.Core.Internal.Process.Elements.SequenceFlow>> Filter(
                        List<Altinn.App.Core.Internal.Process.Elements.SequenceFlow> outgoingFlows,
                        Instance instance,
                        IInstanceDataAccessor dataAccessor,
                        Altinn.App.Core.Models.Process.ProcessGatewayInformation processGatewayInformation
                    )
                    {
                        var user = accessor.HttpContext?.User;
                        return Task.FromResult(outgoingFlows);
                    }
                }

                public sealed class Payment(IHttpContextAccessor accessor) : Altinn.App.Core.Features.Payment.Processors.IPaymentProcessor
                {
                    public string PaymentProcessorId => "payment";

                    public Task<Altinn.App.Core.Features.Payment.Models.PaymentDetails> StartPayment(
                        Instance instance,
                        Altinn.App.Core.Features.Payment.Models.OrderDetails orderDetails,
                        string? language,
                        System.Threading.CancellationToken cancellationToken = default
                    ) => throw new NotImplementedException();

                    public Task<bool> TerminatePayment(
                        Instance instance,
                        Altinn.App.Core.Features.Payment.Models.PaymentInformation paymentInformation,
                        System.Threading.CancellationToken cancellationToken = default
                    ) => Task.FromResult(accessor.HttpContext?.User is not null);

                    public Task<(
                        Altinn.App.Core.Features.Payment.Models.PaymentStatus status,
                        Altinn.App.Core.Features.Payment.Models.PaymentDetails paymentDetails
                    )> GetPaymentStatus(
                        Instance instance,
                        string paymentId,
                        decimal expectedTotalIncVat,
                        string? language,
                        System.Threading.CancellationToken cancellationToken = default
                    ) => throw new NotImplementedException();
                }
                """
        );

        Assert.Equal(3, diagnostics.Count);
        Assert.All(diagnostics, d => Assert.Equal(_read, d.Id));
        Assert.All(diagnostics, d => Assert.Equal(DiagnosticSeverity.Warning, d.Severity));
        Assert.Equal(
            "'UserService.UserId' reads HttpContext.User. Inject IAuthenticationContext and read Current instead: v9 "
                + "runs some app code in a workflow-engine callback, where the HTTP context holds no user.",
            diagnostics[0].GetMessage()
        );
        Assert.StartsWith("'Gateway.Filter' reads HttpContext.User.", diagnostics[1].GetMessage());
        Assert.StartsWith("'Payment.TerminatePayment' reads HttpContext.User.", diagnostics[2].GetMessage());
    }

    [Fact]
    public async Task Warns_About_Reads_While_Other_Types_Are_Built()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public sealed class UserService
                {
                    private readonly ClaimsPrincipal? _user;

                    public UserService(IHttpContextAccessor accessor)
                    {
                        _user = Read(accessor);
                    }

                    private static ClaimsPrincipal? Read(IHttpContextAccessor accessor) => accessor.HttpContext?.User;
                }
                """
        );

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(_read, diagnostic.Id);
        Assert.StartsWith("'UserService.Read' reads HttpContext.User.", diagnostic.GetMessage());
    }

    [Fact]
    public async Task Leaves_GetUserContext_Outside_Callback_Code_To_The_Obsolete_Warning()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public sealed class UserService(UserHelper userHelper, IHttpContextAccessor accessor)
                {
                    public async Task<int> UserId()
                    {
                        var context = accessor.HttpContext ?? throw new InvalidOperationException("No HTTP context");
                        return (await userHelper.GetUserContext(context)).UserId;
                    }
                }

                public sealed class Processor(UserHelper userHelper, IHttpContextAccessor accessor)
                    : IInstantiationProcessor, IDataProcessor
                {
                    public Task DataCreation(Instance instance, object data, Dictionary<string, string>? prefill) =>
                        Task.CompletedTask;

                    public Task ProcessDataRead(Instance instance, Guid? dataId, object data, string? language) =>
                        Task.CompletedTask;

                    public async Task ProcessDataWrite(Instance instance, Guid? dataId, object data, object? previousData, string? language)
                    {
                        var context = accessor.HttpContext ?? throw new InvalidOperationException("No HTTP context");
                        var user = await userHelper.GetUserContext(context);
                    }
                }
                """
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Allows_Reads_In_The_Request_Pipeline()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public sealed class InstanceController : Microsoft.AspNetCore.Mvc.ControllerBase
                {
                    public int? UserId() => HttpContext.User.GetUserIdAsInt();
                }

                public class AppController : Microsoft.AspNetCore.Mvc.Controller { }

                public sealed class DerivedController : AppController
                {
                    public string? Token() => Request.Headers.Authorization;
                }

                public sealed class Filter : Microsoft.AspNetCore.Mvc.Filters.IActionFilter
                {
                    public void OnActionExecuting(Microsoft.AspNetCore.Mvc.Filters.ActionExecutingContext context)
                    {
                        var user = context.HttpContext.User;
                    }

                    public void OnActionExecuted(Microsoft.AspNetCore.Mvc.Filters.ActionExecutedContext context) { }
                }

                public sealed class Middleware : IMiddleware
                {
                    Task IMiddleware.InvokeAsync(HttpContext context, RequestDelegate next)
                    {
                        var user = context.User;
                        return next(context);
                    }
                }

                public sealed class ConventionMiddleware(RequestDelegate next)
                {
                    public Task Invoke(HttpContext context)
                    {
                        var user = context.User;
                        return next(context);
                    }
                }

                public sealed class EndpointFilter : IEndpointFilter
                {
                    public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
                    {
                        var user = context.HttpContext.User;
                        return next(context);
                    }
                }
                """
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Allows_Reads_In_Top_Level_Statements()
    {
        var diagnostics = await Analyze(
            [
                """
                using System.Security.Claims;
                using Microsoft.AspNetCore.Http;

                HttpContext context = new DefaultHttpContext();
                var user = context.User;
                ClaimsPrincipal Read(HttpContext c) => c.User;
                """,
            ],
            outputKind: OutputKind.ConsoleApplication
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Projects_That_Are_Not_Apps_Are_Not_Analyzed()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public sealed class Prefill(IHttpContextAccessor accessor, IAuthenticationContext auth) : IInstantiationProcessor
                {
                    public Task DataCreation(Instance instance, object data, Dictionary<string, string>? prefill)
                    {
                        var user = accessor.HttpContext?.User;
                        var caller = (Authenticated.User)auth.Current;
                        return Task.CompletedTask;
                    }

                    public ClaimsPrincipal? Other() => accessor.HttpContext?.User;
                }
                """,
            isAltinnApp: false
        );

        Assert.Empty(diagnostics);
    }

    private static string ReadIn(string declaration, string baseList, string statements) =>
        Usings
        + "using Altinn.App.Core.Constants;\n"
        + "using Microsoft.AspNetCore.Authentication;\n"
        + "using Microsoft.Net.Http.Headers;\n"
        + $$"""
            {{declaration}}(IHttpContextAccessor accessor, UserHelper userHelper, IUserTokenProvider tokenProvider)
                : {{baseList}}
            {
                public async Task DataCreation(Instance instance, object data, Dictionary<string, string>? prefill)
                {
                    var context = accessor.HttpContext ?? throw new InvalidOperationException("No HTTP context");
                    await Task.Yield();
            {{statements}}
                }
            }
            """;

    private static string Text(Diagnostic diagnostic) =>
        diagnostic.Location.SourceTree?.GetText().ToString(diagnostic.Location.SourceSpan) ?? "";

    private static Task<IReadOnlyList<Diagnostic>> Analyze(string source, bool isAltinnApp = true) =>
        Analyze([source], isAltinnApp);

    private static async Task<IReadOnlyList<Diagnostic>> Analyze(
        string[] sources,
        bool isAltinnApp = true,
        OutputKind outputKind = OutputKind.DynamicallyLinkedLibrary
    )
    {
        // Load the assemblies the snippets use, so they are among the references.
        _ = typeof(Altinn.App.Core.Helpers.UserHelper).Assembly;
        _ = typeof(Altinn.App.Clients.Fiks.FiksArkiv.IFiksArkivMessageHandler).Assembly;
        _ = typeof(Altinn.Platform.Storage.Interface.Models.Instance).Assembly;
        _ = typeof(Microsoft.AspNetCore.Authentication.AuthenticationHttpContextExtensions).Assembly;
        _ = typeof(Microsoft.AspNetCore.Http.HttpContext).Assembly;
        _ = typeof(Microsoft.AspNetCore.Http.DefaultHttpContext).Assembly;
        _ = typeof(Microsoft.AspNetCore.Http.IHttpContextAccessor).Assembly;
        _ = typeof(Microsoft.AspNetCore.Mvc.Controller).Assembly;
        _ = typeof(Microsoft.AspNetCore.Mvc.ControllerBase).Assembly;
        _ = typeof(Microsoft.AspNetCore.Mvc.Filters.IActionFilter).Assembly;
        _ = typeof(Microsoft.Net.Http.Headers.HeaderNames).Assembly;
        _ = typeof(Microsoft.Extensions.Primitives.StringValues).Assembly;

        var references = AppDomain
            .CurrentDomain.GetAssemblies()
            .Where(assembly => !assembly.IsDynamic && !string.IsNullOrWhiteSpace(assembly.Location))
            .Select(assembly => MetadataReference.CreateFromFile(assembly.Location));

        var compilation = CSharpCompilation.Create(
            "App",
            sources.Select(
                (source, index) =>
                    CSharpSyntaxTree.ParseText(
                        source,
                        path: index == 0 ? "/repo/App/Processor.cs" : $"/repo/App/Processor{index}.cs"
                    )
            ),
            references,
            new CSharpCompilationOptions(outputKind, nullableContextOptions: NullableContextOptions.Enable)
        );
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));

        var options = new AnalyzerOptions([], new AltinnAppOptionsProvider(isAltinnApp));
        var diagnostics = await compilation
            .WithAnalyzers([new CallbackUserAnalyzer()], options)
            .GetAnalyzerDiagnosticsAsync(CancellationToken.None);

        return diagnostics
            .OrderBy(d => d.Location.SourceTree?.FilePath, StringComparer.Ordinal)
            .ThenBy(d => d.Location.SourceSpan.Start)
            .ToList();
    }
}
