using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Microsoft.CodeAnalysis;

namespace Studioctl.Tests.Upgrade.v8Tov9;

/// <summary>
/// Covers removing the RowRemovalOption argument v9 dropped. Semantic cases run after the Async suffix step, as the
/// upgrade does, and then compile against a v9 stub.
/// </summary>
public sealed class RowRemovalOptionMigrationTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public RowRemovalOptionMigrationTests()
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
                """
        )
    );

    private CSharpSourceScanner SemanticScanner() => SemanticScannerFactory.CreateScanner(AppFolder, _v8Stub.Value);

    private CSharpSourceScanner SyntaxScanner() => new(AppFolder);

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

        new AsyncSuffixApiMigration(scanner).Migrate();
        var result = new RowRemovalOptionMigration(scanner).Migrate();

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
        // DeleteRow does what v9 does
        Assert.Equal(5, result.Warnings.Count(w => w.Contains("HiddenData.cs:", StringComparison.Ordinal)));
        // SetToNull kept the rows, so the indexes after them change
        Assert.Equal(2, result.Todos.Count);
        Assert.All(result.Todos, todo => Assert.Contains("lower index", todo));
        Assert.Contains(result.Todos, todo => todo.Contains("HiddenData.cs:9: removed RowRemovalOption.SetToNull"));
        Assert.Contains(result.Todos, todo => todo.Contains("HiddenData.cs:17: removed RowRemovalOption.SetToNull"));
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

        var result = new RowRemovalOptionMigration(SemanticScanner()).Migrate();

        var migrated = File.ReadAllText(file);
        Assert.Contains("LayoutEvaluator.RemoveHiddenDataAsync(state, true);", migrated);
        // The value is not known, so it may have kept the rows
        Assert.Contains(
            result.Todos,
            todo => todo.Contains("HiddenData.cs:7: removed option") && todo.Contains("lower index")
        );
        Assert.Contains(
            result.Todos,
            todo => todo.Contains("HiddenData.cs:6") && todo.Contains("RowRemovalOption was removed in v9")
        );
        Assert.Equal(2, result.Todos.Count);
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

        var result = new RowRemovalOptionMigration(SemanticScanner()).Migrate();

        Assert.Equal(source, File.ReadAllText(file));
        Assert.Empty(result.Warnings);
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

        var result = new RowRemovalOptionMigration(SyntaxScanner()).Migrate();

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

        var result = new RowRemovalOptionMigration(SemanticScanner()).Migrate();

        Assert.Equal(source, File.ReadAllText(file));
        var todo = Assert.Single(result.Todos);
        Assert.Contains("HiddenData.cs:5: GetCleanAccessor() kept hidden rows as null in v8", todo);
        Assert.Contains("ToOriginalField", todo);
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

        var result = new RowRemovalOptionMigration(SemanticScanner()).Migrate();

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
                }
            }
            """
        );

        new RowRemovalOptionMigration(SemanticScanner()).Migrate();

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

        var asyncResult = new AsyncSuffixApiMigration(scanner).Migrate();
        var result = new RowRemovalOptionMigration(scanner).Migrate();

        var migrated = File.ReadAllText(file);
        Assert.Contains("await LayoutEvaluator.RemoveHiddenData(state, evaluateRemoveWhenHidden: false);", migrated);
        Assert.Empty(asyncResult.Todos);
        Assert.Empty(result.Todos);
        Assert.Empty(SemanticScannerFactory.CompileErrors(AppFolder, _v9Stub.Value));
    }

    [Fact]
    public void Rerun_FindsNothingLeftToDo()
    {
        _app.Write("logic/HiddenData.cs", HiddenDataSource);
        var scanner = SemanticScanner();
        new AsyncSuffixApiMigration(scanner).Migrate();
        new RowRemovalOptionMigration(scanner).Migrate();

        var rerun = new RowRemovalOptionMigration(SyntaxScanner()).Migrate();

        Assert.Empty(rerun.Messages);
    }
}
