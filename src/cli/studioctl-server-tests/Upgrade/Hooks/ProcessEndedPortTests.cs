using Altinn.Studio.Common.AppTesting;
using static Studioctl.Tests.Upgrade.Hooks.HookExamples;

namespace Studioctl.Tests.Upgrade.Hooks;

public sealed class ProcessEndedPortTests
{
    [Fact]
    public async Task AProcessEndHook_BecomesAnOnProcessEndedHandler()
    {
        var app = TestApp.Empty();
        app = app.WithFile(
            "App/" + "logic/ProcessEnd.cs",
            InApp(
                """
                public class ProcessEnd(ILogger<ProcessEnd> logger) : IProcessEnd
                {
                    public async Task End(Instance instance, List<InstanceEvent> events)
                    {
                        logger.LogInformation("Process ended for {InstanceId}", instance.Id);
                        await Task.CompletedTask;
                    }
                }
                """
            )
        );
        app = app.WithFile("App/" + "Program.cs", Program("services.AddTransient<IProcessEnd, ProcessEnd>();"));

        var result = await ConvertHooks(app);
        Assert.Contains(
            result.Warnings,
            warning =>
                warning.Contains(
                    "The process has already ended when this hook runs. A failure cannot prevent it from ending. "
                        + "Validate user input before the final transition is accepted.",
                    StringComparison.Ordinal
                )
        );

        Assert.Equal(
            InHandlerFile(
                $$"""
                public class ProcessEnd(ILogger<ProcessEnd> logger) : {{IOnProcessEndedHandler}}
                {
                    public async Task<{{HandlerResult}}> Execute({{OnProcessEndedContext}} context)
                    {
                        Instance instance = context.InstanceDataMutator.Instance;
                        logger.LogInformation("Process ended for {InstanceId}", instance.Id);
                        await Task.CompletedTask;
                        return {{HandlerResult}}.Success();
                    }
                }
                """
            ),
            result.Text("logic/ProcessEnd.cs")
        );
        Assert.Equal(
            WithProcessImport(Program($"services.AddTransient<{IOnProcessEndedHandler}, ProcessEnd>();")),
            result.Text("Program.cs")
        );
        result.Compiles(Target.Value);
    }

    [Fact]
    public async Task AProcessEndHookThatReadsTheEvents_IsATodo()
    {
        var app = TestApp.Empty();
        var source = InApp(
            """
            public class ProcessEnd : IProcessEnd
            {
                public Task End(Instance instance, List<InstanceEvent>? events) => Task.Delay(events?.Count ?? 0);
            }
            """
        );
        app = app.WithFile("App/" + "logic/ProcessEnd.cs", source);

        var result = await ConvertHooks(app);

        Assert.Equal(
            [
                Todo(
                    $"logic/ProcessEnd.cs:{LineOf(source, "public class")}: ProcessEnd implements IProcessEnd, which v9 "
                        + "removed, and was not ported: it reads events, which v9 does not pass; read "
                        + "context.InstanceDataMutator.Instance.Process. Move the code to IOnProcessEndedHandler: "
                        + "Execute(context), with instance data from context.InstanceDataMutator."
                ),
            ],
            result.Messages
        );
        Assert.Equal(source, result.Text("logic/ProcessEnd.cs"));
    }
}
