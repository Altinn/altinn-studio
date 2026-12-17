using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

public sealed class AllowedContributorsTests
{
    private const string Id = "app.allowedContributors";

    private static Task<UpgradeRun> Run(string metadata) =>
        UpgradeRun.Of(TestApp.Empty().WithFile(AppPaths.Metadata, metadata), new AllowedContributors());

    [Fact]
    public async Task RenamesTheListOnEveryDataTypeAndLeavesEverythingElseAsWritten()
    {
        var run = await Run(
            """
            {
              "id": "ttd/app",
              "title": { "nb": "Mentions \"allowedContributers\": in a value" },
              "dataTypes": [
                { "id": "signatures", "allowedContributers": ["app:owned"] },
                {
                  "id": "receipt",
                  "allowedContributers"  : [ "org:ttd" ]
                },
                { "id": "model" }
              ],
              "custom": { "allowedContributers": [] }
            }
            """
        );

        Assert.Equal(
            """
            {
              "id": "ttd/app",
              "title": { "nb": "Mentions \"allowedContributers\": in a value" },
              "dataTypes": [
                { "id": "signatures", "allowedContributors": ["app:owned"] },
                {
                  "id": "receipt",
                  "allowedContributors"  : [ "org:ttd" ]
                },
                { "id": "model" }
              ],
              "custom": { "allowedContributers": [] }
            }
            """,
            run.Text(AppPaths.Metadata)
        );
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal([AppPath.Parse(AppPaths.Metadata)], step.ChangedFiles);
        Assert.All(
            step.Findings,
            finding => Assert.Equal(("metadata.renamedContributors", FindingKind.Changed), (finding.Code, finding.Kind))
        );
        Assert.Equal(
            [
                new Evidence(AppPath.Parse(AppPaths.Metadata), 5, "signatures"),
                new Evidence(AppPath.Parse(AppPaths.Metadata), 6, "receipt"),
            ],
            step.Findings.SelectMany(finding => finding.Evidence)
        );
    }

    [Fact]
    public async Task KeepsAListThatSpansLinesAsItIsWritten()
    {
        var run = await Run(
            """
            {
              "dataTypes": [
                {
                  "id": "signatures",
                  "allowedContributers": [
                    "app:owned"
                  ],
                  "taskIds": ["Task_1"]
                }
              ]
            }
            """
        );

        Assert.Equal(
            """
            {
              "dataTypes": [
                {
                  "id": "signatures",
                  "allowedContributors": [
                    "app:owned"
                  ],
                  "taskIds": ["Task_1"]
                }
              ]
            }
            """,
            run.Text(AppPaths.Metadata)
        );
    }

    [Theory]
    [InlineData("AllowedContributers")]
    [InlineData("allowed\\u0043ontributers")]
    public async Task ReadsTheNameAsTheAppDoes(string name)
    {
        var run = await Run($$"""{"dataTypes":[{"id":"a","{{name}}":["app:owned"],"taskIds":["A"]}]}""");

        Assert.Equal(
            """{"dataTypes":[{"id":"a","allowedContributors":["app:owned"],"taskIds":["A"]}]}""",
            run.Text(AppPaths.Metadata)
        );
        Assert.Equal("metadata.renamedContributors", Assert.Single(run.Findings).Code);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    public async Task RenamesAnEmptyListAndRemovesOneWrittenAsNull(string list)
    {
        var run = await Run($$"""{"dataTypes":[{"id":"a","allowedContributers":{{list}}}]}""");

        Assert.Equal(
            list == "null"
                ? """{"dataTypes":[{"id":"a"}]}"""
                : """{"dataTypes":[{"id":"a","allowedContributors":[]}]}""",
            run.Text(AppPaths.Metadata)
        );
        Assert.Equal(
            list == "null" ? "metadata.emptyContributors" : "metadata.renamedContributors",
            Assert.Single(run.Findings).Code
        );
    }

    [Fact]
    public async Task RemovesTheMisspelledListWhenTheOtherListsTheSame()
    {
        var run = await Run(
            """{"dataTypes":[{"id":"a","allowedContributers":["org:ttd"],"allowedContributors":["org:ttd"]}]}"""
        );

        Assert.Equal("""{"dataTypes":[{"id":"a","allowedContributors":["org:ttd"]}]}""", run.Text(AppPaths.Metadata));
        Assert.Equal("metadata.redundantContributors", Assert.Single(run.Findings).Code);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    public async Task RemovesAnEmptyMisspelledListSinceTheAppReadsTheOther(string list)
    {
        var run = await Run(
            $$"""{"dataTypes":[{"id":"a","allowedContributers":{{list}},"allowedContributors":["org:ttd"]}]}"""
        );

        Assert.Equal("""{"dataTypes":[{"id":"a","allowedContributors":["org:ttd"]}]}""", run.Text(AppPaths.Metadata));
        Assert.Equal("metadata.emptyContributors", Assert.Single(run.Findings).Code);
    }

    [Theory]
    [InlineData("allowedContributors", "[\"second\"]")]
    [InlineData("AllowedContributors", "[\"second\"]")]
    [InlineData("allowedContributors", "[]")]
    public async Task WarnsAndKeepsBothListsWhenTheyDiffer(string property, string other)
    {
        var metadata = $$"""
            {
              "dataTypes": [
                { "id": "a", "allowedContributers": ["first"], "{{property}}": {{other}} },
                { "id": "b", "allowedContributers": ["app:owned"] }
              ]
            }
            """;

        var run = await Run(metadata);

        Assert.Equal(
            metadata.Replace(
                "\"b\", \"allowedContributers\"",
                "\"b\", \"allowedContributors\"",
                StringComparison.Ordinal
            ),
            run.Text(AppPaths.Metadata)
        );
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        var conflict = Assert.Single(step.Findings, finding => finding.Kind == FindingKind.Warning);
        Assert.Equal("metadata.conflictingContributors", conflict.Code);
        Assert.Equal([new Evidence(AppPath.Parse(AppPaths.Metadata), 3, "a")], conflict.Evidence);
    }

    [Theory]
    [InlineData("""{"id":"a","allowedContributers":["x"],"ALLOWEDCONTRIBUTERS":["y"]}""")]
    [InlineData("""{"id":"a","allowedContributers":"app:owned"}""")]
    [InlineData("""{"id":"a","allowedContributers":["x"],"allowedContributors":5}""")]
    public async Task LeavesADataTypeThatDoesNotParseAsItIs(string dataType)
    {
        var metadata = $$"""{"dataTypes":[{{dataType}},{"id":"b","allowedContributers":["x"]}]}""";

        var run = await Run(metadata);

        Assert.Equal(
            metadata.Replace(
                """{"id":"b","allowedContributers""",
                """{"id":"b","allowedContributors""",
                StringComparison.Ordinal
            ),
            run.Text(AppPaths.Metadata)
        );
        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
        Assert.Equal(["b"], run.Findings.SelectMany(finding => finding.Evidence).Select(at => at.Symbol));
    }

    [Fact]
    public async Task HasNothingToSayAboutAnAppWithoutTheMisspelling()
    {
        const string metadata = """{ "dataTypes": [{ "id": "a", "allowedContributors": ["app:owned"] }] }""";

        var run = await Run(metadata);

        Assert.Equal(metadata, run.Text(AppPaths.Metadata));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Empty(step.Findings);
        Assert.Equal("No data type has allowedContributers", step.CleanMessage);
    }

    [Fact]
    public async Task KeepsTheByteOrderMark()
    {
        byte[] bom = [0xEF, 0xBB, 0xBF];
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Metadata, [.. bom, .. """{"dataTypes":[{"id":"a","allowedContributers":[]}]}"""u8]);

        var run = await UpgradeRun.Of(app, new AllowedContributors());

        var after = run.Result.Find(AppPath.Parse(AppPaths.Metadata))?.Content.Bytes.ToArray() ?? [];
        Assert.Equal(bom, after[..3]);
        Assert.Equal("""{"dataTypes":[{"id":"a","allowedContributors":[]}]}""", run.Text(AppPaths.Metadata));
    }
}
