using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using static Studioctl.Tests.Upgrade.Hooks.HookExamples;

namespace Studioctl.Tests.Upgrade.Hooks;

public sealed class TaskHookPortTests
{
    private const string HookPath = "logic/Hook.cs";

    public static TheoryData<string, string, string> Ported =>
        new()
        {
            {
                "the task filter replaces the early return and its unused task id local",
                """
                    public class ProcessTaskEnd : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            if (taskId != "Task_1") return;

                            await OppdaterDataValues(instance);
                        }

                        /// <summary>
                        /// Oppdaterer DataValues ved innsending av skjema
                        /// </summary>
                        private Task OppdaterDataValues(Instance instance)
                        {
                            instance.DataValues ??= new Dictionary<string, string?>();
                            return Task.CompletedTask;
                        }
                    }
                    """,
                $$"""
                    public class ProcessTaskEnd : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => taskId == "Task_1";

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            Instance instance = context.InstanceDataMutator.Instance;

                            await OppdaterDataValues(instance);
                            return {{HandlerResult}}.Success();
                        }

                        /// <summary>
                        /// Oppdaterer DataValues ved innsending av skjema
                        /// </summary>
                        private Task OppdaterDataValues(Instance instance)
                        {
                            instance.DataValues ??= new Dictionary<string, string?>();
                            return Task.CompletedTask;
                        }
                    }
                    """
            },
            {
                "the filter uses the same task list and replaces the early return",
                """
                    public class Hook : IProcessTaskEnd
                    {
                        private static readonly List<string> Tasks = ["Task_1", "Task_2"];

                        public async Task End(string taskId, Instance instance)
                        {
                            if (!Tasks.Contains(taskId)) return;
                            await Task.Delay(1);
                        }
                    }
                    """,
                $$"""
                    public class Hook : {{IOnTaskEndingHandler}}
                    {
                        private static readonly List<string> Tasks = ["Task_1", "Task_2"];

                        public bool ShouldRunForTask(string taskId) => Tasks.Contains(taskId);

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            await Task.Delay(1);
                            return {{HandlerResult}}.Success();
                        }
                    }
                    """
            },
            {
                "no task filter, ending with an awaited Task.CompletedTask",
                """
                    public class ProcessTaskEnd(ILogger<ProcessTaskEnd> logger) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            await LogInstanceWhenCompleted(instance);
                            await Task.CompletedTask;
                        }

                        private Task LogInstanceWhenCompleted(Instance instance)
                        {
                            string instanceId = instance.Id;

                            //TODO: Legge til infomrasjon for når tjenesten er arkivert
                            logger.LogInformation("Konkursbehandling arkivert {InstanceId}", instanceId);
                            return Task.CompletedTask;
                        }
                    }
                    """,
                $$"""
                    public class ProcessTaskEnd(ILogger<ProcessTaskEnd> logger) : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            Instance instance = context.InstanceDataMutator.Instance;
                            await LogInstanceWhenCompleted(instance);
                            await Task.CompletedTask;
                            return {{HandlerResult}}.Success();
                        }

                        private Task LogInstanceWhenCompleted(Instance instance)
                        {
                            string instanceId = instance.Id;

                            //TODO: Legge til infomrasjon for når tjenesten er arkivert
                            logger.LogInformation("Konkursbehandling arkivert {InstanceId}", instanceId);
                            return Task.CompletedTask;
                        }
                    }
                    """
            },
            {
                "not async, only ever returning Task.CompletedTask",
                """
                    public class MyTaskEndHandler(ILogger<MyTaskEndHandler> logger) : IProcessTaskEnd
                    {
                        public Task End(string taskId, Instance instance)
                        {
                            if (taskId == "Task_2" || taskId == "Task_2Revisor")
                            {
                                logger.LogInformation("Missing scope for task {TaskId} of {InstanceId}", taskId, instance.Id);
                            }
                            return Task.CompletedTask;
                        }
                    }
                    """,
                $$"""
                    public class MyTaskEndHandler(ILogger<MyTaskEndHandler> logger) : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => taskId == "Task_2" || taskId == "Task_2Revisor";

                        public Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            string taskId = context.TaskId;
                            Instance instance = context.InstanceDataMutator.Instance;
                            if (taskId == "Task_2" || taskId == "Task_2Revisor")
                            {
                                logger.LogInformation("Missing scope for task {TaskId} of {InstanceId}", taskId, instance.Id);
                            }
                            return Task.FromResult<{{HandlerResult}}>({{HandlerResult}}.Success());
                        }
                    }
                    """
            },
            {
                "not async, returning another task",
                """
                    public class Starter : IProcessTaskStart
                    {
                        public Task Start(string taskId, Instance instance, Dictionary<string, string>? prefill)
                        {
                            if (taskId == "Task_2")
                                return Task.CompletedTask;
                            return Prepare(instance);
                        }

                        private static Task Prepare(Instance instance) => Task.CompletedTask;
                    }
                    """,
                $$"""
                    public class Starter : {{IOnTaskStartingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskStartingContext}} context)
                        {
                            string taskId = context.TaskId;
                            Instance instance = context.InstanceDataMutator.Instance;
                            if (taskId == "Task_2")
                                return {{HandlerResult}}.Success();
                            await Prepare(instance);
                            return {{HandlerResult}}.Success();
                        }

                        private static Task Prepare(Instance instance) => Task.CompletedTask;
                    }
                    """
            },
            {
                "a return of another task inside a condition",
                """
                    public class Starter : IProcessTaskStart
                    {
                        public Task Start(string taskId, Instance instance, Dictionary<string, string>? prefill)
                        {
                            if (taskId == "Task_2") return Prepare(instance);
                            return Task.CompletedTask;
                        }

                        private static Task Prepare(Instance instance) => Task.CompletedTask;
                    }
                    """,
                $$"""
                    public class Starter : {{IOnTaskStartingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => taskId == "Task_2";

                        public async Task<{{HandlerResult}}> Execute({{OnTaskStartingContext}} context)
                        {
                            string taskId = context.TaskId;
                            Instance instance = context.InstanceDataMutator.Instance;
                            if (taskId == "Task_2") { await Prepare(instance); return {{HandlerResult}}.Success(); }
                            return {{HandlerResult}}.Success();
                        }

                        private static Task Prepare(Instance instance) => Task.CompletedTask;
                    }
                    """
            },
            {
                "returning a conditional task, which await would bind tighter than",
                """
                    public class Hook : IProcessTaskEnd
                    {
                        public Task End(string taskId, Instance instance)
                        {
                            return taskId == "Task_1" ? Work(instance) : Task.CompletedTask;
                        }

                        private static Task Work(Instance instance) => Task.Delay(1);
                    }
                    """,
                $$"""
                    public class Hook : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            string taskId = context.TaskId;
                            Instance instance = context.InstanceDataMutator.Instance;
                            await (taskId == "Task_1" ? Work(instance) : Task.CompletedTask);
                            return {{HandlerResult}}.Success();
                        }

                        private static Task Work(Instance instance) => Task.Delay(1);
                    }
                    """
            },
            {
                "an expression body with ??, which await would bind tighter than",
                """
                    public class Hook(Func<Task>? work) : IProcessTaskEnd
                    {
                        public Task End(string taskId, Instance instance) => work?.Invoke() ?? Task.CompletedTask;
                    }
                    """,
                $$"""
                    public class Hook(Func<Task>? work) : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            await (work?.Invoke() ?? Task.CompletedTask);
                            return {{HandlerResult}}.Success();
                        }
                    }
                    """
            },
            {
                "an expression body that throws",
                """
                    public class Abandoned : IProcessTaskAbandon
                    {
                        public Task Abandon(string taskId, Instance instance) => throw new NotSupportedException("Not abandoned");
                    }
                    """,
                $$"""
                    public class Abandoned : {{IOnTaskAbandoningHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public Task<{{HandlerResult}}> Execute({{OnTaskAbandoningContext}} context) => throw new NotSupportedException("Not abandoned");
                    }
                    """
            },
            {
                "an expression body returning Task.CompletedTask",
                """
                    public class Abandoned : IProcessTaskAbandon
                    {
                        public Task Abandon(string taskId, Instance instance) => Task.CompletedTask;
                    }
                    """,
                $$"""
                    public class Abandoned : {{IOnTaskAbandoningHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => false;

                        public Task<{{HandlerResult}}> Execute({{OnTaskAbandoningContext}} context) => Task.FromResult<{{HandlerResult}}>({{HandlerResult}}.Success());
                    }
                    """
            },
            {
                "an async expression body",
                """
                    public class ProcessTaskEnd : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance) => await Archive(instance);

                        private static Task Archive(Instance instance) => Task.CompletedTask;
                    }
                    """,
                $$"""
                    public class ProcessTaskEnd : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            Instance instance = context.InstanceDataMutator.Instance;
                            await Archive(instance);
                            return {{HandlerResult}}.Success();
                        }

                        private static Task Archive(Instance instance) => Task.CompletedTask;
                    }
                    """
            },
            {
                "an explicit implementation",
                """
                    public class ProcessTaskEnd : IProcessTaskEnd
                    {
                        async Task IProcessTaskEnd.End(string taskId, Instance instance)
                        {
                            if (taskId == "Task_1")
                            {
                                await Task.Delay(1);
                            }
                        }
                    }
                    """,
                $$"""
                    public class ProcessTaskEnd : {{IOnTaskEndingHandler}}
                    {
                        bool {{IOnTaskEndingHandler}}.ShouldRunForTask(string taskId) => taskId == "Task_1";

                        async Task<{{HandlerResult}}> {{IOnTaskEndingHandler}}.Execute({{OnTaskEndingContext}} context)
                        {
                            string taskId = context.TaskId;
                            if (taskId == "Task_1")
                            {
                                await Task.Delay(1);
                            }
                            return {{HandlerResult}}.Success();
                        }
                    }
                    """
            },
            {
                "parameters named otherwise, and a field named context",
                """
                    public class ProcessTaskEnd : IProcessTaskEnd
                    {
                        private readonly object context = new();

                        public async Task End(string elementId, Instance _)
                        {
                            if (elementId == "Task_1")
                            {
                                lock (context) { }
                                await Task.Delay(1);
                            }
                        }
                    }
                    """,
                $$"""
                    public class ProcessTaskEnd : {{IOnTaskEndingHandler}}
                    {
                        private readonly object context = new();

                        public bool ShouldRunForTask(string taskId) => taskId == "Task_1";

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} hookContext)
                        {
                            string elementId = hookContext.TaskId;
                            if (elementId == "Task_1")
                            {
                                lock (context) { }
                                await Task.Delay(1);
                            }
                            return {{HandlerResult}}.Success();
                        }
                    }
                    """
            },
            {
                "Task written with its namespace",
                """
                    public class ProcessTaskEnd : IProcessTaskEnd
                    {
                        public async System.Threading.Tasks.Task End(string taskId, Instance instance)
                        {
                            if (taskId.Equals("Task_1", StringComparison.InvariantCulture))
                            {
                                await System.Threading.Tasks.Task.Delay(1);
                            }
                        }
                    }
                    """,
                $$"""
                    public class ProcessTaskEnd : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => taskId == "Task_1";

                        public async System.Threading.Tasks.Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            string taskId = context.TaskId;
                            if (taskId.Equals("Task_1", StringComparison.InvariantCulture))
                            {
                                await System.Threading.Tasks.Task.Delay(1);
                            }
                            return {{HandlerResult}}.Success();
                        }
                    }
                    """
            },
            {
                "a class with two task hooks, which needs a filter per interface",
                """
                    public class Lifecycle : IProcessTaskStart, IProcessTaskEnd
                    {
                        public async Task Start(string taskId, Instance instance, Dictionary<string, string>? prefill)
                        {
                            if (taskId != "Task_1") return;
                            await Task.Delay(1);
                        }

                        public async Task End(string taskId, Instance instance)
                        {
                            if (!taskId.Equals("Task_2")) { return; }
                            await Task.Delay(taskId.Length);
                        }
                    }
                    """,
                $$"""
                    public class Lifecycle : {{IOnTaskStartingHandler}}, {{IOnTaskEndingHandler}}
                    {
                        bool {{IOnTaskStartingHandler}}.ShouldRunForTask(string taskId) => taskId == "Task_1";

                        public async Task<{{HandlerResult}}> Execute({{OnTaskStartingContext}} context)
                        {
                            await Task.Delay(1);
                            return {{HandlerResult}}.Success();
                        }

                        bool {{IOnTaskEndingHandler}}.ShouldRunForTask(string taskId) => taskId == "Task_2";

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            string taskId = context.TaskId;
                            await Task.Delay(taskId.Length);
                            return {{HandlerResult}}.Success();
                        }
                    }
                    """
            },
        };

    [Theory]
    [MemberData(nameof(Ported))]
    public async Task PortsTheHook(string label, string before, string after)
    {
        var app = TestApp.Empty();
        _ = label;
        app = app.WithFile("App/" + HookPath, InApp(before));

        var result = await ConvertHooks(app);

        Assert.Equal(InHandlerFile(after), result.Text(HookPath));
        result.Compiles(Target.Value);
    }

    [Fact]
    public async Task PortsLoggerCategoriesThatNameTheHookInterface()
    {
        var app = TestApp.Empty();
        app = app.WithFile(
            "App/" + HookPath,
            InApp(
                """
                public class Hook : IProcessTaskEnd
                {
                    private readonly ILogger<IProcessTaskEnd> _logger;
                    public Hook(ILogger<IProcessTaskEnd> logger) => _logger = logger;

                    public async Task End(string taskId, Instance instance) => await Task.CompletedTask;
                }
                """
            )
        );

        var result = await ConvertHooks(app);

        var source = result.Text(HookPath);
        Assert.Contains($"ILogger<{IOnTaskEndingHandler}> _logger", source);
        Assert.Contains($"ILogger<{IOnTaskEndingHandler}> logger", source);
        result.Compiles(Target.Value);
    }

    [Theory]
    [InlineData("if (!AnyCase.Contains(taskId)) return;")]
    [InlineData("if (taskId != Target || instance.Data == null) return;")]
    [InlineData("if (taskId != Target) return; // Keep this comment")]
    [InlineData("if (taskId != Target) return; else await Task.Delay(1);")]
    [InlineData("await Task.Delay(1); if (taskId != Target) return;")]
    public async Task KeepsGuardsThatDoMoreThanRepeatTheTaskFilter(string guard)
    {
        var app = TestApp.Empty();
        app = app.WithFile(
            "App/" + HookPath,
            InApp(
                $$"""
                public class Hook : IProcessTaskEnd
                {
                    private const string Target = "Task_1";
                    private static readonly HashSet<string> AnyCase = new(StringComparer.OrdinalIgnoreCase) { Target };

                    public async Task End(string taskId, Instance instance)
                    {
                        {{guard}}
                        await Task.Delay(2);
                    }
                }
                """
            )
        );

        var result = await ConvertHooks(app);

        var code = result.Text(HookPath);
        Assert.Contains(
            guard.Replace("return;", $"return {HandlerResult}.Success();", StringComparison.Ordinal),
            code,
            StringComparison.Ordinal
        );
        result.Compiles(Target.Value);
    }

    public static TheoryData<string, string, string, string> Blocked =>
        new()
        {
            {
                "partial method",
                """
                    public partial class Hook : IProcessTaskEnd
                    {
                        public partial Task End(string taskId, Instance instance);
                        public partial Task End(string taskId, Instance instance) => Task.CompletedTask;
                    }
                    """,
                "Hook",
                "the method is partial"
            },
            {
                "hook interface on a different partial declaration",
                """
                    public partial class Hook
                    {
                        public Task End(string taskId, Instance instance) => Task.CompletedTask;
                    }

                    public partial class Hook : IProcessTaskEnd { }
                    """,
                "Hook",
                "the hook interface is not on the same partial declaration as the method"
            },
            {
                "virtual method",
                """
                    public class Hook : IProcessTaskEnd
                    {
                        public virtual Task End(string taskId, Instance instance) => Task.CompletedTask;
                    }
                    """,
                "Hook",
                "it overrides or is overridden"
            },
            {
                "a member named Execute",
                """
                    public class Hook : IProcessTaskEnd
                    {
                        public Task End(string taskId, Instance instance) => Execute(instance);

                        public Task Execute(Instance instance) => Task.CompletedTask;
                    }
                    """,
                "Hook",
                "it already has a member named Execute"
            },
            {
                "a member named ShouldRunForTask",
                """
                    public class Hook : IProcessTaskEnd
                    {
                        public Task End(string taskId, Instance instance) => Task.CompletedTask;

                        public static bool ShouldRunForTask(string taskId) => true;
                    }
                    """,
                "Hook",
                "it already has a member named ShouldRunForTask"
            },
            {
                "reading prefill",
                """
                    public class VarslingService : IProcessTaskStart
                    {
                        public Task Start(string taskId, Instance instance, Dictionary<string, string>? prefill)
                        {
                            prefill?.TryGetValue("melding.varsling.navn", out string? utfyllerNavn);
                            return Task.CompletedTask;
                        }
                    }
                    """,
                "VarslingService",
                "it reads prefill, which v9 does not pass to task start; use IInstantiationProcessor.DataCreation, which gets it"
            },
            {
                "the interface through another interface",
                """
                    public interface IMyHook : IProcessTaskEnd { }

                    public class Hook : IMyHook
                    {
                        public Task End(string taskId, Instance instance) => Task.CompletedTask;
                    }
                    """,
                "Hook",
                "it gets IProcessTaskEnd from another type, which must change with it"
            },
            {
                "called by the app",
                """
                    public class Hook : IProcessTaskEnd
                    {
                        public Task End(string taskId, Instance instance) => Task.CompletedTask;
                    }

                    public class Caller
                    {
                        public Task Call(Instance instance) => new Hook().End("Task_1", instance);
                    }
                    """,
                "Hook",
                "the app calls it at logic/Hook.cs:{call}"
            },
            {
                "inherited from a package",
                """
                    public class DataModelCleanUp : Dibk.Ftpb.Common.AltinnApps.PreSubmitDataModelProcessor
                    {
                        protected override Task ProcessDataModel(Instance instance) => Task.CompletedTask;
                    }
                    """,
                "DataModelCleanUp",
                "it is declared in a package"
            },
            {
                "Task written through an alias",
                """
                    public class Hook : IProcessTaskEnd
                    {
                        public Job End(string taskId, Instance instance) => Job.CompletedTask;
                    }
                    """,
                "Hook",
                "its return type is not written as Task"
            },
        };

    [Theory]
    [MemberData(nameof(Blocked))]
    public async Task ReportsWhyAHookWasNotPorted(string label, string source, string type, string reason)
    {
        var app = TestApp.Empty();
        _ = label;
        var text = InApp(source)
            .Replace(
                "namespace App.Logic;",
                "namespace App.Logic;\n\nusing Job = System.Threading.Tasks.Task;",
                StringComparison.Ordinal
            );
        app = app.WithFile("App/" + HookPath, text);
        var (v8, v9) = source.Contains("IProcessTaskStart", StringComparison.Ordinal)
            ? ("IProcessTaskStart", "IOnTaskStartingHandler")
            : ("IProcessTaskEnd", "IOnTaskEndingHandler");

        var result = await ConvertHooks(app, Package);

        var because = reason.Contains("{call}", StringComparison.Ordinal)
            ? reason.Replace("{call}", $"{LineOf(text, "new Hook().End(")}", StringComparison.Ordinal)
            : reason;
        Assert.Equal(
            [
                Todo(
                    $"{HookPath}:{LineOf(text, $"class {type}")}: {type} implements {v8}, which v9 removed, and was not "
                        + $"ported: {because}. Move the code to {v9}: ShouldRunForTask(taskId) and Execute(context), "
                        + "with instance data from context.InstanceDataMutator."
                ),
            ],
            result.Messages
        );
        Assert.Equal(text, result.Text(HookPath));
    }

    [Fact]
    public async Task AParenthesizedCallPreventsRenamingTheHookMethod()
    {
        var source = InApp(
            """
            public class Hook : IProcessTaskEnd
            {
                public Task End(string taskId, Instance instance) => Task.CompletedTask;
                public Task Call(Instance instance) => (new Hook().End)("Task_1", instance);
            }
            """
        );
        var result = await ConvertHooks(TestApp.Empty().WithFile("App/" + HookPath, source));

        Assert.Contains("the app calls it at", Assert.Single(result.Todos), StringComparison.Ordinal);
        Assert.Equal(source, result.Text(HookPath));
    }

    [Fact]
    public async Task ReportsTheHookWhenALinkedPartialDeclarationListsTheInterface()
    {
        var project = SourceProject.Value.WithLinkedSource(InApp("public partial class Hook : IProcessTaskEnd { }"));
        var source = InApp(
            """
            public partial class Hook
            {
                public Task End(string taskId, Instance instance) => Task.CompletedTask;
            }
            """
        );
        var app = TestApp.Empty().WithFile("App/" + HookPath, source);

        var run = await UpgradeRun.Of(V8App.Snapshot(app, true, () => project), new ProcessHooks());

        Assert.Contains(
            "the hook interface is not on the same partial declaration",
            Assert.Single(new HookResult(run).Todos),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task APortedHook_WarnsAboutRetriesAndHowToAvoidDuplicateCalls()
    {
        var app = TestApp.Empty();
        var source = InApp(
            """
            public class Hook : IProcessTaskEnd
            {
                public Task End(string taskId, Instance instance) => Task.CompletedTask;
            }
            """
        );
        app = app.WithFile("App/" + HookPath, source);
        app = app.WithFile("App/" + "Program.cs", Program("services.AddTransient<IProcessTaskEnd, Hook>();"));

        var result = await ConvertHooks(app);

        Assert.Equal(
            [
                Warning("Program.cs:11: registered Hook as IOnTaskEndingHandler."),
                Ported($"{HookPath}:{LineOf(source, "public class Hook")}", "Hook", "IOnTaskEndingHandler"),
            ],
            result.Messages
        );
    }

    private const string AccessCheck =
        "In v9 this fails the workflow step and may trigger retries. To reject the request before the workflow starts, "
        + "move access checks to IUserActionAuthorizer or an authorization policy and business validation to a task validator.";

    private const string Retry =
        "If the exception escapes, v9 discards the step's pending changes and may retry it. "
        + "Use a task validator to reject invalid input before the transition is accepted. "
        + "Reserve HandlerResult.FailedPermanent(message) for permanent technical failures.";

    [Theory]
    [InlineData("new UnauthorizedAccessException()", "TODO", AccessCheck)]
    [InlineData("new ServiceException(HttpStatusCode.Forbidden, reason)", "TODO", AccessCheck)]
    [InlineData("new ServiceException(message: reason, statusCode: HttpStatusCode.Unauthorized)", "TODO", AccessCheck)]
    [InlineData("new ServiceException(HttpStatusCode.InternalServerError, reason)", "WARN", Retry)]
    [InlineData("new ServiceException((HttpStatusCode)instance.Id.Length, reason)", "WARN", Retry)]
    [InlineData("new InvalidOperationException(reason)", "WARN", Retry)]
    public async Task AThrowInAPortedHook_DistinguishesAccessChecksFromRetryWarnings(
        string exception,
        string level,
        string advice
    )
    {
        var app = TestApp.Empty();
        var source = InApp(
            $$"""
            using Altinn.App.Core.Helpers;
            using System.Net;

            public class MyTaskEndHandler : IProcessTaskEnd
            {
                public Task End(string taskId, Instance instance)
                {
                    if (taskId == "Task_2" && instance.Id.Length == 0)
                    {
                        const string reason = "User must be authenticated through ID-porten";
                        throw {{exception}};
                    }
                    Func<Task> later = () => throw new UnauthorizedAccessException();
                    return Task.CompletedTask;
                }
            }
            """
        );
        app = app.WithFile("App/" + HookPath, source);
        app = app.WithFile(
            "App/" + "Program.cs",
            Program("services.AddTransient<IProcessTaskEnd, MyTaskEndHandler>();")
        );

        var result = await ConvertHooks(app);

        Assert.Equal(
            [
                Warning("Program.cs:11: registered MyTaskEndHandler as IOnTaskEndingHandler."),
                Ported(
                    $"{HookPath}:{LineOf(source, "public class MyTaskEndHandler")}",
                    "MyTaskEndHandler",
                    "IOnTaskEndingHandler"
                ),
                new($"{HookPath}:{LineOf(source, "throw new")}: MyTaskEndHandler throws here. {advice}", level),
            ],
            result.Messages
        );
        result.Compiles(Target.Value);
    }

    [Fact]
    public async Task AThrowInACalledHelper_IsReportedAtTheCheckEvenAcrossFiles()
    {
        var app = TestApp.Empty();
        var source = InApp(
            """
            public class Hook : IProcessTaskEnd
            {
                public Task End(string taskId, Instance instance)
                {
                    Func<Task> later = Checks.Unused;
                    return Checks.Submit(instance);
                }
            }
            """
        );
        app = app.WithFile("App/" + HookPath, source);
        var checks = InApp(
            """
            public static class Checks
            {
                public static Task Submit(Instance instance)
                {
                    CheckMunicipality(instance);
                    return Task.CompletedTask;
                }

                private static void CheckMunicipality(Instance instance)
                {
                    if (instance.Id.Length == 0) throw new InvalidOperationException();
                }

                public static Task Unused() => throw new UnauthorizedAccessException();
            }
            """
        );
        app = app.WithFile("App/" + "logic/Checks.cs", checks);
        app = app.WithFile("App/" + "Program.cs", Program("services.AddTransient<IProcessTaskEnd, Hook>();"));

        var result = await ConvertHooks(app);

        Assert.Equal(
            [
                Warning("Program.cs:11: registered Hook as IOnTaskEndingHandler."),
                Warning(
                    $"logic/Checks.cs:{LineOf(checks, "throw new")}: Checks.CheckMunicipality throws here when called from Hook.End. {Retry}"
                ),
                Ported($"{HookPath}:{LineOf(source, "public class Hook")}", "Hook", "IOnTaskEndingHandler"),
            ],
            result.Messages
        );
    }
}
