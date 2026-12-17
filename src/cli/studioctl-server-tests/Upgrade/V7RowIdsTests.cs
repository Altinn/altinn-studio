using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V7ToV8;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.Upgrade;

public sealed class V7RowIdsTests
{
    private const string Path = "App/nested/Models/Form.cs";
    private static readonly Lazy<CSharpProject> _project = new(() => TestProject.Referencing());

    private static Task<UpgradeRun> Run(string code, bool compiled) =>
        UpgradeRun.Of(
            UpgradeRun
                .Snapshot(
                    TestApp
                        .Empty()
                        .WithFile(Path, code)
                        .WithFile(
                            "App/Logic.cs",
                            code.Replace("Form", "Other", StringComparison.Ordinal)
                                .Replace("Row", "Item", StringComparison.Ordinal)
                        )
                )
                .WithAnalysis(V7Code.Analysis, compiled ? _project.Value : null),
            new V7RowIds()
        );

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddsTheSerializedIdOnlyToRowsInTheSameModelFile(bool compiled)
    {
        var run = await Run(
            """
            using System;
            using System.Collections.Generic;
            using System.Text.Json.Serialization;
            using System.Xml.Serialization;
            class Form { public List<Row> Rows { get; set; } }
            class Row { public string Name { get; set; } }
            """,
            compiled
        );
        var text = run.Text(Path);
        Assert.Contains("[XmlAttribute(\"altinnRowId\")]", text);
        Assert.Contains("[JsonPropertyName(\"altinnRowId\")]", text);
        Assert.Contains("JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)", text);
        Assert.Contains("public Guid AltinnRowId { get; set; }", text);
        Assert.Contains("public bool ShouldSerializeAltinnRowId()", text);
        Assert.Contains("return AltinnRowId != default;", text);
        Assert.DoesNotContain("AltinnRowId", run.Text("App/Logic.cs"));
        Assert.Equal("csharp.rowId", Assert.Single(run.Findings).Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HandlesQualifiedNamesAndMissingImports(bool compiled)
    {
        var run = await Run(
            """
            using Guid = System.String;
            namespace Model;
            class Form { public global::System.Collections.Generic.List<Model.Row>? Rows { get; set; } }
            class Row { public bool ShouldSerializeAltinnRowId() => true; }
            """,
            compiled
        );
        // The alias gives Guid another meaning, so only System.Guid is written from global::.
        Assert.Contains("public global::System.Guid AltinnRowId", run.Text(Path));
        Assert.StartsWith(
            "using Guid = System.String;\nusing System.Text.Json.Serialization;\nusing System.Xml.Serialization;\n",
            run.Text(Path),
            StringComparison.Ordinal
        );
        Assert.Contains("[XmlAttribute(\"altinnRowId\")]", run.Text(Path));
        Assert.Contains("[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]", run.Text(Path));
        Assert.Equal(2, run.Text(Path).Split("ShouldSerializeAltinnRowId").Length);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesAnExistingIdAndAnAppsOwnList(bool compiled)
    {
        const string own = "class List<T> {} class Form { List<Row> Rows { get; set; } } class Row {}";
        const string done =
            "using System.Collections.Generic; class Form { List<Row> Rows { get; set; } } class Row { public string AltinnRowId { get; set; } }";
        Assert.Equal(own, (await Run(own, compiled)).Text(Path));
        Assert.Empty((await Run(done, compiled)).Findings);
    }
}
