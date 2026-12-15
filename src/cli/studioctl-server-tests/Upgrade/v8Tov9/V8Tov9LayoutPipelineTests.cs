using System.Text;
using System.Text.Json.Nodes;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.ConditionalRenderingRules;
using Altinn.Studio.StudioctlServer.Studioctl;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class V8Tov9LayoutPipelineTests : IDisposable
{
    private const string LayoutPath = "ui/Task_1/layouts/Page1.json";
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task MissingUiSkipsAllLayoutTransforms()
    {
        var result = await CheckLayouts();
        Assert.Equal(MigrationStatus.Completed, result.Status);
        Assert.Contains(result.Findings, f => f.Code == "layouts.noUi");
        Assert.Empty(result.Edits);
    }

    [Fact]
    public async Task OneUntranslatableRuleGroupsItsTargetsAndKeepsTheMarkerCheckSeparate()
    {
        const string other = "ui/Task_1/layouts/Page2.json";
        const string config = "ui/Task_1/RuleConfiguration.json";
        _app.Write(LayoutPath, """{"data":{"layout":[{"id":"a","type":"Input"}]}}""");
        _app.Write(other, """{"data":{"layout":[{"id":"b","type":"Input"}]}}""");
        _app.Write(
            config,
            """
            {"data":{"conditionalRendering":{"legacy-rule":{
                "selectedFunction":"cannotConvert",
                "selectedFields":{"first":"a","missing":"missing","second":"b"}
            }}}}
            """
        );
        _app.Write(
            "ui/Task_1/RuleHandler.js",
            "var conditionalRuleHandlerObject = { cannotConvert: function (obj) { return new Date(); } };"
        );

        var result = await CheckLayouts();

        Assert.Equal(MigrationStatus.Manual, result.Status);
        var manual = result.Findings.Where(finding => finding.RequiresManualWork).ToArray();
        Assert.Equal(3, manual.Length);
        Assert.All(manual, finding => Assert.Equal("layouts.conditionalTargets", finding.Code));
        Assert.Equal(["App/" + config, "App/" + LayoutPath], manual[0].Evidence.Select(site => site.Path.Value));
        Assert.Equal(["App/" + config], manual[1].Evidence.Select(site => site.Path.Value));
        Assert.Equal(["App/" + config, "App/" + other], manual[2].Evidence.Select(site => site.Path.Value));
        Assert.Equal(
            ["layouts.markersUnchanged", "layouts.markerPending", "layouts.markerPending", "layouts.markerDefaults"],
            result
                .Findings.Where(finding => finding.Code.StartsWith("layouts.marker", StringComparison.Ordinal))
                .Select(finding => finding.Code)
        );
        Assert.Equal(2, result.Edits.Count);
        UpgradeWorkspace.ApplyDirect(_app.Root, result.Edits);

        var repeat = await CheckLayouts();

        Assert.Empty(repeat.Edits);
        var pending = Assert.Single(repeat.Findings, finding => finding.Code == "layouts.conditionalPending");
        Assert.Equal(
            ["App/" + config, "App/" + LayoutPath, "App/" + other],
            pending.Evidence.Select(site => site.Path.Value)
        );
        Assert.Equal(
            ["App/" + LayoutPath, "App/" + other],
            repeat
                .Findings.Where(finding => finding.Code == "layouts.pending")
                .Select(finding => Assert.Single(finding.Evidence).Path.Value)
        );
    }

    [Fact]
    public async Task RepeatKeepsEachRuleOnACombinedExpressionAndTheOtherMissingTargets()
    {
        _app.Write(LayoutPath, """{"data":{"layout":[{"id":"a","hidden":true},{"id":"exists"}]}}""");
        _app.Write("ui/Task_1/layouts/Other.json", """{"data":{"layout":[{"id":"other"}]}}""");
        _app.Write(
            "ui/Task_1/RuleConfiguration.json",
            """
            {"data":{"conditionalRendering":{
                "one":{"selectedFunction":"unsupported","selectedFields":{"field":"a[{0}]"}},
                "two":{"selectedFunction":"unsupported","selectedFields":{"field":"a"}},
                "three":{"selectedFunction":"supported","selectedFields":{"a":"missing","b":"exists","c":"other"}},
                "empty":{"selectedFunction":"supported","selectedFields":{}}
            }}}
            """
        );
        _app.Write(
            "ui/Task_1/RuleHandler.js",
            """
            var conditionalRuleHandlerObject = {
                unsupported: function (obj) { return new Date(); },
                supported: function (obj) { return true; }
            };
            """
        );
        var first = await CheckLayouts();
        var firstManual = first.Findings.Where(f => f.RequiresManualWork).ToArray();
        Assert.Equal(
            [
                "layouts.conditionalTargets",
                "layouts.conditionalTargets",
                "layouts.conditionalTargets",
                "layouts.conditionalEmpty",
            ],
            firstManual.Select(f => f.Code)
        );
        Assert.Contains("rule 'one', component 'a'", firstManual[0].Message, StringComparison.Ordinal);
        Assert.Contains("rule 'two', component 'a'", firstManual[1].Message, StringComparison.Ordinal);
        Assert.Contains(
            "rule 'three': component 'missing' was not found",
            firstManual[2].Message,
            StringComparison.Ordinal
        );
        Assert.Contains("rule 'empty' has no target components", firstManual[3].Message, StringComparison.Ordinal);
        UpgradeWorkspace.ApplyDirect(_app.Root, first.Edits);

        var repeat = await CheckLayouts();

        Assert.Empty(repeat.Edits);
        var repeatManual = repeat.Findings.Where(f => f.RequiresManualWork).ToArray();
        Assert.Equal(["layouts.conditionalPending", "layouts.pending"], repeatManual.Select(f => f.Code));
        Assert.Equal(
            [
                UpgradeEvidence.File("App/ui/Task_1/RuleConfiguration.json"),
                UpgradeEvidence.File("App/" + LayoutPath, symbol: "hidden"),
            ],
            repeatManual[0].Evidence
        );
        Assert.Equal(UpgradeEvidence.File("App/" + LayoutPath), Assert.Single(repeatManual[1].Evidence));
    }

    [Fact]
    public async Task AChangedRuleCannotClaimAnEarlierRulesMarker()
    {
        const string config = "ui/Task_1/RuleConfiguration.json";
        _app.Write(LayoutPath, """{"data":{"layout":[{"id":"a"}]}}""");
        _app.Write(config, """{"data":{"conditionalRendering":{"before":{"selectedFields":{"first":"a"}}}}}""");
        _app.Write("ui/Task_1/RuleHandler.js", "var conditionalRuleHandlerObject = {};");
        var first = await CheckLayouts();
        UpgradeWorkspace.ApplyDirect(_app.Root, first.Edits);
        _app.Write(config, """{"data":{"conditionalRendering":{"after":{"selectedFields":{"first":"a"}}}}}""");

        var repeat = await CheckLayouts();

        Assert.Empty(repeat.Edits);
        var repeatManual = repeat.Findings.Where(f => f.RequiresManualWork).ToArray();
        Assert.Equal(["layouts.conditionalPending", "layouts.pending"], repeatManual.Select(f => f.Code));
        Assert.Equal(UpgradeEvidence.File("App/" + config), Assert.Single(repeatManual[0].Evidence));
        Assert.Equal(UpgradeEvidence.File("App/" + LayoutPath), Assert.Single(repeatManual[1].Evidence));
    }

    private Task<MigrationResult> CheckLayouts() =>
        new LayoutMigrations(_app.App).Rules().Single(r => r.Id == "layouts.documents").Execute(_app.Context);

    [Fact]
    public async Task RemovesSummaryPropertiesAfterLegacyComponentRenamesOnV9Reruns()
    {
        WriteV9Project();
        _app.Write(
            LayoutPath,
            """
            { "data": { "layout": [
              // Keep ordinary titles and supported receipt rendering.
              { "id": "heading", "type": "Header", "renderAsSummary": true, "forceShowInSummary": true,
                "textResourceBindings": { "title": "heading.title", "summaryTitle": "summary.title", "summaryAccessibleTitle": "summary.accessible" } },
              { "id": "organization", "type": "OrganisationLookup", "renderAsSummary": true },
              { "id": "payment", "type": "Payment", "renderAsSummary": true, "forceShowInSummary": true }
            ] } }
            """
        );

        var result = await RunUpgrade();

        Assert.Equal(UpgradeOutcome.Completed, result.Outcome);
        var text = _app.Read(LayoutPath);
        Assert.Contains("// Keep ordinary titles and supported receipt rendering.", text);
        var components = JsonNode
            .Parse(
                text,
                documentOptions: new System.Text.Json.JsonDocumentOptions
                {
                    CommentHandling = System.Text.Json.JsonCommentHandling.Skip,
                }
            )
            ?["data"]?["layout"];
        Assert.NotNull(components);
        Assert.Equal("Heading", components[0]?["type"]?.GetValue<string>());
        Assert.Equal("heading.title", components[0]?["textResourceBindings"]?["title"]?.GetValue<string>());
        Assert.Null(components[0]?["renderAsSummary"]);
        Assert.Null(components[0]?["textResourceBindings"]?["summaryTitle"]);
        Assert.Null(components[0]?["textResourceBindings"]?["summaryAccessibleTitle"]);
        Assert.Equal("OrganizationLookup", components[1]?["type"]?.GetValue<string>());
        Assert.Null(components[1]?["renderAsSummary"]);
        Assert.True(components[2]?["renderAsSummary"]?.GetValue<bool>());
        Assert.DoesNotContain("forceShowInSummary", text);
        Assert.Equal(UpgradeOutcome.Completed, (await RunUpgrade()).Outcome);
        Assert.Equal(text, _app.Read(LayoutPath));
    }

    [Fact]
    public async Task FailedRuleConversionRunsLastPreservesSourcesAndIsIdempotent()
    {
        _app.Write(
            "App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.8.0" />
                <PackageReference Include="Altinn.App.Core" Version="8.8.0" />
              </ItemGroup>
            </Project>
            """
        );
        var layout =
            """
                {
                  "data": {
                    // Keep the app developer's explanation: æøå
                    "layout": [
                      { "id": "target", "type": "Header" },
                      { "id": "navigation", "type": "NavigationButtons", "showBackButton": true, "validation": { "show": ["Schema"] } },
                      { "id": "organization", "type": "OrganisationLookup", "dataModelBindings": { "organisation_lookup_orgnr": "Party.OrgNumber" } },
                      { "id": "payment", "type": "PaymentDetails", "mapping": { "Order.Total": "total" } },
                      { "id": "start", "type": "Button", "mode": "instantiate", "mapping": { "Party.Name": "name" } }
                    ]
                  }
                }
                """.Replace("\n", "\r\n", StringComparison.Ordinal) + "\r\n";
        _app.WriteBytes(LayoutPath, Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(layout)).ToArray());
        _app.Write(
            "ui/Task_1/RuleConfiguration.json",
            """
            {
              "data": {
                "conditionalRendering": {
                  "legacy-rule": {
                    "selectedFunction": "cannotConvert",
                    "inputParams": { "value": "Model.Value" },
                    "selectedAction": "Hide",
                    "selectedFields": { "target": "target" }
                  }
                }
              }
            }
            """
        );
        _app.Write(
            "ui/Task_1/RuleHandler.js",
            """
            var conditionalRuleHandlerObject = {
              cannotConvert: function (obj) { return new Date() > obj.value; }
            };
            """
        );
        _app.Write(
            "ui/layout-sets.json",
            """
            {
              "sets": [
                { "id": "Task_1", "dataType": "Main", "tasks": ["Task_2"] }
              ]
            }
            """
        );

        var first = await RunUpgrade();

        Assert.Equal(UpgradeOutcome.Manual, first.Outcome);
        var firstBytes = _app.ReadBytes(LayoutPath);
        var firstText = Encoding.UTF8.GetString(firstBytes);
        Assert.True(firstBytes.AsSpan().StartsWith(Encoding.UTF8.GetPreamble()));
        Assert.DoesNotContain("\n", firstText.Replace("\r\n", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.EndsWith("\r\n", firstText, StringComparison.Ordinal);
        Assert.Contains("\"type\": \"Heading\"", firstText, StringComparison.Ordinal);
        Assert.DoesNotContain("showBackButton", firstText, StringComparison.Ordinal);
        Assert.Contains("\"Invalid\"", firstText, StringComparison.Ordinal);
        Assert.Contains("\"type\": \"OrganizationLookup\"", firstText, StringComparison.Ordinal);
        Assert.Contains("\"orgnr\": \"Party.OrgNumber\"", firstText, StringComparison.Ordinal);
        Assert.Contains("MANUAL_CONVERSION_REQUIRED", firstText, StringComparison.Ordinal);
        Assert.Contains("_conversionFailureInfo", firstText, StringComparison.Ordinal);
        Assert.Contains("// Keep the app developer's explanation: æøå", firstText);
        Assert.Contains("\"refetchDependencies\"", firstText);
        Assert.Contains("\"queryParameters\"", firstText);
        Assert.Contains("\"type\": \"InstantiationButton\"", firstText);
        Assert.DoesNotContain("\"mapping\"", firstText);
        Assert.DoesNotContain("\"mode\"", firstText);
        Assert.True(File.Exists(Path.Combine(_app.Root, "App", "ui", "Task_1", "RuleConfiguration.json")));
        Assert.True(File.Exists(Path.Combine(_app.Root, "App", "ui", "Task_1", "RuleHandler.js")));
        Assert.True(File.Exists(Path.Combine(_app.Root, "App", "ui", "layout-sets.json")));
        Assert.False(Directory.Exists(Path.Combine(_app.Root, "App", "ui", "Task_2")));
        Assert.Contains(
            first.Messages,
            message =>
                message.Status == "TODO"
                && message.Text.Contains("Task_1", StringComparison.Ordinal)
                && message.Text.Contains("legacy-rule", StringComparison.Ordinal)
                && message.Text.Contains("target", StringComparison.Ordinal)
        );

        _app.Write("App.csproj", _app.Read("App.csproj").Replace("8.8.0", "9.0.0", StringComparison.Ordinal));
        var second = await RunUpgrade();

        Assert.Equal(UpgradeOutcome.Manual, second.Outcome);
        Assert.Equal(firstBytes, _app.ReadBytes(LayoutPath));
        Assert.DoesNotContain("not supported", second.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            second.Messages,
            message =>
                message.Status == "TODO"
                && message.Text.Contains("MANUAL CONVERSION REQUIRED", StringComparison.Ordinal)
        );
        Assert.True(File.Exists(Path.Combine(_app.Root, "App", "ui", "Task_1", "RuleConfiguration.json")));
        Assert.True(File.Exists(Path.Combine(_app.Root, "App", "ui", "Task_1", "RuleHandler.js")));
        Assert.True(File.Exists(Path.Combine(_app.Root, "App", "ui", "layout-sets.json")));
    }

    [Fact]
    public async Task SuccessfulRuleConversionAndCleanupAreIdempotent()
    {
        _app.Write(
            "App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.8.0" />
                <PackageReference Include="Altinn.App.Core" Version="8.8.0" />
              </ItemGroup>
            </Project>
            """
        );
        _app.Write(
            LayoutPath,
            """
            {
              "data": {
                "layout": [
                  { "id": "target", "type": "Input" }
                ]
              }
            }
            """
        );
        _app.Write(
            "ui/Task_1/RuleConfiguration.json",
            """
            {
              "data": {
                "conditionalRendering": {
                  "legacy-rule": {
                    "selectedFunction": "hideWhenYes",
                    "inputParams": { "value": "Model.Value" },
                    "selectedAction": "Hide",
                    "selectedFields": { "target": "target" }
                  }
                }
              }
            }
            """
        );
        _app.Write(
            "ui/Task_1/RuleHandler.js",
            """
            var conditionalRuleHandlerObject = {
              hideWhenYes: function (obj) { return obj.value === "yes"; }
            };
            """
        );

        var first = await RunUpgrade();

        Assert.Equal(UpgradeOutcome.Completed, first.Outcome);
        var firstLayout = _app.ReadBytes(LayoutPath);
        Assert.Equal(1, _app.Read(LayoutPath).Split("\"hidden\"", StringSplitOptions.None).Length - 1);
        Assert.False(File.Exists(Path.Combine(_app.Root, "App", "ui", "Task_1", "RuleConfiguration.json")));
        Assert.False(File.Exists(Path.Combine(_app.Root, "App", "ui", "Task_1", "RuleHandler.js")));

        _app.Write("App.csproj", _app.Read("App.csproj").Replace("8.8.0", "9.0.0", StringComparison.Ordinal));
        var second = await RunUpgrade();

        Assert.Equal(UpgradeOutcome.Completed, second.Outcome);
        Assert.Equal(firstLayout, _app.ReadBytes(LayoutPath));
        Assert.DoesNotContain("not supported", second.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SuccessfulRuleConversionDoesNotDuplicateWhenLegacyFilesRemain()
    {
        _app.Write(
            LayoutPath,
            """
            { "data": { "layout": [{ "id": "target", "type": "Input" }] } }
            """
        );
        _app.Write(
            "ui/Task_1/RuleConfiguration.json",
            """
            {
              "data": {
                "conditionalRendering": {
                  "legacy-rule": {
                    "selectedFunction": "hideWhenYes",
                    "inputParams": { "value": "Model.Value" },
                    "selectedAction": "Hide",
                    "selectedFields": { "target": "target" }
                  }
                }
              }
            }
            """
        );
        _app.Write(
            "ui/Task_1/RuleHandler.js",
            """
            var conditionalRuleHandlerObject = {
              hideWhenYes: function (obj) { return obj.value === "yes"; }
            };
            """
        );
        var workspace = await LayoutMigrationWorkspace.Load(_app.App, TestContext.Current.CancellationToken);
        Assert.NotNull(workspace);

        new ConditionalRenderingConverter(workspace).ConvertAllLayoutSets(new LegacyRuleInputs(_app.App));
        new ConditionalRenderingConverter(workspace).ConvertAllLayoutSets(new LegacyRuleInputs(_app.App));
        UpgradeWorkspace.ApplyDirect(_app.Root, workspace.PlanEdits(TestContext.Current.CancellationToken));

        var root = JsonNode.Parse(_app.Read(LayoutPath));
        var hidden = root?["data"]?["layout"]?[0]?["hidden"]?.AsArray();
        Assert.NotNull(hidden);
        Assert.NotEqual("or", hidden[0]?.GetValue<string>());
        Assert.Equal(1, _app.Read(LayoutPath).Split("Model.Value", StringSplitOptions.None).Length - 1);
    }

    private async Task<UpgradeRun> RunUpgrade()
    {
        var report = new UpgradeReport();
        var error = new StringWriter();
        var outcome = await OfflineUpgrade.Run(_app.Root, report, error);
        return new UpgradeRun(
            outcome,
            report.RenderedSteps.SelectMany(step => step.Messages).ToList(),
            error.ToString()
        );
    }

    private sealed record UpgradeRun(
        UpgradeOutcome Outcome,
        IReadOnlyList<Endpoints.UpgradeMessageResponse> Messages,
        string Error
    );

    [Theory]
    [InlineData("instantiate", "InstantiationButton")]
    [InlineData("submit", "Button")]
    [InlineData("save", "Button")]
    public async Task ButtonOnlyChangesAreReportedAsApplied(string mode, string expectedType)
    {
        WriteV9Project();
        _app.Write(LayoutPath, $$$"""{"data":{"layout":[{"id":"button","type":"Button","mode":"{{{mode}}}"}]}}""");

        var first = await RunUpgrade();

        Assert.Equal(UpgradeOutcome.Completed, first.Outcome);
        Assert.Contains(
            first.Messages,
            message => message.Status == "OK" && message.Text.Contains("Applied v9 layout changes")
        );
        Assert.DoesNotContain(first.Messages, message => message.Text == "No v9 layout changes found");
        Assert.Equal(
            expectedType,
            JsonNode.Parse(_app.Read(LayoutPath))?["data"]?["layout"]?[0]?["type"]?.GetValue<string>()
        );
        var firstBytes = _app.ReadBytes(LayoutPath);
        var second = await RunUpgrade();
        Assert.Equal(UpgradeOutcome.Completed, second.Outcome);
        Assert.Equal(firstBytes, _app.ReadBytes(LayoutPath));
        Assert.Contains(
            second.Messages,
            message => message.Status == "SKIP" && message.Text == "No v9 layout changes found"
        );
    }

    [Fact]
    public async Task NewMainJobsShareThePipelineAndRemainStableOnV9Rerun()
    {
        WriteV9Project();
        _app.Write("App.csproj", _app.Read("App.csproj").Replace("9.0.0", "8.8.0", StringComparison.Ordinal));
        var layout =
            """
                { "data": { "layout": [
                  // New main migrations must retain this comment: æøå
                  { "id": "payment", "type": "PaymentDetails", "mapping": { "Order.Total": "total" } },
                  { "id": "start", "type": "Button", "mode": "instantiate", "mapping": { "Party.Name": "name" } },
                  { "id": "upload", "type": "FileUploadWithTag", "mapping": { "Party.Kind": "kind" } }
                ] } }
                """.ReplaceLineEndings("\r\n") + "\r\n";
        _app.WriteBytes(LayoutPath, Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(layout)).ToArray());
        _app.Write(
            "logic/OrderCalculator.cs",
            """
            using System;
            using System.Threading.Tasks;
            using Altinn.App.Core.Features.Payment;
            using Altinn.App.Core.Features.Payment.Models;
            using Altinn.Platform.Storage.Interface.Models;
            public class OrderCalculator : IOrderDetailsCalculator
            {
                public Task<OrderDetails> CalculateOrderDetails(Instance instance, string language) => throw new NotImplementedException();
            }
            """
        );
        _app.Write(
            "logic/Texts.cs",
            """
            using Altinn.App.Core.Internal.Texts;
            public class Texts
            {
                private IText _texts;
                public object Read() => _texts.GetText("org", "app", "nb");
            }
            """
        );

        var first = await RunUpgrade();

        Assert.Equal(UpgradeOutcome.Completed, first.Outcome);
        var firstLayout = _app.ReadBytes(LayoutPath);
        Assert.True(firstLayout.AsSpan().StartsWith(Encoding.UTF8.GetPreamble()));
        var text = Encoding.UTF8.GetString(firstLayout);
        Assert.Contains("// New main migrations must retain this comment: æøå", text);
        Assert.EndsWith("\r\n", text);
        Assert.DoesNotContain("\n", text.Replace("\r\n", "", StringComparison.Ordinal));
        var components = JsonNode
            .Parse(
                text.TrimStart('\uFEFF'),
                documentOptions: new System.Text.Json.JsonDocumentOptions
                {
                    CommentHandling = System.Text.Json.JsonCommentHandling.Skip,
                }
            )
            ?["data"]?["layout"];
        Assert.NotNull(components);
        Assert.Equal("Order.Total", components[0]?["refetchDependencies"]?["total"]?[1]?.GetValue<string>());
        Assert.Equal("InstantiationButton", components[1]?["type"]?.GetValue<string>());
        Assert.Equal("Party.Name", components[1]?["queryParameters"]?["name"]?[1]?.GetValue<string>());
        Assert.Equal("FileUpload", components[2]?["type"]?.GetValue<string>());
        Assert.Equal("Party.Kind", components[2]?["queryParameters"]?["kind"]?[1]?.GetValue<string>());
        var calculator = _app.Read("logic/OrderCalculator.cs");
        var texts = _app.Read("logic/Texts.cs");
        Assert.Contains("CancellationToken cancellationToken", calculator);
        Assert.Contains("IAppResources", texts);
        Assert.Contains("GetTexts", texts);

        _app.Write("App.csproj", _app.Read("App.csproj").Replace("8.8.0", "9.0.0", StringComparison.Ordinal));
        var second = await RunUpgrade();

        Assert.Equal(UpgradeOutcome.Completed, second.Outcome);
        Assert.Equal(firstLayout, _app.ReadBytes(LayoutPath));
        Assert.Equal(calculator, _app.Read("logic/OrderCalculator.cs"));
        Assert.Equal(texts, _app.Read("logic/Texts.cs"));
    }

    [Theory]
    [InlineData("PersonLookup", "person_lookup_ssn", "ssn")]
    [InlineData("OrganisationLookup", "organisation_lookup_orgnr", "organization_lookup_orgnr")]
    public async Task BindingConflictDoesNotBlockOtherLayoutChanges(string type, string oldKey, string newKey)
    {
        WriteV9Project();
        _app.Write(
            LayoutPath,
            $$"""
            { "data": { "layout": [
              { "id": "conflict", "type": "{{type}}", "dataModelBindings": { "{{oldKey}}": "Old", "{{newKey}}": "New" } },
              { "id": "heading", "type": "Header" }
            ] } }
            """
        );

        var result = await RunUpgrade();

        Assert.Equal(UpgradeOutcome.Manual, result.Outcome);
        Assert.Contains("Heading", _app.Read(LayoutPath));
        Assert.Contains("Old", _app.Read(LayoutPath));
        Assert.Contains("New", _app.Read(LayoutPath));
        Assert.Contains(result.Messages, message => message.Status == "TODO" && message.Text.Contains(oldKey));
        var first = _app.Read(LayoutPath);
        var repeated = await RunUpgrade();
        Assert.Equal(UpgradeOutcome.Manual, repeated.Outcome);
        Assert.Equal(first, _app.Read(LayoutPath));
    }

    [Fact]
    public async Task ConflictingMinimumsSurviveOtherLayoutUpgradesUntilReconciled()
    {
        WriteV9Project();
        _app.Write(
            LayoutPath,
            """
            { "data": { "layout": [
              { "id": "uploads", "type": "FileUploadWithTag", "required": false, "minNumberOfAttachments": 2 },
              { "id": "rows", "type": "RepeatingGroup", "required": true, "minCount": 0 },
              { "id": "attachment", "type": "FileUpload", "required": true },
              { "id": "optional", "type": "FileUpload", "required": false },
              { "id": "heading", "type": "Header" }
            ] } }
            """
        );

        var first = await RunUpgrade();
        Assert.Equal(UpgradeOutcome.Manual, first.Outcome);
        var migrated = _app.Read(LayoutPath);
        var document = Assert.IsType<JsonObject>(JsonNode.Parse(migrated));
        var components = Assert
            .IsType<JsonArray>(document["data"]?["layout"])
            .Select(component => Assert.IsType<JsonObject>(component))
            .ToArray();
        Assert.Equal("FileUpload", components[0]["type"]?.GetValue<string>());
        Assert.False(components[0]["required"]?.GetValue<bool>());
        Assert.True(components[1]["required"]?.GetValue<bool>());
        Assert.True(components[2]["required"]?.GetValue<bool>());
        Assert.Null(components[3]["required"]);
        Assert.Equal("Heading", components[4]["type"]?.GetValue<string>());

        var repeated = await RunUpgrade();
        Assert.Equal(UpgradeOutcome.Manual, repeated.Outcome);
        Assert.Equal(migrated, _app.Read(LayoutPath));
        var unresolved = first.Messages.Where(m => m.Status == "TODO").ToArray();
        Assert.Equal(3, unresolved.Length);
        Assert.Equal(unresolved, repeated.Messages.Where(m => m.Status == "TODO"));

        components[0]["minNumberOfAttachments"] = 0;
        components[1]["minCount"] = 1;
        components[2]["minNumberOfAttachments"] = 1;
        _app.Write(LayoutPath, document.ToJsonString());

        var resolved = await RunUpgrade();
        Assert.Equal(UpgradeOutcome.Completed, resolved.Outcome);
        Assert.DoesNotContain(resolved.Messages, m => m.Status == "TODO");
        Assert.DoesNotContain("\"required\"", _app.Read(LayoutPath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CommentedLayoutMigratesAndIsStableOnRepeatedRuns()
    {
        WriteV9Project();
        const string layout =
            "{ /* Keep this explanation */ \"data\": { \"layout\": [{ \"id\": \"heading\", \"type\": \"Header\" }] } }";
        _app.Write(LayoutPath, layout);
        _app.Write("ui/Task_1/RuleConfiguration.json", "{}");
        _app.Write("ui/Task_1/RuleHandler.js", "// Legacy source");

        string? first = null;
        for (var run = 0; run < 2; run++)
        {
            var result = await RunUpgrade();
            Assert.Equal(UpgradeOutcome.Completed, result.Outcome);
            var after = _app.Read(LayoutPath);
            Assert.Contains("/* Keep this explanation */", after);
            Assert.Contains("Heading", after);
            if (first is not null)
                Assert.Equal(first, after);
            first = after;
        }
    }

    [Theory]
    [InlineData(
        """{"id":"lookup","type":"PersonLookup","dataModelBindings":{"person_lookup_ssn":"Old","ssn":"New"}}"""
    )]
    [InlineData("""{"id":"options","type":"Dropdown","mapping":{"Old":"key"},"queryParameters":{"key":"New"}}""")]
    public async Task LayoutTodosPreserveLegacySourcesAndFoldersUntilResolved(string component)
    {
        WriteV9Project();
        _app.Write(LayoutPath, "{\"data\":{\"layout\":[" + component + "]}}");
        _app.Write("ui/Task_1/RuleConfiguration.json", "{}");
        _app.Write("ui/Task_1/RuleHandler.js", "// Keep until manual work is complete");
        _app.Write("ui/layout-sets.json", """{"sets":[{"id":"Task_1","tasks":["Task_2"],"dataType":"Main"}]}""");

        for (var run = 0; run < 2; run++)
        {
            var result = await RunUpgrade();
            Assert.Equal(UpgradeOutcome.Manual, result.Outcome);
            Assert.Equal("{}", _app.Read("ui/Task_1/RuleConfiguration.json"));
            Assert.Equal("// Keep until manual work is complete", _app.Read("ui/Task_1/RuleHandler.js"));
            Assert.True(File.Exists(Path.Combine(_app.Root, "App", "ui", "layout-sets.json")));
            Assert.False(Directory.Exists(Path.Combine(_app.Root, "App", "ui", "Task_2")));
        }
    }

    [Theory]
    [InlineData("""{"data":{"layout":[{"id":"a","type":"Header","type":"Input"}]}}""", "{}")]
    [InlineData("""{"data":{"layout":[]}}""", """{"data":{"ruleConnection":"malformed"}}""")]
    [InlineData("""{"data":{"layout":[]}}""", """{"data":{},"data":{}}""")]
    public async Task AmbiguousInputSurvivesAndDoesNotPreventIndependentWork(string page, string configuration)
    {
        WriteV9Project();
        _app.Write(LayoutPath, page);
        _app.Write("ui/Task_1/RuleConfiguration.json", configuration);
        _app.Write("ui/Task_1/RuleHandler.js", "// original");
        _app.Write("ui/Task_2/layouts/Page.json", """{"data":{"layout":[{"type":"Header"}]}}""");
        _app.Write("ui/layout-sets.json", """{"sets":[{"id":"Task_1","tasks":["Renamed"]}]}""");

        for (var run = 0; run < 2; run++)
        {
            var result = await RunUpgrade();

            Assert.Equal(UpgradeOutcome.Manual, result.Outcome);
            Assert.Equal(page, _app.Read(LayoutPath));
            Assert.Equal(configuration, _app.Read("ui/Task_1/RuleConfiguration.json"));
            Assert.Equal("// original", _app.Read("ui/Task_1/RuleHandler.js"));
            Assert.Contains("Heading", _app.Read("ui/Task_2/layouts/Page.json"));
            Assert.True(File.Exists(Path.Join(_app.Root, "App/ui/layout-sets.json")));
        }
    }

    [Fact]
    public async Task CleanupAndTaskMovesRespectBothConsumersOfLegacyRules()
    {
        var pages = _app.Write("ui/pages/RuleConfiguration.json", """{"data":{"conditionalRendering":{"hide":{}}}}""");
        var calculations = _app.Write("ui/calc/RuleConfiguration.json", """{"data":{"ruleConnection":{"sum":{}}}}""");
        var unused = _app.Write("ui/unused/RuleConfiguration.json", "{}");
        var mapping = _app.Write("ui/layout-sets.json", """{"sets":[]}""");
        var report = new UpgradeReport();

        await _app.Pipeline(report, TestContext.Current.CancellationToken).Run(new LayoutMigrations(_app.App).Rules());

        Assert.Contains(report.Findings, f => f.Code == "layouts.conditionalHandler");
        Assert.Contains(report.Findings, f => f.Code == "layouts.processorHandler");
        var keptRules = Assert.Single(report.Findings, f => f.Code == "layouts.keptRules");
        Assert.Equal(["App/ui/calc", "App/ui/pages"], keptRules.Evidence.Select(site => site.Path.Value));
        var keptFolders = Assert.Single(report.Findings, f => f.Code == "layouts.keptFolders");
        Assert.Contains("calc, pages", keptFolders.Message, StringComparison.Ordinal);
        Assert.Equal("App/ui/layout-sets.json", Assert.Single(keptFolders.Evidence).Path.Value);
        Assert.True(File.Exists(pages));
        Assert.True(File.Exists(calculations));
        Assert.True(File.Exists(mapping));
        Assert.False(File.Exists(unused));
    }

    [Theory]
    [InlineData("layouts.documents", "layouts.cleanup")]
    [InlineData("layouts.calculations", "layouts.tasks")]
    public async Task RetirementRequiresBothDecisionsEvenWhenOneConsumerFindsNothing(string consumer, string retirement)
    {
        var rules = new LayoutMigrations(_app.App).Rules().ToDictionary(rule => rule.Id);
        await rules[consumer].Execute(_app.Context);

        await Assert.ThrowsAsync<InvalidOperationException>(() => rules[retirement].Execute(_app.Context));
    }

    [Fact]
    public async Task FailedLayoutMigrationPreservesAllLegacySources()
    {
        WriteV9Project();
        _app.WriteBytes(LayoutPath, [0xFF, 0xFE]);
        _app.Write("ui/Task_1/RuleConfiguration.json", "{}");
        _app.Write("ui/Task_1/RuleHandler.js", "// Legacy source");
        _app.Write("ui/layout-sets.json", "{\"sets\":[{\"id\":\"Task_1\",\"tasks\":[\"Task_2\"]}]}");

        var result = await RunUpgrade();

        Assert.Equal(UpgradeOutcome.Failed, result.Outcome);
        Assert.Equal("{}", _app.Read("ui/Task_1/RuleConfiguration.json"));
        Assert.Equal("// Legacy source", _app.Read("ui/Task_1/RuleHandler.js"));
        Assert.False(Directory.Exists(Path.Combine(_app.Root, "App", "ui", "Task_2")));
        Assert.Contains(
            result.Messages,
            message => message.Status == "TODO" && message.Text.Contains("Kept all legacy")
        );
    }

    [Fact]
    public async Task NullLayoutFileIsReportedAsUnreadableWhileValidPagesMigrate()
    {
        WriteV9Project();
        _app.Write("ui/Task_1/layouts/Broken.json", "null");
        _app.Write(
            LayoutPath,
            """{"data":{"layout":[{"id":"field","type":"Input","labelSettings":{"optionalIndicator":true}}]}}"""
        );

        var report = new UpgradeReport();
        var outcome = await OfflineUpgrade.Run(_app.Root, report);

        Assert.Equal(UpgradeOutcome.Manual, outcome);
        Assert.Contains(report.Findings, finding => finding.Code == "layouts.unreadable");
        Assert.DoesNotContain("optionalIndicator", _app.Read(LayoutPath), StringComparison.Ordinal);
        Assert.Equal("null", _app.Read("ui/Task_1/layouts/Broken.json"));
    }

    private void WriteV9Project() =>
        _app.Write(
            "App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web"><ItemGroup>
              <PackageReference Include="Altinn.App.Api" Version="9.0.0" />
              <PackageReference Include="Altinn.App.Core" Version="9.0.0" />
            </ItemGroup></Project>
            """
        );

    [Fact]
    public async Task FilesOnlyModeLeavesFrameworkAndDockerfileUnchanged()
    {
        using var app = new TempAppFolder();
        app.WriteSourceApp();
        var dockerfile = await File.ReadAllTextAsync(
            Path.Combine(app.Root, "Dockerfile"),
            TestContext.Current.CancellationToken
        );

        var outcome = await OfflineUpgrade.Run(app.Root);

        Assert.Equal(UpgradeOutcome.Completed, outcome);
        Assert.Contains("<TargetFramework>net10.0</TargetFramework>", app.Read("App.csproj"));
        Assert.Equal(
            dockerfile,
            await File.ReadAllTextAsync(Path.Combine(app.Root, "Dockerfile"), TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    public async Task RuleCleanupOmitsZeroCountMessagesWhenOnlyOneLegacyFileExists()
    {
        WriteV9Project();
        _app.Write("ui/Task_1/layouts/Page.json", """{"data":{"layout":[]}}""");
        _app.Write("ui/Task_1/RuleConfiguration.json", """{"data":{"ruleConnection":{},"conditionalRendering":{}}}""");

        var report = new UpgradeReport();
        var outcome = await OfflineUpgrade.Run(_app.Root, report);

        Assert.Equal(UpgradeOutcome.Completed, outcome);
        Assert.False(File.Exists(Path.Combine(_app.Root, "App/ui/Task_1/RuleConfiguration.json")));
        var cleanup = Assert.Single(report.Steps, s => s.RuleId == "layouts.cleanup");
        var finding = Assert.Single(cleanup.Findings);
        Assert.Equal("layouts.retiredRules", finding.Code);
        Assert.Contains("Deleted 1 RuleConfiguration.json files", finding.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(cleanup.Findings, f => f.Message.Contains("Deleted 0", StringComparison.Ordinal));
    }
}
