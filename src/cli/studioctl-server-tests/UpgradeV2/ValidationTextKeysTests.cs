using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.UpgradeV2;

public sealed class ValidationTextKeysTests
{
    private const string Id = "app.validationDescriptionTextKeys";
    private const string Path = "App/logic/Validator.cs";
    private const string Texts = "App/config/texts/resource.nb.json";

    private const string NbTexts = """
        {
          "language": "nb",
          "resources": [
            { "id": "my.error", "value": "Noe er galt" },
            { "id": "date_picker.min_date_exeeded", "value": "For tidlig" }
          ]
        }
        """;

    private static readonly Lazy<CSharpProject> _v8 = new(() =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                """
                using System;
                using System.Collections.Generic;
                using System.Linq.Expressions;
                using Altinn.App.Core.Models.Validation;

                namespace Altinn.App.Core.Models.Validation
                {
                    public enum ValidationIssueSeverity { Error = 1, Warning = 2 }

                    public class ValidationIssue
                    {
                        public string? Field { get; set; }
                        public string? Description { get; set; }
                        public string? CustomTextKey { get; set; }
                    }
                }

                namespace Altinn.App.Core.Features.Validation
                {
                    public abstract class GenericFormDataValidator<TModel>
                    {
                        protected GenericFormDataValidator(string dataType) { }

                        protected void CreateValidationIssue<T>(
                            Expression<Func<TModel, T>> selector,
                            string textKey,
                            ValidationIssueSeverity severity = ValidationIssueSeverity.Error,
                            string? description = null,
                            string? code = null,
                            Dictionary<string, string>? customTextParameters = null
                        ) { }
                    }
                }
                """
            )
        )
    );

    private static Task<UpgradeRun> Run(TestApp app, bool compiled, params IMigration[] before)
    {
        var snapshot = UpgradeRun.Snapshot(app);
        return UpgradeRun.Of(
            compiled ? snapshot.Given(V8Project.Value, _v8.Value) : snapshot,
            [.. before, new ValidationTextKeys()]
        );
    }

    private static Task<UpgradeRun> Run(string code, bool compiled = true) =>
        Run(TestApp.Empty().WithFile(Texts, NbTexts).WithFile(Path, code), compiled);

    // A validator with a call of CreateValidationIssue in it.
    private static string Validator(string calls) =>
        $$"""
            using Altinn.App.Core.Features.Validation;
            using Altinn.App.Core.Models.Validation;

            public class Model
            {
                public string? Name { get; set; }
            }

            public class Validator : GenericFormDataValidator<Model>
            {
                public Validator() : base("model") { }

                public void Run(string key)
                {
            {{calls}}
                }
            }
            """;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MovesATextKeyInAnInitializerToCustomTextKey(bool compiled)
    {
        var run = await Run(
            """
            using Altinn.App.Core.Models.Validation;

            public class Validator
            {
                public ValidationIssue Run() => new ValidationIssue { Description = "my.error", Field = "a" };
            }
            """,
            compiled
        );

        Assert.Contains(
            "new ValidationIssue { CustomTextKey = \"my.error\", Field = \"a\" }",
            run.Text(Path),
            StringComparison.Ordinal
        );
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("csharp.rewrite.moveValidationTextKey", finding.Code);
        Assert.Equal(FindingKind.Changed, finding.Kind);
        Assert.Equal(new Evidence(AppPath(Path), 5, "Description"), Assert.Single(finding.Evidence));
        Assert.Equal(compiled, !finding.Message.Contains("did not confirm", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MovesATextKeyInATargetTypedInitializerOnlyWithTheProject()
    {
        const string code = """
            using Altinn.App.Core.Models.Validation;

            public class Validator
            {
                public ValidationIssue Run() => new() { Description = "my.error" };
            }
            """;

        var compiled = await Run(code, compiled: true);
        var syntax = await Run(code, compiled: false);

        Assert.Contains("new() { CustomTextKey = \"my.error\" }", compiled.Text(Path), StringComparison.Ordinal);
        Assert.Equal(code, syntax.Text(Path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MovesAKeyTheUpgradeRenamedToTheKeyTheTextHasNow(bool compiled)
    {
        var app = TestApp
            .Empty()
            .WithFile(Texts, NbTexts)
            .WithFile(
                Path,
                """
                using Altinn.App.Core.Models.Validation;

                public class Validator
                {
                    public ValidationIssue Run() => new ValidationIssue { Description = "date_picker.min_date_exeeded" };
                }
                """
            );

        var run = await Run(app, compiled, new TextResourceKeys());

        Assert.Contains("\"date_picker.min_date_exceeded\"", run.Text(Texts), StringComparison.Ordinal);
        Assert.Contains(
            "new ValidationIssue { CustomTextKey = \"date_picker.min_date_exceeded\" }",
            run.Text(Path),
            StringComparison.Ordinal
        );
        Assert.Contains(
            "'date_picker.min_date_exceeded'",
            Assert.Single(run.Step(Id).Findings).Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task WithoutTheRenamingOfTextKeysAKeyThatIsStillThereMovesAsItIs()
    {
        var run = await Run(
            """
            using Altinn.App.Core.Models.Validation;

            public class Validator
            {
                public ValidationIssue Run() => new ValidationIssue { Description = "date_picker.min_date_exeeded" };
            }
            """
        );

        Assert.Contains("CustomTextKey = \"date_picker.min_date_exeeded\"", run.Text(Path), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARenamedKeyMovesWhenTheAppHasATextByTheNewKeyOnly()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Texts,
                """{ "resources": [ { "id": "validation_errors.file_too_large", "value": "For stor" } ] }"""
            )
            .WithFile(
                Path,
                """
                using Altinn.App.Core.Models.Validation;

                public class Validator
                {
                    public ValidationIssue Run() => new ValidationIssue { Description = "DataElementTooLarge" };
                }
                """
            );

        var run = await Run(app, compiled: true);

        Assert.Contains(
            "CustomTextKey = \"validation_errors.file_too_large\"",
            run.Text(Path),
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesAssignmentsConstantsValuesAtRunTimeAndTexts(bool compiled)
    {
        const string code = """
            using Altinn.App.Core.Models.Validation;

            public class Validator
            {
                private const string Key = "my.error";

                public ValidationIssue A()
                {
                    var issue = new ValidationIssue();
                    issue.Description = "my.error";
                    return issue;
                }

                public ValidationIssue B() => new ValidationIssue { Description = Key };
                public ValidationIssue C(string field) => new ValidationIssue { Description = $"{field} is wrong" };
                public ValidationIssue D() => new ValidationIssue { Description = "Something is wrong" };
            }
            """;

        var run = await Run(code, compiled);

        Assert.Equal(code, run.Text(Path));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Theory]
    [InlineData("\"my.error\"", true)]
    [InlineData("\"Something is wrong\"", true)]
    [InlineData("\"my.error\"", false)]
    public async Task WarnsWhenCustomTextKeyIsSetToo(string description, bool compiled)
    {
        var code = $$"""
            using Altinn.App.Core.Models.Validation;

            public class Validator
            {
                public ValidationIssue Run() =>
                    new ValidationIssue { Description = {{description}}, CustomTextKey = "other.error" };
            }
            """;

        var run = await Run(code, compiled);

        Assert.Equal(code, run.Text(Path));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("csharp.rewrite.reviewValidationDescription", finding.Code);
        Assert.Equal(FindingKind.Warning, finding.Kind);
        Assert.Equal(6, finding.Evidence[0].Line);
    }

    [Theory]
    [InlineData(
        "new ValidationIssue { Description = \"my.error\", CustomTextKey = \"my.error\" }",
        "new ValidationIssue { CustomTextKey = \"my.error\" }"
    )]
    [InlineData(
        "new ValidationIssue { CustomTextKey = \"my.error\", Description = \"my.error\" }",
        "new ValidationIssue { CustomTextKey = \"my.error\" }"
    )]
    [InlineData(
        "new ValidationIssue { Field = \"a\", Description = key, CustomTextKey = key }",
        "new ValidationIssue { Field = \"a\", CustomTextKey = key }"
    )]
    public async Task RemovesADescriptionThatIsTheSameAsCustomTextKey(string before, string after)
    {
        foreach (var compiled in new[] { true, false })
        {
            var run = await Run(
                $$"""
                using Altinn.App.Core.Models.Validation;

                public class Validator
                {
                    public ValidationIssue Run(string key) => {{before}};
                }
                """,
                compiled
            );

            Assert.Contains(after, run.Text(Path), StringComparison.Ordinal);
            var finding = Assert.Single(run.Step(Id).Findings);
            Assert.Equal("csharp.rewrite.removeValidationDescription", finding.Code);
            Assert.Equal(5, finding.Evidence[0].Line);
        }
    }

    [Fact]
    public async Task RemovesADescriptionOnALineOfItsOwn()
    {
        var run = await Run(
            """
            using Altinn.App.Core.Models.Validation;

            public class Validator
            {
                public ValidationIssue Run() =>
                    new ValidationIssue
                    {
                        Field = "a",
                        Description = "my.error",
                        CustomTextKey = "my.error",
                    };
            }
            """
        );

        Assert.Contains(
            """
                    new ValidationIssue
                    {
                        Field = "a",
                        CustomTextKey = "my.error",
                    };
            """,
            run.Text(Path),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task WithTheProjectTheAppsOwnTypesAreLeft()
    {
        const string code = """
            public class MyIssue
            {
                public string? Description { get; set; }
                public string? CustomTextKey { get; set; }
            }

            public class ValidationIssueWithSource
            {
                public string? Description { get; set; }
            }

            public class Validator
            {
                public object A() => new MyIssue { Description = "my.error" };
                public object B() => new MyIssue { Description = "my.error", CustomTextKey = "my.error" };
                public object C() => new ValidationIssueWithSource { Description = "my.error" };
            }
            """;

        var run = await Run(code);

        Assert.Equal(code, run.Text(Path));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task ATextFileThatCannotBeReadBlocksIt()
    {
        var app = TestApp
            .Empty()
            .WithFile(Texts, NbTexts)
            .WithFile("App/config/texts/resource.en.json", """{"resources":[{"id":"my.error"}""")
            .WithFile(
                Path,
                """
                using Altinn.App.Core.Models.Validation;

                public class Validator
                {
                    public ValidationIssue Run() => new ValidationIssue { Description = "my.error" };
                }
                """
            );

        var run = await Run(app, compiled: true);

        Assert.Equal(StepStatus.Blocked, run.Step(Id).Status);
        Assert.Contains("Description = \"my.error\"", run.Text(Path), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        "CreateValidationIssue(m => m.Name, \"my.key\", description: \"my.key\");",
        "CreateValidationIssue(m => m.Name, \"my.key\");"
    )]
    [InlineData(
        "CreateValidationIssue(m => m.Name, key, ValidationIssueSeverity.Warning, key);",
        "CreateValidationIssue(m => m.Name, key, ValidationIssueSeverity.Warning);"
    )]
    [InlineData(
        "CreateValidationIssue(m => m.Name, \"my.key\", ValidationIssueSeverity.Error, \"my.key\", \"C1\");",
        "CreateValidationIssue(m => m.Name, \"my.key\", ValidationIssueSeverity.Error, code: \"C1\");"
    )]
    [InlineData(
        "CreateValidationIssue(description: key, textKey: key, selector: m => m.Name);",
        "CreateValidationIssue(textKey: key, selector: m => m.Name);"
    )]
    public async Task RemovesADescriptionArgumentThatIsTheSameAsTextKey(string before, string after)
    {
        foreach (var compiled in new[] { true, false })
        {
            var run = await Run(Validator("        " + before), compiled);

            Assert.Contains(after, run.Text(Path), StringComparison.Ordinal);
            var finding = Assert.Single(run.Step(Id).Findings);
            Assert.Equal("csharp.rewrite.removeDescriptionArgument", finding.Code);
            Assert.Equal(FindingKind.Changed, finding.Kind);
            Assert.Equal(15, finding.Evidence[0].Line);
        }
    }

    [Fact]
    public async Task RemovesADescriptionArgumentOnALineOfItsOwn()
    {
        var run = await Run(
            Validator(
                """
                        CreateValidationIssue(
                            m => m.Name,
                            "my.key",
                            ValidationIssueSeverity.Error,
                            "my.key"
                        );
                """
            )
        );

        Assert.Contains(
            """
                    CreateValidationIssue(
                        m => m.Name,
                        "my.key",
                        ValidationIssueSeverity.Error
                    );
            """,
            run.Text(Path),
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WarnsWhenTheDescriptionArgumentIsNotTextKey(bool compiled)
    {
        const string call = "CreateValidationIssue(m => m.Name, \"my.key\", description: \"Name is required\");";

        var run = await Run(Validator("        " + call), compiled);

        Assert.Contains(call, run.Text(Path), StringComparison.Ordinal);
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("csharp.rewrite.reviewDescriptionArgument", finding.Code);
        Assert.Equal(FindingKind.Warning, finding.Kind);
        Assert.Equal(15, finding.Evidence[0].Line);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesCallsWithoutADescription(bool compiled)
    {
        var code = Validator(
            """
                    CreateValidationIssue(m => m.Name, "my.key");
                    CreateValidationIssue(m => m.Name, "my.key", description: null);
            """
        );

        var run = await Run(code, compiled);

        Assert.Equal(code, run.Text(Path));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesTheAppsOwnCreateValidationIssue(bool compiled)
    {
        const string helper = """
            public class Helper
            {
                public void CreateValidationIssue(string selector, string textKey, string? description = null) { }

                public void Run() => CreateValidationIssue("a", "my.key", "my.key");
            }
            """;

        var run = await Run(TestApp.Empty().WithFile(Path, helper), compiled);

        Assert.Equal(helper, run.Text(Path));
        Assert.Empty(run.Step(Id).Findings);
    }

    private static Altinn.Studio.Common.Domain.App.AppPath AppPath(string path) =>
        Altinn.Studio.Common.Domain.App.AppPath.Parse(path);
}
