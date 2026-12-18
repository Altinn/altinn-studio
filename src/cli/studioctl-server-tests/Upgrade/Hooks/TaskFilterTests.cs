using Altinn.Studio.Common.AppTesting;
using static Studioctl.Tests.Upgrade.Hooks.HookExamples;

namespace Studioctl.Tests.Upgrade.Hooks;

public sealed class TaskFilterTests
{
    public static TheoryData<string, string, string> Filters =>
        new()
        {
            { "no filter", "Work();", "true" },
            { "an if around the body", "if (taskId == \"Task_1\") { Work(); }", "taskId == \"Task_1\"" },
            { "an early return", "if (taskId != \"Task_1\") return; Work();", "taskId == \"Task_1\"" },
            { "a call before the guard", "Work(); if (taskId != \"Task_1\") return; Work();", "true" },
            {
                "if and else if",
                "if (taskId == \"Task_1\") { Work(); } else if (taskId == \"Task_2\") { Work(); }",
                "taskId == \"Task_1\" || taskId == \"Task_2\""
            },
            { "an else that does something", "if (taskId == \"Task_1\") { Work(); } else { Work(); }", "true" },
            {
                "|| in one condition",
                "if (taskId == \"Task_1\" || taskId == \"Task_2\") Work();",
                "taskId == \"Task_1\" || taskId == \"Task_2\""
            },
            {
                "|| with another condition in an early return",
                "if (taskId != \"Task_1\" || instance?.Data == null) { return; } Work();",
                "taskId == \"Task_1\""
            },
            {
                "&& with another condition",
                "if (instance.Id == \"x\" && taskId == \"Task_Signature\" || instance.Id != \"x\" && taskId == \"Task_Payment\") Work();",
                "taskId == \"Task_Signature\" || taskId == \"Task_Payment\""
            },
            { "negated and parenthesized", "if (!(taskId == \"Task_1\")) return; Work();", "taskId == \"Task_1\"" },
            { "the constant on the left", "if (\"Task_1\" == taskId) Work();", "taskId == \"Task_1\"" },
            {
                "Equals with a comparison that respects case",
                "if (taskId.Equals(\"Task_1\", StringComparison.InvariantCulture)) Work();",
                "taskId == \"Task_1\""
            },
            {
                "Equals ignoring case",
                "if (taskId.Equals(\"Task_1\", StringComparison.OrdinalIgnoreCase)) Work();",
                "true"
            },
            { "string.Equals", "if (string.Equals(taskId, \"Task_1\")) Work();", "taskId == \"Task_1\"" },
            { "a constant field", "if (taskId != TaskEnd) return; Work();", "taskId == TaskEnd" },
            {
                "a local constant, which the filter cannot see",
                "const string task = \"Task_1\"; if (taskId != task) return; Work();",
                "taskId == \"Task_1\""
            },
            { "switch labels", "switch (taskId) { case \"Task_3\": Work(); break; }", "taskId == \"Task_3\"" },
            {
                "Contains on a static readonly list",
                "if (!Constants.SkjemaTasks.Contains(taskId)) return; Work();",
                "Constants.SkjemaTasks.Contains(taskId)"
            },
            {
                "Contains on a set with a comparer, which may ignore case",
                "if (!Constants.AnyCase.Contains(taskId)) return; Work();",
                "true"
            },
            {
                "an awaited Task.CompletedTask, which does nothing",
                "if (taskId == \"Task_1\") { Work(); } await Task.CompletedTask;",
                "taskId == \"Task_1\""
            },
            {
                "a throw in a guard",
                "if (taskId.Equals(\"Task_1\") && !instance.Data.Any(d => d.DataType == \"Signatur\")) { throw new InvalidOperationException(\"Signatur\"); }",
                "taskId == \"Task_1\""
            },
            {
                "a throw in a guard that calls nothing",
                "if (taskId == \"Task_1\" && instance.Data.Count == 0) { throw new InvalidOperationException(\"No data\"); }",
                "taskId == \"Task_1\""
            },
            { "the task id given to a helper", "await Helper(taskId);", "true" },
            {
                "a read through a helper before the guard",
                "var form = await Read(instance); if (form.Length > 0 && taskId == \"Task_Signature\") Work();",
                "true"
            },
            {
                "a catch that continues after the try, entered from a guard that does nothing itself",
                "try { if (taskId != \"Task_1\") { var item = instance.Data[5]; return; } } catch (ArgumentOutOfRangeException) { } Work();",
                "true"
            },
            { "nothing to do", "", "false" },
        };

    [Theory]
    [MemberData(nameof(Filters))]
    public async Task FiltersOnTheTasksTheHookDoesAnythingFor(string label, string body, string expected)
    {
        var app = TestApp.Empty();
        _ = label;
        app = app.WithFile(
            "App/" + "logic/Hook.cs",
            InApp(
                $$"""
                public static class Constants
                {
                    public static readonly List<string> SkjemaTasks = [ "UtfyllingForside", "UtfyllingKonkurs" ];
                    public static readonly HashSet<string> AnyCase = new(StringComparer.OrdinalIgnoreCase) { "Task_1" };
                }

                public class Hook : IProcessTaskEnd
                {
                    private const string TaskEnd = "Task_1";

                    public async Task End(string taskId, Instance instance)
                    {
                        {{body}}
                    }

                    private static void Work() { }

                    private static Task Helper(string taskId) => Task.CompletedTask;

                    private static Task<string> Read(Instance instance) => Task.FromResult(instance.Id);
                }
                """
            )
        );
        var result = await ConvertHooks(app);
        Assert.Contains($"ShouldRunForTask(string taskId) => {expected};", result.Text("logic/Hook.cs"));
    }
}
