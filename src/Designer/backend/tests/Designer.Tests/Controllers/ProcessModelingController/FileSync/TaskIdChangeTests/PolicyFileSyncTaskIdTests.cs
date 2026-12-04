using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Mime;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Xml.Linq;
using Altinn.Studio.Designer.Models.Dto;
using Designer.Tests.Controllers.ApiTests;
using Designer.Tests.Utils;
using Microsoft.AspNetCore.Mvc.Testing;
using SharedResources.Tests;
using Xunit;

namespace Designer.Tests.Controllers.ProcessModelingController.FileSync.TaskIdChangeTests;

public class PolicyFileSyncTaskIdTests
    : DesignerEndpointsTestsBase<PolicyFileSyncTaskIdTests>,
        IClassFixture<WebApplicationFactory<Program>>
{
    private static string VersionPrefix(string org, string repository) =>
        $"/designer/api/{org}/{repository}/process-modelling/process-definition";

    public PolicyFileSyncTaskIdTests(WebApplicationFactory<Program> factory)
        : base(factory) { }

    [Theory]
    [MemberData(nameof(UpsertProcessDefinitionAndNotifyTestData))]
    public async Task UpsertProcessDefinition_ShouldSyncLayoutSets(
        string org,
        string app,
        string developer,
        string bpmnFilePath,
        string policyFilePath,
        ProcessDefinitionMetadata metadata
    )
    {
        string targetRepository = TestDataHelper.GenerateTestRepoName();
        await CopyRepositoryForTest(org, app, developer, targetRepository);
        await AddFileToRepo(policyFilePath, "App/config/authorization/policy.xml");

        using var response = await UpsertProcessDefinition(org, targetRepository, bpmnFilePath, metadata);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

        string policyFileFromRepo = TestDataHelper.GetFileFromRepo(
            org,
            targetRepository,
            developer,
            "App/config/authorization/policy.xml"
        );

        Assert.DoesNotContain(metadata.TaskIdChange.OldId, policyFileFromRepo);
        Assert.Contains(metadata.TaskIdChange.NewId, policyFileFromRepo);
    }

    [Fact]
    public async Task UpsertProcessDefinition_RenamesTaskIdInPolicyWithoutChangingOtherTaskIds()
    {
        const string newId = "SomeNewId";
        List<XElement> rules = await RenameTaskInPolicyWithTaskScopedRuleIds("Task_1", newId);

        List<string> ruleIds = rules.ConvertAll(RuleId);
        List<string> descriptions = rules.ConvertAll(rule =>
            rule.Descendants().First(child => child.Name.LocalName == "Description").Value
        );

        Assert.Contains($"urn:altinn:resource:app_ttd_empty-app:policyid:1:ruleid:{newId}", ruleIds);
        Assert.Contains($"urn:altinn:resource:app_ttd_empty-app:policyid:1:ruleid:{newId}-service-owner", ruleIds);
        Assert.Contains(descriptions, description => description.EndsWith($"when it is in {newId}"));

        Assert.Contains("urn:altinn:resource:app_ttd_empty-app:policyid:1:ruleid:Task_10", ruleIds);
        Assert.Contains(descriptions, description => description.EndsWith("when it is in Task_10"));
        Assert.Contains("urn:altinn:example:ruleid:Task_1-service-owner", ruleIds);
        AssertEveryRuleIdEndsWithItsTask(rules);
    }

    [Fact]
    public async Task UpsertProcessDefinition_RenamingATaskThatEndsLikeAServiceOwnerRuleKeepsThatRule()
    {
        List<XElement> rules = await RenameTaskInPolicyWithTaskScopedRuleIds("Task_1-service-owner", "Task_2");

        List<string> ruleIds = rules.ConvertAll(RuleId);
        Assert.Contains("urn:altinn:example:ruleid:Task_2", ruleIds);
        Assert.Contains("urn:altinn:resource:app_ttd_empty-app:policyid:1:ruleid:Task_1", ruleIds);
        Assert.Contains("urn:altinn:resource:app_ttd_empty-app:policyid:1:ruleid:Task_1-service-owner", ruleIds);
        AssertEveryRuleIdEndsWithItsTask(rules);
    }

    private async Task<List<XElement>> RenameTaskInPolicyWithTaskScopedRuleIds(string oldId, string newId)
    {
        const string org = "ttd";
        const string app = "empty-app";
        const string developer = "testUser";

        string targetRepository = TestDataHelper.GenerateTestRepoName();
        await CopyRepositoryForTest(org, app, developer, targetRepository);
        await AddFileToRepo(
            "App/config/authorization/policyWithTaskScopedRuleIds.xml",
            "App/config/authorization/policy.xml"
        );

        var metadata = new ProcessDefinitionMetadata
        {
            TaskIdChange = new TaskIdChange { OldId = oldId, NewId = newId },
        };

        using var response = await UpsertProcessDefinition(
            org,
            targetRepository,
            "App/config/process/process.bpmn",
            metadata
        );
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

        string policyFileFromRepo = TestDataHelper.GetFileFromRepo(
            org,
            targetRepository,
            developer,
            "App/config/authorization/policy.xml"
        );

        return XDocument
            .Parse(policyFileFromRepo)
            .Descendants()
            .Where(element => element.Name.LocalName == "Rule")
            .ToList();
    }

    // Task deletion finds a task's rules by the ends of their ids, so renaming must keep each id ending in its own task.
    private static void AssertEveryRuleIdEndsWithItsTask(List<XElement> rules)
    {
        foreach (XElement rule in rules)
        {
            string task = rule.Descendants()
                .Where(element => element.Name.LocalName == "AttributeDesignator")
                .Where(designator => designator.Attribute("AttributeId")?.Value == "urn:altinn:task")
                .Select(designator =>
                    designator.Parent?.Elements().First(e => e.Name.LocalName == "AttributeValue").Value
                )
                .Single();
            string ruleId = RuleId(rule);
            Assert.True(
                ruleId.EndsWith($":ruleid:{task}", StringComparison.Ordinal)
                    || ruleId.EndsWith($":ruleid:{task}-service-owner", StringComparison.Ordinal),
                $"{ruleId} does not end with its task {task}"
            );
        }
    }

    private static string RuleId(XElement rule) => rule.Attribute("RuleId")?.Value;

    private async Task<HttpResponseMessage> UpsertProcessDefinition(
        string org,
        string targetRepository,
        string bpmnFilePath,
        ProcessDefinitionMetadata metadata
    )
    {
        string processContent = SharedResourcesHelper.LoadTestDataAsString(bpmnFilePath);
        using var processStream = new MemoryStream(Encoding.UTF8.GetBytes(processContent));

        using var form = new MultipartFormDataContent();
        string metadataString = JsonSerializer.Serialize(
            metadata,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }
        );
        form.Add(new StreamContent(processStream), "content", "process.bpmn");
        form.Add(new StringContent(metadataString, Encoding.UTF8, MediaTypeNames.Application.Json), "metadata");

        return await HttpClient.PutAsync(VersionPrefix(org, targetRepository), form);
    }

    public static IEnumerable<object[]> UpsertProcessDefinitionAndNotifyTestData()
    {
        yield return new object[]
        {
            "ttd",
            "empty-app",
            "testUser",
            "App/config/process/process.bpmn",
            "App/config/authorization/policy.xml",
            new ProcessDefinitionMetadata
            {
                TaskIdChange = new TaskIdChange { OldId = "Task_1", NewId = "SomeNewId" },
            },
        };
    }

    private async Task<string> AddFileToRepo(string fileToCopyPath, string relativeCopyRepoLocation)
    {
        string fileContent = SharedResourcesHelper.LoadTestDataAsString(fileToCopyPath);
        string filePath = Path.Combine(TestRepoPath, relativeCopyRepoLocation);
        string folderPath = Path.GetDirectoryName(filePath);
        if (!Directory.Exists(folderPath))
        {
            Directory.CreateDirectory(folderPath);
        }

        await File.WriteAllTextAsync(filePath, fileContent);
        return fileContent;
    }
}
