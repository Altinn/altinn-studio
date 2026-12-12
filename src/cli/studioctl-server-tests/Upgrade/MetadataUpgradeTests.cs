using System.Text.Json;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.StudioctlServer.Studioctl;
using Altinn.Studio.StudioctlServer.Upgrades;
using Altinn.Studio.StudioctlServer.Upgrades.Tests;
using Altinn.Studio.StudioctlServer.Upgrades.Tests.v8Tov9;
using Microsoft.AspNetCore.Http;

namespace Studioctl.Tests.Upgrade;

public sealed class MetadataUpgradeTests
{
    [Fact]
    public async Task PreviewStreamsAnAnalyzerLocationAndApplyPreservesTheCommentAndBinding()
    {
        using var app = new TempAppFolder();
        app.WriteSourceApp();
        const string file = "config/applicationmetadata.json";
        var source = TaskBindingApps.Commented.ReadText(AppPaths.Metadata);
        app.Write(file, source);
        app.CommitEverything();
        var request = new AppUpgradeRequest("v9", app.Root, null, false, false);
        using var service = new AppUpgradeService();
        var token = TestContext.Current.CancellationToken;
        var response = new DefaultHttpContext().Response;
        await using var body = new MemoryStream();
        response.Body = body;
        await Endpoints.StreamUpgrade(service, request, response, true, token);

        body.Position = 0;
        using var reader = new StreamReader(body);
        var frames = (await reader.ReadToEndAsync(token)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        using var last = JsonDocument.Parse(frames[^1]);
        var result = last.RootElement.GetProperty("result");
        var report = result.GetProperty("report");
        var finding = Assert.Single(
            report.GetProperty("findings").EnumerateArray(),
            f => f.GetProperty("code").GetString() == "metadata.convertTaskId"
        );
        Assert.Equal("app.dataTypeTaskIds", finding.GetProperty("ruleId").GetString());
        Assert.Equal("verified", finding.GetProperty("disposition").GetString());
        Assert.False(finding.TryGetProperty("title", out _));
        Assert.False(finding.TryGetProperty("guidance", out _));
        var location = Assert.Single(finding.GetProperty("evidence").EnumerateArray());
        Assert.Equal(AppPaths.Metadata, location.GetProperty("path").GetString());
        var binding = location.GetProperty("binding");
        Assert.Equal("model", binding.GetProperty("dataTypeId").GetString());
        Assert.Equal("ALTINNAPP0603", binding.GetProperty("diagnosticId").GetString());
        Assert.Equal(
            "\"Task_1\"",
            source[binding.GetProperty("start").GetInt32()..binding.GetProperty("end").GetInt32()]
        );
        Assert.Equal(source, app.Read(file));

        var applied = await service.RunAsync(request, new UpgradeRun("v9", false), token);
        var summary = Assert.IsType<UpgradeSummary>(applied.Summary);
        Assert.Equal(report.GetProperty("candidateDigest").GetString(), summary.CandidateDigest);
        var receipt = Assert.Single(summary.Changes, c => c.Path == AppPaths.Metadata);
        Assert.True(receipt.Applied && receipt.Staged);
        Assert.Contains("app.dataTypeTaskIds", receipt.Owners);
        Assert.Equal("""{/* c */"dataTypes":[{"id":"model","taskIds":["Task_1"]}]}""", app.Read(file));
        Assert.DoesNotContain(
            applied.Steps.SelectMany(s => s.Messages),
            message =>
                message.Status == UpgradeMessageStatus.Todo
                && message.Text.Contains("applicationmetadata.json", StringComparison.Ordinal)
        );
    }
}
