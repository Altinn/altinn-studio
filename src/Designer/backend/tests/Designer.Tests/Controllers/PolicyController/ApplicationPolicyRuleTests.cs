using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using System.Xml;
using Altinn.Studio.Designer.Helpers;
using Altinn.Studio.PolicyAdmin.Models;
using Designer.Tests.Controllers.ApiTests;
using Designer.Tests.Utils;
using Microsoft.AspNetCore.Mvc.Testing;
using Newtonsoft.Json;
using Xunit;

namespace Designer.Tests.Controllers.PolicyControllerTests;

public class ApplicationPolicyRuleTests
    : DesignerEndpointsTestsBase<ApplicationPolicyRuleTests>,
        IClassFixture<WebApplicationFactory<Program>>
{
    private const string XacmlNamespace = "urn:oasis:names:tc:xacml:3.0:core:schema:wd-17";
    private const string NewRuleId =
        "urn:altinn:resource:app_ttd_apps-test:policyid:1:ruleid:service-owner@signature-access";

    private const string PolicyWithDenyAndCondition = """
        <?xml version="1.0" encoding="utf-8"?>
        <xacml:Policy xmlns:xacml="urn:oasis:names:tc:xacml:3.0:core:schema:wd-17" PolicyId="urn:altinn:example:policyid:1" Version="1.0" RuleCombiningAlgId="urn:oasis:names:tc:xacml:3.0:rule-combining-algorithm:deny-overrides">
          <xacml:Target/>
          <xacml:Rule RuleId="urn:altinn:example:ruleid:deny" Effect="Deny">
            <xacml:Description>Deny rule</xacml:Description>
            <xacml:Target>
              <xacml:AnyOf>
                <xacml:AllOf>
                  <xacml:Match MatchId="urn:oasis:names:tc:xacml:1.0:function:string-equal">
                    <xacml:AttributeValue DataType="http://www.w3.org/2001/XMLSchema#string">delete</xacml:AttributeValue>
                    <xacml:AttributeDesignator AttributeId="urn:oasis:names:tc:xacml:1.0:action:action-id" Category="urn:oasis:names:tc:xacml:3.0:attribute-category:action" DataType="http://www.w3.org/2001/XMLSchema#string" MustBePresent="false"/>
                  </xacml:Match>
                </xacml:AllOf>
              </xacml:AnyOf>
            </xacml:Target>
          </xacml:Rule>
          <xacml:Rule RuleId="urn:altinn:example:ruleid:conditional" Effect="Permit">
            <xacml:Description>Conditional rule</xacml:Description>
            <xacml:Target>
              <xacml:AnyOf>
                <xacml:AllOf>
                  <xacml:Match MatchId="urn:oasis:names:tc:xacml:1.0:function:string-equal">
                    <xacml:AttributeValue DataType="http://www.w3.org/2001/XMLSchema#string">read</xacml:AttributeValue>
                    <xacml:AttributeDesignator AttributeId="urn:oasis:names:tc:xacml:1.0:action:action-id" Category="urn:oasis:names:tc:xacml:3.0:attribute-category:action" DataType="http://www.w3.org/2001/XMLSchema#string" MustBePresent="false"/>
                  </xacml:Match>
                </xacml:AllOf>
              </xacml:AnyOf>
            </xacml:Target>
            <xacml:Condition>
              <xacml:Apply FunctionId="urn:oasis:names:tc:xacml:1.0:function:string-is-in">
                <xacml:AttributeValue DataType="http://www.w3.org/2001/XMLSchema#string">ttd</xacml:AttributeValue>
                <xacml:AttributeDesignator AttributeId="urn:altinn:org" Category="urn:oasis:names:tc:xacml:1.0:subject-category:access-subject" DataType="http://www.w3.org/2001/XMLSchema#string" MustBePresent="false"/>
              </xacml:Apply>
            </xacml:Condition>
          </xacml:Rule>
        </xacml:Policy>
        """;

    public ApplicationPolicyRuleTests(WebApplicationFactory<Program> factory)
        : base(factory) { }

    [Fact]
    public async Task AddRule_KeepsDenyRulesAndConditions()
    {
        string targetRepository = await CreateRepositoryWithPolicy();

        using HttpResponseMessage response = await PostRule(targetRepository);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        XmlDocument policy = ReadPolicy();
        Assert.Equal("Deny", GetRule(policy, "urn:altinn:example:ruleid:deny").GetAttribute("Effect"));
        XmlElement conditionalRule = GetRule(policy, "urn:altinn:example:ruleid:conditional");
        Assert.Equal("Permit", conditionalRule.GetAttribute("Effect"));
        XmlElement apply = Assert.IsType<XmlElement>(
            Assert.Single(conditionalRule.GetElementsByTagName("Apply", XacmlNamespace).Cast<XmlNode>())
        );
        Assert.Equal("urn:oasis:names:tc:xacml:1.0:function:string-is-in", apply.GetAttribute("FunctionId"));
        XmlElement newRule = GetRule(policy, NewRuleId);
        Assert.Equal("Permit", newRule.GetAttribute("Effect"));
        Assert.Contains("signature-access", newRule.InnerXml);
    }

    [Fact]
    public async Task AddRule_WhenTheRuleIdExists_DoesNotAddItAgain()
    {
        string targetRepository = await CreateRepositoryWithPolicy();

        using HttpResponseMessage firstResponse = await PostRule(targetRepository);
        using HttpResponseMessage secondResponse = await PostRule(targetRepository);

        Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);
        XmlNodeList rules = ReadPolicy().GetElementsByTagName("Rule", XacmlNamespace);
        Assert.Single(rules.Cast<XmlElement>(), rule => rule.GetAttribute("RuleId") == NewRuleId);
        Assert.Equal(3, rules.Count);
    }

    [Theory]
    [InlineData("urn:altinn:org:ttd", "urn:altinn:app:another-app", "signature-access", "urn:altinn:org:[org]")]
    [InlineData("urn:altinn:org:another-org", null, "signature-access", "urn:altinn:org:[org]")]
    [InlineData("urn:altinn:org:ttd", null, null, "urn:altinn:org:[org]")]
    [InlineData("urn:altinn:org:ttd", null, "signature-access", null)]
    [InlineData("urn:altinn:org:[Org]", null, "signature-access", "urn:altinn:org:[org]")]
    public async Task AddRule_ThatIsNotScopedToTheApp_IsRejectedAndLeavesThePolicyUnchanged(
        string orgResource,
        string appResource,
        string action,
        string subject
    )
    {
        string targetRepository = await CreateRepositoryWithPolicy();
        var rule = new PolicyRule
        {
            RuleId = NewRuleId,
            Subject = subject is null ? [] : [subject],
            Actions = action is null ? [] : [action],
            Resources =
            [
                [orgResource, appResource ?? $"urn:altinn:app:{targetRepository}"],
            ],
        };

        using HttpResponseMessage response = await PostRule(targetRepository, rule);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(PolicyWithDenyAndCondition, await File.ReadAllTextAsync(PolicyPath));
    }

    [Fact]
    public async Task AddRule_WithPlaceholderResources_IsAdded()
    {
        string targetRepository = await CreateRepositoryWithPolicy();
        PolicyRule rule = SignatureAccessRule(targetRepository);
        rule.Resources =
        [
            ["urn:altinn:org:[ORG]", "urn:altinn:app:[APP]"],
        ];

        using HttpResponseMessage response = await PostRule(targetRepository, rule);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("[APP]", GetRule(ReadPolicy(), NewRuleId).InnerXml);
    }

    [Fact]
    public async Task AddRule_WhenThePolicyEditorRewroteTheRuleId_DoesNotAddItAgain()
    {
        string targetRepository = await CreateRepositoryWithPolicy();
        await File.WriteAllTextAsync(
            PolicyPath,
            PolicyWithDenyAndCondition.Replace(
                "urn:altinn:example:ruleid:conditional",
                "urn:altinn:example:ruleid:service-owner@signature-access"
            )
        );
        string policyBefore = await File.ReadAllTextAsync(PolicyPath);

        using HttpResponseMessage response = await PostRule(targetRepository);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(policyBefore, await File.ReadAllTextAsync(PolicyPath));
    }

    [Fact]
    public async Task RemoveRule_WhenThePolicyEditorRewroteTheRuleId_RemovesTheRuleForThatTask()
    {
        string targetRepository = await CreateRepositoryWithPolicy();
        PolicyRule taskRule = SignatureAccessRule(targetRepository);
        taskRule.RuleId = "urn:altinn:example:ruleid:Task_1";
        taskRule.Resources =
        [
            ["urn:altinn:org:ttd", $"urn:altinn:app:{targetRepository}", "urn:altinn:task:Task_1"],
        ];
        using HttpResponseMessage addResponse = await PostRule(targetRepository, taskRule);

        using HttpResponseMessage response = await DeleteRule(
            targetRepository,
            "urn:altinn:resource:app_ttd_apps-test:policyid:1:ruleid:Task_1"
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(
            ReadPolicy().GetElementsByTagName("Rule", XacmlNamespace).Cast<XmlElement>(),
            rule => rule.GetAttribute("RuleId") == "urn:altinn:example:ruleid:Task_1"
        );
        Assert.Equal(2, ReadPolicy().GetElementsByTagName("Rule", XacmlNamespace).Count);
    }

    [Fact]
    public async Task RemoveRule_WhenOnlyTheIdEndingMatches_KeepsARuleThatDoesNotNameThatTask()
    {
        string targetRepository = await CreateRepositoryWithPolicy();

        using HttpResponseMessage response = await DeleteRule(
            targetRepository,
            "urn:altinn:resource:app_ttd_apps-test:policyid:1:ruleid:conditional"
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(PolicyWithDenyAndCondition, await File.ReadAllTextAsync(PolicyPath));
    }

    [Fact]
    public async Task AddAndRemoveRule_WithoutAuthentication_AreRejected()
    {
        string targetRepository = await CreateRepositoryWithPolicy();
        using HttpClient anonymousClient = CreateTestClientWithAuthHandler<UnauthenticatedTestAuthHandler>();
        using var content = new StringContent(
            JsonConvert.SerializeObject(SignatureAccessRule(targetRepository)),
            Encoding.UTF8,
            "application/json"
        );

        using HttpResponseMessage postResponse = await anonymousClient.PostAsync(
            $"designer/api/ttd/{targetRepository}/policy/rules",
            content
        );
        using HttpResponseMessage deleteResponse = await anonymousClient.DeleteAsync(
            $"designer/api/ttd/{targetRepository}/policy/rules?ruleId=urn:altinn:example:ruleid:conditional"
        );

        Assert.Equal(HttpStatusCode.Unauthorized, postResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, deleteResponse.StatusCode);
        Assert.Equal(PolicyWithDenyAndCondition, await File.ReadAllTextAsync(PolicyPath));
    }

    [Fact]
    public async Task RemoveRule_RemovesThePermitRuleAndKeepsTheOthers()
    {
        string targetRepository = await CreateRepositoryWithPolicy();
        using HttpResponseMessage addResponse = await PostRule(targetRepository);

        using HttpResponseMessage response = await DeleteRule(targetRepository, NewRuleId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        XmlDocument policy = ReadPolicy();
        Assert.DoesNotContain(
            policy.GetElementsByTagName("Rule", XacmlNamespace).Cast<XmlElement>(),
            rule => rule.GetAttribute("RuleId") == NewRuleId
        );
        Assert.Equal("Deny", GetRule(policy, "urn:altinn:example:ruleid:deny").GetAttribute("Effect"));
        XmlElement conditionalRule = GetRule(policy, "urn:altinn:example:ruleid:conditional");
        Assert.Single(conditionalRule.GetElementsByTagName("Condition", XacmlNamespace).Cast<XmlNode>());
    }

    [Fact]
    public async Task RemoveRule_ThatDenies_LeavesThePolicyUnchanged()
    {
        string targetRepository = await CreateRepositoryWithPolicy();

        using HttpResponseMessage response = await DeleteRule(targetRepository, "urn:altinn:example:ruleid:deny");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(PolicyWithDenyAndCondition, await File.ReadAllTextAsync(PolicyPath));
    }

    [Fact]
    public async Task SavePolicy_WaitsForAnotherWriteToThePolicyFile()
    {
        string targetRepository = await CreateRepositoryWithPolicy();
        var lockTaken = new TaskCompletionSource();
        var releaseLock = new TaskCompletionSource<bool>();
        Task<bool> otherWrite = PolicyFileLock.RunAsync(
            PolicyPath,
            () =>
            {
                lockTaken.SetResult();
                return releaseLock.Task;
            }
        );
        await lockTaken.Task;

        var policy = new ResourcePolicy { Rules = [SignatureAccessRule(targetRepository)] };
        using var content = new StringContent(JsonConvert.SerializeObject(policy), Encoding.UTF8, "application/json");
        Task<HttpResponseMessage> save = HttpClient.PutAsync($"designer/api/ttd/{targetRepository}/policy", content);
        await Task.Delay(300);

        Assert.False(save.IsCompleted);
        Assert.Equal(PolicyWithDenyAndCondition, await File.ReadAllTextAsync(PolicyPath));
        releaseLock.SetResult(true);
        await otherWrite;
        using HttpResponseMessage response = await save;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        GetRule(ReadPolicy(), NewRuleId);
    }

    private async Task<string> CreateRepositoryWithPolicy()
    {
        string targetRepository = TestDataHelper.GenerateTestRepoName();
        await CopyRepositoryForTest("ttd", "apps-test", "testUser", targetRepository);
        await File.WriteAllTextAsync(PolicyPath, PolicyWithDenyAndCondition);
        return targetRepository;
    }

    private async Task<HttpResponseMessage> PostRule(string targetRepository) =>
        await PostRule(targetRepository, SignatureAccessRule(targetRepository));

    private static PolicyRule SignatureAccessRule(string targetRepository) =>
        new PolicyRule
        {
            RuleId = NewRuleId,
            Description = "Signature access for the service owner",
            Subject = ["urn:altinn:org:[org]"],
            Actions = ["signature-access"],
            Resources = [new List<string> { "urn:altinn:org:ttd", $"urn:altinn:app:{targetRepository}" }],
        };

    private async Task<HttpResponseMessage> PostRule(string targetRepository, PolicyRule rule)
    {
        using var content = new StringContent(JsonConvert.SerializeObject(rule), Encoding.UTF8, "application/json");
        return await HttpClient.PostAsync($"designer/api/ttd/{targetRepository}/policy/rules", content);
    }

    private async Task<HttpResponseMessage> DeleteRule(string targetRepository, string ruleId) =>
        await HttpClient.DeleteAsync(
            $"designer/api/ttd/{targetRepository}/policy/rules?ruleId={System.Uri.EscapeDataString(ruleId)}"
        );

    private string PolicyPath => Path.Combine(TestRepoPath, "App", "config", "authorization", "policy.xml");

    private XmlDocument ReadPolicy()
    {
        var document = new XmlDocument();
        document.Load(PolicyPath);
        return document;
    }

    private static XmlElement GetRule(XmlDocument policy, string ruleId) =>
        Assert.Single(
            policy.GetElementsByTagName("Rule", XacmlNamespace).Cast<XmlElement>(),
            rule => rule.GetAttribute("RuleId") == ruleId
        );
}
