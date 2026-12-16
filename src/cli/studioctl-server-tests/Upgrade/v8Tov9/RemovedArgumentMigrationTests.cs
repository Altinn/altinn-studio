using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Microsoft.CodeAnalysis;

namespace Studioctl.Tests.Upgrade.v8Tov9;

/// <summary>
/// Covers removing the RowRemovalOption and IValidationService language arguments v9 dropped. Semantic cases run after the Async suffix step, as the
/// upgrade does, and then compile against a v9 stub.
/// </summary>
public sealed class RemovedArgumentMigrationTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public RemovedArgumentMigrationTests()
    {
        _app.Write(
            "GlobalUsings.cs",
            """
            global using System;
            global using System.Threading.Tasks;
            """
        );
    }

    public void Dispose() => _app.Dispose();

    private string AppFolder => Path.Combine(_app.Root, "App");

    private const string CommonStubSource = """
        namespace Altinn.App.Core.Internal.Expressions
        {
            public sealed class LayoutEvaluatorState { }
        }
        """;

    private static readonly Lazy<MetadataReference> _v8Stub = new(static () =>
        SemanticScannerFactory.EmitStubAssembly(
            "Altinn.App.Core",
            CommonStubSource
                + """

                namespace Altinn.App.Core.Helpers
                {
                    public enum RowRemovalOption { DeleteRow, SetToNull, Ignore }
                }

                namespace Altinn.App.Core.Internal.Expressions
                {
                    public static class LayoutEvaluator
                    {
                        public static void RemoveHiddenData(LayoutEvaluatorState state, Altinn.App.Core.Helpers.RowRemovalOption rowRemovalOption) { }
                        public static System.Threading.Tasks.Task RemoveHiddenDataAsync(
                            LayoutEvaluatorState state, Altinn.App.Core.Helpers.RowRemovalOption rowRemovalOption) => null!;
                        public static System.Threading.Tasks.Task RemoveHiddenDataAsync(
                            LayoutEvaluatorState state, Altinn.App.Core.Helpers.RowRemovalOption rowRemovalOption, bool evaluateRemoveWhenHidden) => null!;
                    }
                }

                namespace Altinn.App.Core.Features
                {
                    public interface IInstanceDataAccessor
                    {
                        IInstanceDataAccessor GetCleanAccessor(
                            Altinn.App.Core.Helpers.RowRemovalOption rowRemovalOption = Altinn.App.Core.Helpers.RowRemovalOption.SetToNull);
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
    );

    /// <summary>The same surface as v9 ships it: no RowRemovalOption.</summary>
    private static readonly Lazy<MetadataReference> _v9Stub = new(static () =>
        SemanticScannerFactory.EmitStubAssembly(
            "Altinn.App.Core",
            CommonStubSource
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
    );

    private CSharpSourceScanner SemanticScanner() => SemanticScannerFactory.CreateScanner(AppFolder, _v8Stub.Value);

    private CSharpSourceScanner SyntaxScanner() => new(AppFolder);

    private static MigrationResult Migrate(CSharpSourceScanner scanner) =>
        scanner.RunAndApply(source => new RemovedArgumentMigration(source).Migrate());

    private static MigrationResult MigrateAsyncSuffix(CSharpSourceScanner scanner) =>
        scanner.RunAndApply(source => new AsyncSuffixApiMigration(source).Migrate());

    private const string HiddenDataSource = """
        using Altinn.App.Core.Features;
        using Altinn.App.Core.Helpers;
        using Altinn.App.Core.Internal.Expressions;

        public class HiddenData
        {
            public async Task Clean(LayoutEvaluatorState state, IInstanceDataAccessor accessor, IFormDataWrapper wrapper)
            {
                await LayoutEvaluator.RemoveHiddenDataAsync(state, RowRemovalOption.SetToNull);
                await LayoutEvaluator.RemoveHiddenDataAsync(state, RowRemovalOption.DeleteRow, evaluateRemoveWhenHidden: true);
                await LayoutEvaluator.RemoveHiddenDataAsync(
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
        """;

    [Fact]
    public void WithSemantics_OptionArgumentsRemoved_CompilesAgainstV9()
    {
        var file = _app.Write("logic/HiddenData.cs", HiddenDataSource);
        var scanner = SemanticScanner();

        MigrateAsyncSuffix(scanner);
        var result = Migrate(scanner);

        var migrated = File.ReadAllText(file).ReplaceLineEndings("\n");
        Assert.Contains("await LayoutEvaluator.RemoveHiddenData(state, evaluateRemoveWhenHidden: false);", migrated);
        Assert.Contains("await LayoutEvaluator.RemoveHiddenData(state, evaluateRemoveWhenHidden: true);", migrated);
        // A one-argument-per-line call keeps that shape.
        Assert.Contains(
            """
                    await LayoutEvaluator.RemoveHiddenData(
                        state,
                        false
                    );
            """,
            migrated
        );
        Assert.Contains("var clean = accessor.GetCleanAccessor();", migrated);
        Assert.Contains("var named = accessor.GetCleanAccessor();", migrated);
        Assert.Contains("wrapper.RemoveField(\"group[0]\");", migrated);
        Assert.Contains(
            """
                    wrapper.RemoveField(
                        "group[1]"
                    );
            """,
            migrated
        );
        Assert.DoesNotContain("RowRemovalOption.", migrated);
        Assert.Empty(result.Todos);
        // DeleteRow does what v9 does
        Assert.Equal(
            5,
            result.Warnings.Count(w =>
                w.Contains("HiddenData.cs:", StringComparison.Ordinal)
                && !w.Contains("lower index", StringComparison.Ordinal)
            )
        );
        // SetToNull kept the rows, so the indexes after them change
        var rowsKept = result.Warnings.Where(w => w.Contains("lower index", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, rowsKept.Count);
        Assert.Contains(rowsKept, w => w.Contains("HiddenData.cs:9: removed RowRemovalOption.SetToNull"));
        Assert.Contains(rowsKept, w => w.Contains("HiddenData.cs:17: removed RowRemovalOption.SetToNull"));
        Assert.Empty(SemanticScannerFactory.CompileErrors(AppFolder, _v9Stub.Value));
    }

    [Fact]
    public void WithSemantics_VariableArgumentRemoved_DeclarationReported()
    {
        var file = _app.Write(
            "logic/HiddenData.cs",
            """
            using Altinn.App.Core.Helpers;
            using Altinn.App.Core.Internal.Expressions;

            public class HiddenData
            {
                public Task Clean(LayoutEvaluatorState state, RowRemovalOption option) =>
                    LayoutEvaluator.RemoveHiddenDataAsync(state, option, true);
            }
            """
        );

        var result = Migrate(SemanticScanner());

        var migrated = File.ReadAllText(file);
        Assert.Contains("LayoutEvaluator.RemoveHiddenDataAsync(state, true);", migrated);
        // The value is not known, so it may have kept the rows
        Assert.Contains(
            result.Warnings,
            warning => warning.Contains("HiddenData.cs:7: removed option") && warning.Contains("lower index")
        );
        var todo = Assert.Single(result.Todos);
        Assert.Contains("HiddenData.cs:6", todo);
        Assert.Contains("RowRemovalOption was removed in v9", todo);
    }

    [Fact]
    public void WithSemantics_AppOwnTypeOfTheSameNameKept()
    {
        const string source = """
            namespace MyApp
            {
                public enum RowRemovalOption { Keep }

                public class Rows
                {
                    public void RemoveField(string path, RowRemovalOption option) { }

                    public void Run() => RemoveField("a", RowRemovalOption.Keep);
                }
            }
            """;
        var file = _app.Write("logic/Rows.cs", source);

        var result = Migrate(SemanticScanner());

        Assert.Equal(source, File.ReadAllText(file));
        Assert.Empty(result.Findings);
    }

    [Fact]
    public void WithoutSemantics_NothingRewritten_CallsReported()
    {
        const string source = """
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
        var file = _app.Write("logic/HiddenData.cs", source);

        var result = Migrate(SyntaxScanner());

        // An app method or enum of the same name can't be told from the SDK's
        Assert.Equal(source, File.ReadAllText(file));
        Assert.Equal(3, result.Todos.Count);
        Assert.Contains(result.Todos, todo => todo.Contains("HiddenData.cs:6") && todo.Contains("Remove the use"));
        Assert.Contains(
            result.Todos,
            todo =>
                todo.Contains("HiddenData.cs:8") && todo.Contains("if this calls the SDK, remove the RowRemovalOption")
        );
        Assert.Contains(result.Todos, todo => todo.Contains("HiddenData.cs:9") && todo.Contains("lower index"));
    }

    [Fact]
    public void WithSemantics_GetCleanAccessorWithoutArgument_Reported()
    {
        const string source = """
            using Altinn.App.Core.Features;

            public class HiddenData
            {
                public IInstanceDataAccessor Clean(IInstanceDataAccessor accessor) => accessor.GetCleanAccessor();
            }
            """;
        var file = _app.Write("logic/HiddenData.cs", source);

        var result = Migrate(SemanticScanner());

        Assert.Equal(source, File.ReadAllText(file));
        Assert.Empty(result.Todos);
        var warning = Assert.Single(result.Warnings, w => w.Contains("kept hidden rows as null in v8"));
        Assert.Contains("HiddenData.cs:5: GetCleanAccessor() kept hidden rows as null in v8", warning);
        Assert.Contains("ToOriginalField", warning);
    }

    [Fact]
    public void WithSemantics_AppMethodTakingTheSdkOption_ReportedNotRewritten()
    {
        const string source = """
            using Altinn.App.Core.Helpers;

            public class Rows
            {
                public void RemoveField(string path, RowRemovalOption option) { }

                public void Run() => RemoveField("a", RowRemovalOption.SetToNull);
            }
            """;
        var file = _app.Write("logic/Rows.cs", source);

        var result = Migrate(SemanticScanner());

        Assert.Equal(source, File.ReadAllText(file));
        Assert.Empty(result.Warnings);
        Assert.Equal(2, result.Todos.Count);
        Assert.All(result.Todos, todo => Assert.Contains("RowRemovalOption was removed in v9", todo));
    }

    [Fact]
    public void WithSemantics_CommentsAroundTheArgumentKept()
    {
        var file = _app.Write(
            "logic/HiddenData.cs",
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
                }
            }
            """
        );

        Migrate(SemanticScanner());

        var migrated = File.ReadAllText(file).ReplaceLineEndings("\n");
        Assert.Contains(
            """
                    wrapper.RemoveField(
                        "group[0]"
                        // Delete the row, so that the XSD validates
                    );
            """,
            migrated
        );
        Assert.Contains("wrapper.RemoveField(\"group[1]\" /* like the task end */);", migrated);
        Assert.Contains(
            """
                    wrapper.RemoveField(
                        "group[2]"
                        // rows are gone
                    );
            """,
            migrated
        );
        Assert.Contains("wrapper.RemoveField(\"group[3]\" /* hidden rows */);", migrated);
        Assert.Contains(
            """
                    wrapper.RemoveField(
                        "group[4]" // the last group
                    );
            """,
            migrated
        );
        Assert.Empty(SemanticScannerFactory.CompileErrors(AppFolder, _v9Stub.Value));
    }

    [Fact]
    public void SyncRemoveHiddenDataInAsyncMethod_AwaitedAndCompilesAgainstV9()
    {
        var file = _app.Write(
            "logic/HiddenData.cs",
            """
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
            """
        );
        var scanner = SemanticScanner();

        var asyncResult = MigrateAsyncSuffix(scanner);
        var result = Migrate(scanner);

        var migrated = File.ReadAllText(file);
        Assert.Contains("await LayoutEvaluator.RemoveHiddenData(state, evaluateRemoveWhenHidden: false);", migrated);
        Assert.Empty(asyncResult.Todos);
        Assert.Empty(result.Todos);
        Assert.Empty(SemanticScannerFactory.CompileErrors(AppFolder, _v9Stub.Value));
    }

    [Fact]
    public void WithSemantics_ArgumentFoundByTheParameterItBindsTo()
    {
        var file = _app.Write(
            "logic/HiddenData.cs",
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
            """
        );

        var result = Migrate(SemanticScanner());

        var migrated = File.ReadAllText(file);
        Assert.Contains("var clean = accessor.GetCleanAccessor();", migrated);
        Assert.Contains("wrapper.RemoveField(\"group[0]\");", migrated);
        Assert.Empty(result.Todos);
        // 0 and default are SetToNull, which kept the rows
        Assert.Collection(
            result.Warnings,
            warning =>
                Assert.StartsWith(
                    Path.Join("logic", "HiddenData.cs") + ":7: removed 0 from GetCleanAccessor - v9 deletes hidden",
                    warning
                ),
            warning =>
                Assert.StartsWith(
                    Path.Join("logic", "HiddenData.cs") + ":8: removed default from RemoveField - v9 deletes hidden",
                    warning
                )
        );
        Assert.Empty(SemanticScannerFactory.CompileErrors(AppFolder, _v9Stub.Value));
    }

    [Fact]
    public void WithSemantics_DynamicCall_ReportedNotRewritten()
    {
        const string source = """
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Helpers;

            public class HiddenData
            {
                public void Clean(dynamic accessor, IFormDataWrapper wrapper, dynamic option)
                {
                    var clean = accessor.GetCleanAccessor(RowRemovalOption.DeleteRow);
                    wrapper.RemoveField("group[0]", option);
                }
            }
            """;
        var file = _app.Write("logic/HiddenData.cs", source);

        var result = Migrate(SemanticScanner());

        Assert.Equal(source, File.ReadAllText(file));
        Assert.Empty(result.Warnings);
        Assert.Collection(
            result.Todos,
            todo =>
                Assert.StartsWith(
                    Path.Join("logic", "HiddenData.cs")
                        + ":8: accessor.GetCleanAccessor(RowRemovalOption.DeleteRow) - if this",
                    todo
                ),
            todo =>
                Assert.StartsWith(
                    Path.Join("logic", "HiddenData.cs") + ":9: wrapper.RemoveField(\"group[0]\", option) - if this",
                    todo
                )
        );
        Assert.All(
            result.Todos,
            todo => Assert.Contains("if this calls the SDK, remove the RowRemovalOption argument", todo)
        );
    }

    [Fact]
    public void WithSemantics_CallThatDoesNotBind_ReportedNotRewritten()
    {
        const string source = """
            using Altinn.App.Core.Helpers;

            public class HiddenData
            {
                public void Clean() => Missing.RemoveField("group[0]", RowRemovalOption.DeleteRow);
            }
            """;
        var file = _app.Write("logic/HiddenData.cs", source);
        // The upgrade compiles the app against v8 first, but a call the Async suffix step rewrote no longer binds
        var scanner = new CSharpSourceScanner(AppFolder, SemanticScannerFactory.Compile(AppFolder, _v8Stub.Value));

        var result = Migrate(scanner);

        Assert.Equal(source, File.ReadAllText(file));
        Assert.Empty(result.Warnings);
        var todo = Assert.Single(result.Todos);
        Assert.StartsWith(Path.Join("logic", "HiddenData.cs") + ":5: Missing.RemoveField(", todo);
        Assert.Contains("if this calls the SDK, remove the RowRemovalOption argument", todo);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SyncRemoveHiddenDataThatCannotBeAwaited_ReportedOnlyByTheAsyncSuffixStep(bool withSemantics)
    {
        const string source = """
            using Altinn.App.Core.Helpers;
            using Altinn.App.Core.Internal.Expressions;

            public class HiddenData
            {
                public void Clean(LayoutEvaluatorState state) =>
                    LayoutEvaluator.RemoveHiddenData(state, RowRemovalOption.SetToNull);
            }
            """;
        var file = _app.Write("logic/HiddenData.cs", source);
        var scanner = withSemantics ? SemanticScanner() : SyntaxScanner();

        var asyncResult = MigrateAsyncSuffix(scanner);
        var result = Migrate(scanner);

        Assert.Equal(source, File.ReadAllText(file));
        var todo = Assert.Single(asyncResult.Todos);
        Assert.StartsWith(
            Path.Join("logic", "HiddenData.cs") + ":7: the synchronous LayoutEvaluator.RemoveHiddenData",
            todo
        );
        Assert.Contains("lower index", todo);
        Assert.Empty(result.Findings);
    }

    private const string ValidationServiceImplementationSource = """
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

    [Fact]
    public void WithSemantics_ValidationServiceImplementationReported()
    {
        var file = _app.Write("logic/AppValidationService.cs", ValidationServiceImplementationSource);

        var result = Migrate(SemanticScanner());

        Assert.Equal(ValidationServiceImplementationSource, File.ReadAllText(file));
        Assert.Empty(result.Warnings);
        // The app's own interface of the same name is not the SDK's
        var todo = Assert.Single(result.Todos);
        Assert.StartsWith(
            Path.Join("logic", "AppValidationService.cs")
                + ":5: AppValidationService - v9 removed the language parameter",
            todo
        );
    }

    [Fact]
    public void WithoutSemantics_TypesListingAValidationServiceReported()
    {
        _app.Write("logic/AppValidationService.cs", ValidationServiceImplementationSource);

        var result = Migrate(SyntaxScanner());

        Assert.Collection(
            result.Todos,
            todo =>
                Assert.StartsWith(
                    Path.Join("logic", "AppValidationService.cs")
                        + ":5: AppValidationService : IValidationService, if it is the SDK's",
                    todo
                ),
            todo =>
                Assert.StartsWith(
                    Path.Join("logic", "AppValidationService.cs") + ":28: OwnValidation : IValidationService, if it",
                    todo
                )
        );
    }

    private const string ValidationSource = """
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

            // The app's own method of the same name keeps its language
            public Task ValidateInstanceAtTask(IInstanceDataAccessor a, string t, object? i, bool? o, string? language) =>
                Task.CompletedTask;

            public Task RunOwn(IInstanceDataAccessor accessor) => ValidateInstanceAtTask(accessor, "Task_1", null, null, "es");
        }
        """;

    [Fact]
    public void WithSemantics_LanguageArgumentOfValidationServiceRemoved_CompilesAgainstV9()
    {
        var file = _app.Write("logic/Validation.cs", ValidationSource);

        var result = Migrate(SemanticScanner());

        var migrated = File.ReadAllText(file).ReplaceLineEndings("\n");
        Assert.Contains("await validation.ValidateInstanceAtTask(accessor, \"Task_1\", null, null);", migrated);
        Assert.Contains(
            """
                    await validation.ValidateIncrementalFormData(
                        accessor,
                        "Task_1",
                        new object(),
                        ignoredValidators: null
                    );
            """,
            migrated
        );
        Assert.Contains("ValidateInstanceAtTask(accessor, \"Task_1\", null, null, \"es\");", migrated);
        Assert.Equal(2, result.Warnings.Count(w => w.Contains("Validation.cs:", StringComparison.Ordinal)));
        Assert.Contains(result.Warnings, w => w.Contains("Language of the data accessor"));
        Assert.Empty(result.Todos);
        Assert.Empty(SemanticScannerFactory.CompileErrors(AppFolder, _v9Stub.Value));
    }

    [Fact]
    public void WithoutSemantics_ValidationServiceCallsReported()
    {
        var file = _app.Write("logic/Validation.cs", ValidationSource);

        var result = Migrate(SyntaxScanner());

        Assert.Equal(ValidationSource, File.ReadAllText(file));
        // Every call with the v8 number of arguments, the app's own method included, since it can't be told apart
        Assert.Equal(3, result.Todos.Count);
        Assert.All(result.Todos, todo => Assert.Contains("remove the language argument", todo));
    }

    [Fact]
    public void Rerun_FindsNothingLeftToDo()
    {
        _app.Write("logic/HiddenData.cs", HiddenDataSource);
        var scanner = SemanticScanner();
        MigrateAsyncSuffix(scanner);
        Migrate(scanner);

        var rerun = Migrate(SyntaxScanner());

        Assert.Empty(rerun.Findings);
    }

    [Fact]
    public void WithSemantics_LegacyEncodedCallWithNonAsciiLanguageExpression_DoesNotReportRemoval()
    {
        const string source = """
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Internal.Validation;

            public class ValidationCaller
            {
                private static string GetLanguage(string label) => label;

                public Task Run(IValidationService validation, IInstanceDataAccessor accessor) =>
                    validation.ValidateInstanceAtTask(accessor, "Task_1", null, null, GetLanguage("mål"));
            }
            """;
        var bytes = System.Text.Encoding.Latin1.GetBytes(source);
        var file = _app.WriteBytes("logic/Validation.cs", bytes);

        var result = Migrate(SemanticScanner());

        Assert.Equal(bytes, File.ReadAllBytes(file));
        Assert.DoesNotContain(
            result.Findings,
            f => f.Message.Contains("removed GetLanguage", StringComparison.Ordinal)
        );
        var manual = Assert.Single(result.Findings, f => f.RequiresManualWork);
        Assert.Equal("v9.csharp.encoding", manual.Code);
    }
}
