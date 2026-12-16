using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Studioctl.Tests.Upgrade;

public sealed class RemovedArgumentsTests
{
    private const string Id = "csharp.removedArguments";
    private const string Path = "App/logic/HiddenData.cs";

    private const string Usings = """
        global using System;
        global using System.Threading.Tasks;
        """;

    private const string State = """
        namespace Altinn.App.Core.Internal.Expressions
        {
            public sealed class LayoutEvaluatorState { }
        }
        """;

    private static readonly Lazy<CSharpProject> _v8 = new(() =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                State
                    + """

                    namespace Altinn.App.Core.Helpers
                    {
                        public enum RowRemovalOption { DeleteRow, SetToNull, Ignore }
                    }

                    namespace Altinn.App.Core.Internal.Expressions
                    {
                        public static class LayoutEvaluator
                        {
                            public static void RemoveHiddenData(
                                LayoutEvaluatorState state, Altinn.App.Core.Helpers.RowRemovalOption rowRemovalOption) { }
                            public static System.Threading.Tasks.Task RemoveHiddenDataAsync(
                                LayoutEvaluatorState state, Altinn.App.Core.Helpers.RowRemovalOption rowRemovalOption) => null!;
                            public static System.Threading.Tasks.Task RemoveHiddenDataAsync(
                                LayoutEvaluatorState state,
                                Altinn.App.Core.Helpers.RowRemovalOption rowRemovalOption,
                                bool evaluateRemoveWhenHidden) => null!;
                        }
                    }

                    namespace Altinn.App.Core.Features
                    {
                        public interface IInstanceDataAccessor
                        {
                            IInstanceDataAccessor GetCleanAccessor(
                                Altinn.App.Core.Helpers.RowRemovalOption rowRemovalOption =
                                    Altinn.App.Core.Helpers.RowRemovalOption.SetToNull);
                        }

                        public interface IFormDataWrapper
                        {
                            void RemoveField(string path, Altinn.App.Core.Helpers.RowRemovalOption rowRemovalOption);
                        }
                    }

                    namespace Altinn.App.Core.Internal.Validation
                    {
                        public interface IValidationService
                        {
                            System.Threading.Tasks.Task<object> ValidateInstanceAtTask(
                                Altinn.App.Core.Features.IInstanceDataAccessor dataAccessor,
                                string taskId,
                                System.Collections.Generic.List<string>? ignoredValidators,
                                bool? onlyIncrementalValidators,
                                string? language);
                            System.Threading.Tasks.Task<object> ValidateIncrementalFormData(
                                Altinn.App.Core.Features.IInstanceDataAccessor dataAccessor,
                                string taskId,
                                object changes,
                                System.Collections.Generic.List<string>? ignoredValidators,
                                string? language);
                        }
                    }
                    """
            )
        )
    );

    // What v9 has of the same: no RowRemovalOption, and no language.
    private static readonly Lazy<CSharpProject> _v9 = new(() =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                State
                    + """

                    namespace Altinn.App.Core.Helpers
                    {
                        public static class Unrelated { }
                    }

                    namespace Altinn.App.Core.Internal.Expressions
                    {
                        public static class LayoutEvaluator
                        {
                            public static System.Threading.Tasks.Task RemoveHiddenData(
                                LayoutEvaluatorState state, bool evaluateRemoveWhenHidden) => null!;
                        }
                    }

                    namespace Altinn.App.Core.Features
                    {
                        public interface IInstanceDataAccessor
                        {
                            IInstanceDataAccessor GetCleanAccessor();
                        }

                        public interface IFormDataWrapper
                        {
                            void RemoveField(string path);
                        }
                    }

                    namespace Altinn.App.Core.Internal.Validation
                    {
                        public interface IValidationService
                        {
                            System.Threading.Tasks.Task<object> ValidateInstanceAtTask(
                                Altinn.App.Core.Features.IInstanceDataAccessor dataAccessor,
                                string taskId,
                                System.Collections.Generic.List<string>? ignoredValidators,
                                bool? onlyIncrementalValidators);
                            System.Threading.Tasks.Task<object> ValidateIncrementalFormData(
                                Altinn.App.Core.Features.IInstanceDataAccessor dataAccessor,
                                string taskId,
                                object changes,
                                System.Collections.Generic.List<string>? ignoredValidators);
                        }
                    }
                    """
            )
        )
    );

    // Without the project the migration has only what the code says. With it, the compiler says what a name means.
    private static Task<UpgradeRun> Run(string code, bool compiled) =>
        UpgradeRun.Of(
            V8App.Snapshot(
                TestApp.Empty().WithFile("App/Usings.cs", Usings).WithFile(Path, code),
                compiled,
                () => _v8.Value
            ),
            new RemovedArguments()
        );

    // The errors of the upgraded code compiled against v9.
    private static IEnumerable<string> V9Errors(UpgradeRun run) =>
        _v9
            .Value.WithoutCode.AddSyntaxTrees(
                CSharpSyntaxTree.ParseText(Usings, cancellationToken: TestContext.Current.CancellationToken),
                CSharpSyntaxTree.ParseText(run.Text(Path), cancellationToken: TestContext.Current.CancellationToken)
            )
            .GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .Select(diagnostic => diagnostic.ToString());

    private static IEnumerable<(string Code, int Line)> Found(UpgradeRun run, FindingKind kind) =>
        run.Step(Id).Findings.Where(finding => finding.Kind == kind).Select(f => (f.Code, f.Evidence[0].Line));

    [Fact]
    public async Task RemovesTheOptionWhereTheCompilerSaysTheCallIsTheLibrarys()
    {
        // As the migration of the Async suffix leaves the calls, which then no longer bind against v8.
        var run = await Run(
            """
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Helpers;
            using Altinn.App.Core.Internal.Expressions;

            public class HiddenData
            {
                public async Task Clean(LayoutEvaluatorState state, IInstanceDataAccessor accessor, IFormDataWrapper wrapper)
                {
                    await LayoutEvaluator.RemoveHiddenData(state, RowRemovalOption.SetToNull, evaluateRemoveWhenHidden: false);
                    await LayoutEvaluator.RemoveHiddenData(state, RowRemovalOption.DeleteRow, evaluateRemoveWhenHidden: true);
                    await LayoutEvaluator.RemoveHiddenData(
                        state,
                        RowRemovalOption.DeleteRow,
                        false
                    );
                    var clean = accessor.GetCleanAccessor(RowRemovalOption.DeleteRow);
                    var named = accessor.GetCleanAccessor(rowRemovalOption: RowRemovalOption.SetToNull);
                    wrapper.RemoveField("group[0]", RowRemovalOption.DeleteRow);
                    wrapper.RemoveField(
                        "group[1]",
                        Altinn.App.Core.Helpers.RowRemovalOption.DeleteRow
                    );
                }
            }
            """,
            compiled: true
        );

        Assert.Equal(
            """
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Helpers;
            using Altinn.App.Core.Internal.Expressions;

            public class HiddenData
            {
                public async Task Clean(LayoutEvaluatorState state, IInstanceDataAccessor accessor, IFormDataWrapper wrapper)
                {
                    await LayoutEvaluator.RemoveHiddenData(state, evaluateRemoveWhenHidden: false);
                    await LayoutEvaluator.RemoveHiddenData(state, evaluateRemoveWhenHidden: true);
                    await LayoutEvaluator.RemoveHiddenData(
                        state,
                        false
                    );
                    var clean = accessor.GetCleanAccessor();
                    var named = accessor.GetCleanAccessor();
                    wrapper.RemoveField("group[0]");
                    wrapper.RemoveField(
                        "group[1]"
                    );
                }
            }
            """,
            run.Text(Path)
        );
        Assert.Equal(
            [
                ("csharp.rewrite.removedRowRemovalOption", 10),
                ("csharp.rewrite.removedRowRemovalOption", 13),
                ("csharp.rewrite.removedRowRemovalOption", 16),
                ("csharp.rewrite.removedRowRemovalOption", 18),
                ("csharp.rewrite.removedRowRemovalOption", 21),
            ],
            Found(run, FindingKind.Changed)
        );
        // SetToNull kept the rows, so the rows after them get another index.
        Assert.Equal(
            [("csharp.rewrite.rowRemovalOptionRowsKept", 9), ("csharp.rewrite.rowRemovalOptionRowsKept", 17)],
            Found(run, FindingKind.Manual)
        );
        Assert.Empty(V9Errors(run));
    }

    [Fact]
    public async Task RemovesAnOptionOfUnknownValueAndReportsItAndWhereTheTypeIsNamed()
    {
        var run = await Run(
            """
            using Altinn.App.Core.Helpers;
            using Altinn.App.Core.Internal.Expressions;

            public class HiddenData
            {
                public Task Clean(LayoutEvaluatorState state, RowRemovalOption option) =>
                    LayoutEvaluator.RemoveHiddenDataAsync(state, option, true);
            }
            """,
            compiled: true
        );

        Assert.Contains(
            "LayoutEvaluator.RemoveHiddenDataAsync(state, true);",
            run.Text(Path),
            StringComparison.Ordinal
        );
        Assert.Equal(
            [("csharp.rewrite.rowRemovalOptionRowsKept", 7), ("csharp.rewrite.removedRowRemovalOptionType", 6)],
            Found(run, FindingKind.Manual)
        );
    }

    [Fact]
    public async Task FindsTheArgumentByTheParameterItIsGivenTo()
    {
        var run = await Run(
            """
            using Altinn.App.Core.Features;

            public class HiddenData
            {
                public void Clean(IInstanceDataAccessor accessor, IFormDataWrapper wrapper)
                {
                    var clean = accessor.GetCleanAccessor(0);
                    wrapper.RemoveField("group[0]", default);
                }
            }
            """,
            compiled: true
        );

        Assert.Contains("var clean = accessor.GetCleanAccessor();", run.Text(Path), StringComparison.Ordinal);
        Assert.Contains("wrapper.RemoveField(\"group[0]\");", run.Text(Path), StringComparison.Ordinal);
        // 0 and default are SetToNull, which kept the rows.
        Assert.Equal(
            [("csharp.rewrite.rowRemovalOptionRowsKept", 7), ("csharp.rewrite.rowRemovalOptionRowsKept", 8)],
            Found(run, FindingKind.Manual)
        );
        Assert.Empty(Found(run, FindingKind.Changed));
        Assert.Empty(V9Errors(run));
    }

    [Fact]
    public async Task KeepsTheCommentsAroundARemovedArgument()
    {
        var run = await Run(
            """
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Helpers;

            public class HiddenData
            {
                public void Clean(IFormDataWrapper wrapper)
                {
                    wrapper.RemoveField(
                        "group[0]",
                        // Delete the row, so that the XSD validates
                        RowRemovalOption.DeleteRow
                    );
                    wrapper.RemoveField("group[1]", RowRemovalOption.DeleteRow /* like the task end */);
                    wrapper.RemoveField(
                        "group[2]",
                        RowRemovalOption.DeleteRow // rows are gone
                    );
                    wrapper.RemoveField("group[3]", /* hidden rows */ RowRemovalOption.DeleteRow);
                    wrapper.RemoveField(
                        "group[4]", // the last group
                        RowRemovalOption.DeleteRow
                    );
                    wrapper.RemoveField(
                        // the option first
                        rowRemovalOption: RowRemovalOption.DeleteRow, // as v9 does
                        path: "group[5]"
                    );
                }
            }
            """,
            compiled: true
        );

        Assert.Equal(
            """
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Helpers;

            public class HiddenData
            {
                public void Clean(IFormDataWrapper wrapper)
                {
                    wrapper.RemoveField(
                        "group[0]"
                        // Delete the row, so that the XSD validates
                    );
                    wrapper.RemoveField("group[1]" /* like the task end */);
                    wrapper.RemoveField(
                        "group[2]"
                        // rows are gone
                    );
                    wrapper.RemoveField("group[3]" /* hidden rows */);
                    wrapper.RemoveField(
                        "group[4]" // the last group
                    );
                    wrapper.RemoveField(
                        // the option first
                        // as v9 does
                        path: "group[5]"
                    );
                }
            }
            """,
            run.Text(Path)
        );
        Assert.Empty(V9Errors(run));
    }

    [Fact]
    public async Task RemovesTheLanguageOfTheValidationServiceOfTheLibrary()
    {
        var run = await Run(Validation, compiled: true);

        Assert.Equal(
            """
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Internal.Validation;

            public class Validation
            {
                public async Task Run(IValidationService validation, IInstanceDataAccessor accessor, string? language)
                {
                    await validation.ValidateInstanceAtTask(accessor, "Task_1", null, null);
                    await validation.ValidateIncrementalFormData(
                        accessor,
                        "Task_1",
                        new object(),
                        ignoredValidators: null
                    );
                }

                // The app's own method of the same name keeps its language.
                public Task ValidateInstanceAtTask(IInstanceDataAccessor a, string t, object? i, bool? o, string? language) =>
                    Task.CompletedTask;

                public Task RunOwn(IInstanceDataAccessor accessor) => ValidateInstanceAtTask(accessor, "Task_1", null, null, "es");
            }
            """,
            run.Text(Path)
        );
        Assert.Equal(
            [("csharp.rewrite.removedValidationLanguage", 8), ("csharp.rewrite.removedValidationLanguage", 14)],
            Found(run, FindingKind.Changed)
        );
        Assert.Empty(Found(run, FindingKind.Manual));
        Assert.Empty(V9Errors(run));
    }

    [Fact]
    public async Task WithoutTheProjectReportsCallsWithAsManyArgumentsAsTheValidationServiceTook()
    {
        var run = await Run(Validation, compiled: false);

        Assert.Equal(Validation, run.Text(Path));
        // The app's own method of the name cannot be told apart.
        Assert.Equal(
            [
                ("csharp.rewrite.checkValidationLanguage", 8),
                ("csharp.rewrite.checkValidationLanguage", 9),
                ("csharp.rewrite.checkValidationLanguage", 22),
            ],
            Found(run, FindingKind.Manual)
        );
    }

    private const string Validation = """
        using Altinn.App.Core.Features;
        using Altinn.App.Core.Internal.Validation;

        public class Validation
        {
            public async Task Run(IValidationService validation, IInstanceDataAccessor accessor, string? language)
            {
                await validation.ValidateInstanceAtTask(accessor, "Task_1", null, null, language);
                await validation.ValidateIncrementalFormData(
                    accessor,
                    "Task_1",
                    new object(),
                    ignoredValidators: null,
                    language: language
                );
            }

            // The app's own method of the same name keeps its language.
            public Task ValidateInstanceAtTask(IInstanceDataAccessor a, string t, object? i, bool? o, string? language) =>
                Task.CompletedTask;

            public Task RunOwn(IInstanceDataAccessor accessor) => ValidateInstanceAtTask(accessor, "Task_1", null, null, "es");
        }
        """;

    private const string Implementations = """
        using System.Collections.Generic;
        using Altinn.App.Core.Features;
        using Altinn.App.Core.Internal.Validation;

        public class AppValidationService : IValidationService
        {
            public Task<object> ValidateInstanceAtTask(
                IInstanceDataAccessor dataAccessor,
                string taskId,
                List<string>? ignoredValidators,
                bool? onlyIncrementalValidators,
                string? language
            ) => Task.FromResult(new object());

            public Task<object> ValidateIncrementalFormData(
                IInstanceDataAccessor dataAccessor,
                string taskId,
                object changes,
                List<string>? ignoredValidators,
                string? language
            ) => Task.FromResult(new object());
        }

        namespace MyApp
        {
            public interface IValidationService { }

            public class OwnValidation : IValidationService { }
        }
        """;

    [Theory]
    [InlineData(true, new[] { 5 })]
    [InlineData(false, new[] { 5, 28 })]
    public async Task ReportsTypesThatImplementTheValidationService(bool compiled, int[] lines)
    {
        var run = await Run(Implementations, compiled);

        Assert.Equal(Implementations, run.Text(Path));
        Assert.Equal(
            lines.Select(line => ("csharp.rewrite.validationServiceImplementation", line)),
            Found(run, FindingKind.Manual)
        );
    }

    [Fact]
    public async Task WithoutTheProjectRemovesNothingAndReportsTheCallsThatLookLikeTheyPassTheOption()
    {
        const string code = """
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Helpers;

            public class HiddenData
            {
                public void Clean(IInstanceDataAccessor accessor, IFormDataWrapper wrapper, RowRemovalOption option)
                {
                    var clean = accessor.GetCleanAccessor(rowRemovalOption: option);
                    wrapper.RemoveField("group[0]", RowRemovalOption.DeleteRow);
                    wrapper.RemoveField("group[1]", option);
                }
            }
            """;

        var run = await Run(code, compiled: false);

        Assert.Equal(code, run.Text(Path));
        Assert.Equal(
            [
                ("csharp.rewrite.checkRowRemovalOption", 8),
                ("csharp.rewrite.checkRowRemovalOption", 9),
                ("csharp.rewrite.removedRowRemovalOptionType", 6),
            ],
            Found(run, FindingKind.Manual)
        );
    }

    [Fact]
    public async Task ReportsGetCleanAccessorWithoutAnArgument()
    {
        const string code = """
            using Altinn.App.Core.Features;

            public class HiddenData
            {
                public IInstanceDataAccessor Clean(IInstanceDataAccessor accessor) => accessor.GetCleanAccessor();
            }
            """;

        var run = await Run(code, compiled: true);

        Assert.Equal(code, run.Text(Path));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("csharp.rewrite.rowRemovalOptionRowsKept", 5), (finding.Code, finding.Evidence[0].Line));
        Assert.Contains("ToOriginalField", finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesTheAppsOwnTypeOfTheSameName(bool compiled)
    {
        const string code = """
            namespace MyApp
            {
                public enum RowRemovalOption { Keep }

                public class Rows
                {
                    public void RemoveField(string path, RowRemovalOption option) { }

                    public void Run() => RemoveField("a", option: RowRemovalOption.Keep);
                }
            }
            """;

        var run = await Run(code, compiled);

        Assert.Equal(code, run.Text(Path));
        if (compiled)
            Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task ReportsAnAppMethodThatTakesTheOptionOfTheLibrary()
    {
        const string code = """
            using Altinn.App.Core.Helpers;

            public class Rows
            {
                public void RemoveField(string path, RowRemovalOption option) { }

                public void Run() => RemoveField("a", RowRemovalOption.SetToNull);
            }
            """;

        var run = await Run(code, compiled: true);

        Assert.Equal(code, run.Text(Path));
        Assert.Equal(
            [("csharp.rewrite.removedRowRemovalOptionType", 5), ("csharp.rewrite.removedRowRemovalOptionType", 7)],
            Found(run, FindingKind.Manual)
        );
    }

    [Fact]
    public async Task ReportsADynamicCallAndOneThatBindsToNothing()
    {
        const string code = """
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Helpers;

            public class HiddenData
            {
                public void Clean(dynamic accessor, IFormDataWrapper wrapper, dynamic option)
                {
                    var clean = accessor.GetCleanAccessor(RowRemovalOption.DeleteRow);
                    wrapper.RemoveField("group[0]", option);
                    Missing.RemoveField("group[1]", RowRemovalOption.DeleteRow);
                }
            }
            """;

        var run = await Run(code, compiled: true);

        Assert.Equal(code, run.Text(Path));
        Assert.Equal(
            [
                ("csharp.rewrite.checkRowRemovalOption", 8),
                ("csharp.rewrite.checkRowRemovalOption", 9),
                ("csharp.rewrite.checkRowRemovalOption", 10),
            ],
            Found(run, FindingKind.Manual)
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesTheSynchronousRemoveHiddenDataToTheMigrationOfTheAsyncSuffix(bool compiled)
    {
        const string code = """
            using Altinn.App.Core.Helpers;
            using Altinn.App.Core.Internal.Expressions;

            public class HiddenData
            {
                public void Clean(LayoutEvaluatorState state) =>
                    LayoutEvaluator.RemoveHiddenData(state, RowRemovalOption.SetToNull);
            }
            """;

        var run = await Run(code, compiled);

        Assert.Equal(code, run.Text(Path));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task SyncRemoveHiddenDataInAsyncMethodAwaitedAndOptionRemovedCompilesAgainstV9()
    {
        const string code = """
            using Altinn.App.Core.Helpers;
            using Altinn.App.Core.Internal.Expressions;

            public class HiddenData
            {
                public async Task Clean(LayoutEvaluatorState state)
                {
                    await Task.Yield();
                    LayoutEvaluator.RemoveHiddenData(state, RowRemovalOption.DeleteRow);
                }
            }
            """;
        var snapshot = UpgradeRun
            .Snapshot(TestApp.Empty().WithFile("App/Usings.cs", Usings).WithFile(Path, code))
            .WithAnalysis(V8Code.Analysis, _v8.Value);

        var run = await UpgradeRun.Of(snapshot, new AsyncSuffixApis(), new RemovedArguments());

        Assert.Contains(
            "await LayoutEvaluator.RemoveHiddenData(state, evaluateRemoveWhenHidden: false);",
            run.Text(Path),
            StringComparison.Ordinal
        );
        Assert.DoesNotContain(
            run.Step("csharp.asyncSuffixApis").Findings,
            finding => finding.Kind == FindingKind.Manual
        );
        Assert.Empty(Found(run, FindingKind.Manual));
        Assert.Empty(V9Errors(run));

        // A resumed upgrade on the upgraded code runs without semantics and finds nothing left to do.
        var rerun = await UpgradeRun.Of(run.Result.Given(V8Code.Analysis, null), new RemovedArguments());
        Assert.Empty(rerun.Step(Id).Findings);
    }
}
