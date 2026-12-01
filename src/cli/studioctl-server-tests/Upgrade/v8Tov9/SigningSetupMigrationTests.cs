using System.Text;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using static Studioctl.Tests.Upgrade.v8Tov9.BpmnBuilder;
using static Studioctl.Tests.Upgrade.v8Tov9.PolicyXmlBuilder;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class SigningSetupMigrationTests : IDisposable
{
    private const string MetadataPath = "config/applicationmetadata.json";
    private const string ProcessPath = "config/process/process.bpmn";
    private const string PolicyPath = "config/authorization/policy.xml";

    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private async Task<MigrationResult> Migrate() => await SigningSetupMigration.Migrate(_app.Root);

    [Fact]
    public async Task MakesTheDataTypesOfASigningTaskAppOwnedAndRestricted()
    {
        _app.Write(ProcessPath, Process(Task("Task_1", "data"), SigningTask("Task_2", RunDefaultValidator)));
        _app.Write(PolicyPath, PolicyWithoutSigningAction());
        _app.Write(
            MetadataPath,
            """
            {
              "id": "ttd/myapp",
              "org": "ttd",
              "dataTypes": [
                {
                  "id": "model",
                  "taskIds": ["Task_1"],
                  "maxCount": 1,
                  "minCount": 1
                },
                {
                  "id": "signatures",
                  "allowedContentTypes": ["application/json"],
                  "allowedContributors": ["app:owned"],
                  "taskIds": ["Task_2"],
                  "maxCount": 0,
                  "minCount": 1
                },
                {
                  "id": "signeeStates",
                  "allowedContentTypes": ["application/json"],
                  "taskIds": ["Task_2"],
                  "maxCount": 1,
                  "minCount": 0
                }
              ]
            }
            """
        );

        var result = await Migrate();

        Assert.Equal(
            """
            {
              "id": "ttd/myapp",
              "org": "ttd",
              "dataTypes": [
                {
                  "id": "model",
                  "taskIds": ["Task_1"],
                  "maxCount": 1,
                  "minCount": 1
                },
                {
                  "id": "signatures",
                  "allowedContentTypes": ["application/json"],
                  "allowedContributors": ["app:owned"],
                  "taskIds": ["Task_2"],
                  "maxCount": 0,
                  "minCount": 1,
                  "actionRequiredToRead": "signature-access",
                  "actionRequiredToWrite": "signature-access"
                },
                {
                  "id": "signeeStates",
                  "allowedContentTypes": ["application/json"],
                  "taskIds": ["Task_2"],
                  "maxCount": 1,
                  "minCount": 0,
                  "allowedContributors": ["app:owned"],
                  "actionRequiredToRead": "signature-access",
                  "actionRequiredToWrite": "signature-access"
                }
              ]
            }
            """,
            _app.Read(MetadataPath)
        );
        Assert.Collection(
            result.Warnings,
            appOwned =>
            {
                Assert.StartsWith(
                    """Set allowedContributors to ["app:owned"] on data type(s) 'signeeStates' in """,
                    appOwned,
                    StringComparison.Ordinal
                );
                Assert.Contains("leaves writing them to the app", appOwned, StringComparison.Ordinal);
            },
            actions =>
            {
                Assert.StartsWith(
                    """Set actionRequiredToRead and actionRequiredToWrite to "signature-access" on data type(s) """
                        + "'signatures', 'signeeStates' in ",
                    actions,
                    StringComparison.Ordinal
                );
                Assert.Contains("as the service owner", actions, StringComparison.Ordinal);
            },
            policy =>
            {
                Assert.Contains("[signature-access] on ttd/myapp", policy, StringComparison.Ordinal);
                Assert.Contains("signatures and signee states", policy, StringComparison.Ordinal);
            }
        );
        Assert.False(result.RequiresManualFollowUp);

        var policyAfter = _app.Read(PolicyPath);
        Assert.StartsWith(PolicyWithoutSigningAction()[..^"</xacml:Policy>".Length], policyAfter);
        Assert.Contains(
            """<xacml:AttributeValue DataType="http://www.w3.org/2001/XMLSchema#string">signature-access</xacml:AttributeValue>""",
            policyAfter,
            StringComparison.Ordinal
        );
        Assert.Contains("grants the app owner ttd the action(s) signature-access", policyAfter);
    }

    [Fact]
    public async Task IsIdempotent()
    {
        _app.Write(ProcessPath, Process(SigningTask("Task_2", RunDefaultValidator)));
        _app.Write(PolicyPath, PolicyWithoutSigningAction());
        _app.Write(MetadataPath, Metadata("""{ "id": "signatures", "minCount": 1 }""", """{ "id": "signeeStates" }"""));

        var first = await Migrate();
        var metadataAfterFirstRun = _app.Read(MetadataPath);
        var policyAfterFirstRun = _app.Read(PolicyPath);
        var second = await Migrate();

        Assert.NotEmpty(first.Messages);
        Assert.Empty(second.Messages);
        Assert.Equal(metadataAfterFirstRun, _app.Read(MetadataPath));
        Assert.Equal(policyAfterFirstRun, _app.Read(PolicyPath));
    }

    [Fact]
    public async Task LeavesAnAppWithoutASigningTaskAlone()
    {
        // The data types share their ids with the ones a signing task would name, and "Signing" is not the task
        // type the app matches.
        _app.Write(ProcessPath, Process(Task("Task_1", "data"), SigningTask("Task_2", "", taskType: "Signing")));
        var policy = PolicyWithoutSigningAction();
        _app.Write(PolicyPath, policy);
        var metadata = Metadata("""{ "id": "signatures" }""", """{ "id": "signeeStates" }""");
        _app.Write(MetadataPath, metadata);

        var result = await Migrate();

        Assert.Empty(result.Messages);
        Assert.Equal(metadata, _app.Read(MetadataPath));
        Assert.Equal(policy, _app.Read(PolicyPath));
    }

    [Fact]
    public async Task LeavesAConfiguredSigningTaskAlone()
    {
        _app.Write(ProcessPath, Process(SigningTask("Task_2", RunDefaultValidator)));
        var policy = PolicyGranting("signature-access");
        _app.Write(PolicyPath, policy);
        var metadata = Metadata(
            """
            {
              "id": "signatures",
              "allowedContributors": [
                "app:owned"
              ],
              "actionRequiredToRead": "signature-access",
              "actionRequiredToWrite": "signature-access",
              "minCount": 1
            }
            """,
            """
            {
              "id": "signeeStates",
              "allowedContributors": ["app:owned"],
              "actionRequiredToRead": "signature-access",
              "actionRequiredToWrite": "signature-access"
            }
            """
        );
        _app.Write(MetadataPath, metadata);

        var result = await Migrate();

        Assert.Empty(result.Messages);
        Assert.Equal(metadata, _app.Read(MetadataPath));
        Assert.Equal(policy, _app.Read(PolicyPath));
    }

    [Fact]
    public async Task KeepsAnActionTheAppNames_AndGrantsItToTheServiceOwner()
    {
        _app.Write(ProcessPath, Process(SigningTask("Task_2", RunDefaultValidator)));
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(
            MetadataPath,
            Metadata(
                """{ "id": "signatures", "allowedContributors": ["app:owned"], "actionRequiredToRead": "restricted", "minCount": 1 }""",
                """{ "id": "signeeStates", "allowedContributors": ["app:owned"], "actionRequiredToRead": "restricted", "actionRequiredToWrite": "restricted" }"""
            )
        );

        var result = await Migrate();

        Assert.Equal(
            Metadata(
                """{ "id": "signatures", "allowedContributors": ["app:owned"], "actionRequiredToRead": "restricted", "minCount": 1, "actionRequiredToWrite": "signature-access" }""",
                """{ "id": "signeeStates", "allowedContributors": ["app:owned"], "actionRequiredToRead": "restricted", "actionRequiredToWrite": "restricted" }"""
            ),
            _app.Read(MetadataPath)
        );
        Assert.Collection(
            result.Warnings,
            actions =>
                Assert.StartsWith(
                    """Set actionRequiredToWrite to "signature-access" on data type(s) 'signatures' in """,
                    actions,
                    StringComparison.Ordinal
                ),
            policy => Assert.Contains("the action(s) [restricted] on ttd/myapp", policy, StringComparison.Ordinal)
        );
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("\"  \"")]
    [InlineData("null")]
    public async Task ReplacesAnActionThatNamesNone(string value)
    {
        _app.Write(ProcessPath, Process(SigningTask("Task_2", RunDefaultValidator, signeeStates: null)));
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(
            MetadataPath,
            Metadata(
                $$"""{ "id": "signatures", "actionRequiredToRead": {{value}}, "actionRequiredToWrite": "signature-access", "allowedContributors": ["app:owned"], "minCount": 1 }"""
            )
        );

        var result = await Migrate();

        Assert.Equal(
            Metadata(
                """{ "id": "signatures", "actionRequiredToRead": "signature-access", "actionRequiredToWrite": "signature-access", "allowedContributors": ["app:owned"], "minCount": 1 }"""
            ),
            _app.Read(MetadataPath)
        );
        Assert.StartsWith("Set actionRequiredToRead to ", Assert.Single(result.Warnings), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReplacesWhatAContributorListHolds_KeepingItsLayout()
    {
        _app.Write(ProcessPath, Process(SigningTask("Task_2", RunDefaultValidator, signeeStates: null)));
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(
            MetadataPath,
            """
            {
              "dataTypes": [
                {
                  "id": "signatures",
                  "allowedContributors": [
                    "org:ttd",
                    "app:owned"
                  ],
                  "actionRequiredToRead": "signature-access",
                  "actionRequiredToWrite": "signature-access",
                  "minCount": 1
                }
              ]
            }
            """
        );

        var result = await Migrate();

        Assert.Equal(
            """
            {
              "dataTypes": [
                {
                  "id": "signatures",
                  "allowedContributors": [
                    "app:owned"
                  ],
                  "actionRequiredToRead": "signature-access",
                  "actionRequiredToWrite": "signature-access",
                  "minCount": 1
                }
              ]
            }
            """,
            _app.Read(MetadataPath)
        );
        Assert.Contains("'signatures'", Assert.Single(result.Warnings), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"allowedContributors\": []")]
    [InlineData("\"allowedContributors\": null")]
    [InlineData("\"allowedContributors\": [\"APP:OWNED\"]")]
    [InlineData("\"AllowedContributors\": [\"org:ttd\"]")]
    public async Task ReplacesAContributorListThatIsNotAppOwned(string property)
    {
        _app.Write(ProcessPath, Process(SigningTask("Task_2", RunDefaultValidator, signeeStates: null)));
        _app.Write(PolicyPath, PolicyGranting("read"));
        var metadata =
            """{ "dataTypes": [{ "id": "signatures", PROPERTY, "actionRequiredToRead": "read", "actionRequiredToWrite": "read", "minCount": 1 }] }""";
        _app.Write(MetadataPath, metadata.Replace("PROPERTY", property));

        var result = await Migrate();

        var name = property[..property.IndexOf(':', StringComparison.Ordinal)];
        Assert.Equal(metadata.Replace("PROPERTY", $"{name}: [\"app:owned\"]"), _app.Read(MetadataPath));
        Assert.Single(result.Warnings);
    }

    [Fact]
    public async Task SetsTheLegacySpellingToo_WhenTheAppStillUsesIt()
    {
        // The rename step leaves a data type with both spellings to the developer, and the app uses the legacy
        // one when it lists anything.
        _app.Write(ProcessPath, Process(SigningTask("Task_2", RunDefaultValidator, signeeStates: null)));
        _app.Write(PolicyPath, PolicyGranting("read"));
        _app.Write(
            MetadataPath,
            """{ "dataTypes": [{ "id": "signatures", "allowedContributers": ["org:ttd"], "allowedContributors": ["app:owned"], "actionRequiredToRead": "read", "actionRequiredToWrite": "read", "minCount": 1 }] }"""
        );

        var result = await Migrate();

        Assert.Equal(
            """{ "dataTypes": [{ "id": "signatures", "allowedContributers": ["app:owned"], "allowedContributors": ["app:owned"], "actionRequiredToRead": "read", "actionRequiredToWrite": "read", "minCount": 1 }] }""",
            _app.Read(MetadataPath)
        );
        Assert.StartsWith("Set allowedContributers to ", Assert.Single(result.Warnings), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PreservesByteOrderMarkAndLineEndings()
    {
        _app.Write(ProcessPath, Process(SigningTask("Task_2", RunDefaultValidator, signeeStates: null)));
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        var json = """
            {
              "dataTypes": [
                {
                  "id": "signatures",
                  "minCount": 1
                }
              ]
            }
            """.Replace("\n", "\r\n");
        _app.WriteBytes(MetadataPath, [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(json)]);

        await Migrate();

        var after = _app.ReadBytes(MetadataPath);
        Assert.Equal(Encoding.UTF8.GetPreamble(), after[..3]);
        Assert.Equal(
            json.Replace(
                "\"minCount\": 1",
                "\"minCount\": 1,\r\n      \"allowedContributors\": [\"app:owned\"],\r\n"
                    + "      \"actionRequiredToRead\": \"signature-access\",\r\n"
                    + "      \"actionRequiredToWrite\": \"signature-access\""
            ),
            Encoding.UTF8.GetString(after[3..])
        );
    }

    [Fact]
    public async Task ChangesADataTypeOnce_WhenSeveralTasksNameIt()
    {
        _app.Write(
            ProcessPath,
            Process(
                SigningTask("Task_2", RunDefaultValidator, signeeStates: "signatures"),
                SigningTask("Task_3", RunDefaultValidator, signeeStates: null)
            )
        );
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(MetadataPath, """{"dataTypes":[{"id":"signatures","minCount":1,"taskIds":["Task_2","Task_3"]}]}""");

        await Migrate();

        Assert.Equal(
            """{"dataTypes":[{"id":"signatures","minCount":1,"taskIds":["Task_2","Task_3"],"allowedContributors":["app:owned"],"actionRequiredToRead":"signature-access","actionRequiredToWrite":"signature-access"}]}""",
            _app.Read(MetadataPath)
        );
    }

    [Fact]
    public async Task ChangesOnlyTheFirstDataTypeWithAnId_AndOnlyTheDataTypesTheFirstConfigurationNames()
    {
        _app.Write(
            ProcessPath,
            Process(
                SigningTask(
                    "Task_2",
                    RunDefaultValidator,
                    signeeStates: null,
                    after: "<altinn:signatureConfig><altinn:signatureDataType>other</altinn:signatureDataType></altinn:signatureConfig>"
                )
            )
        );
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        var configured =
            """{ "id": "signatures", "allowedContributors": ["app:owned"], "actionRequiredToRead": "signature-access", "actionRequiredToWrite": "signature-access", "minCount": 1 }""";
        var metadata = Metadata(configured, """{ "id": "signatures" }""", """{ "id": "other" }""");
        _app.Write(MetadataPath, metadata);

        var result = await Migrate();

        Assert.Empty(result.Messages);
        Assert.Equal(metadata, _app.Read(MetadataPath));
    }

    [Fact]
    public async Task PolicyAlreadyGrantsTheAction_IsLeftAlone()
    {
        _app.Write(ProcessPath, Process(SigningTask("Task_2", RunDefaultValidator)));
        var policy = PolicyGranting("signature-access");
        _app.Write(PolicyPath, policy);
        _app.Write(MetadataPath, Metadata("""{ "id": "signatures", "minCount": 1 }""", """{ "id": "signeeStates" }"""));

        var result = await Migrate();

        Assert.Equal(policy, _app.Read(PolicyPath));
        Assert.Equal(2, result.Warnings.Count);
        Assert.DoesNotContain(result.Warnings, w => w.Contains("policy rule", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("SIGNATURE-ACCESS", EqualIgnoreCaseFunction, false)]
    [InlineData("signature-access", EqualFunction, false)]
    [InlineData("SIGNATURE-ACCESS", EqualFunction, true)]
    public async Task PolicyGrantsTheAction_OnlyWhenItsMatchFunctionMatchesIt(
        string action,
        string matchFunction,
        bool insertsRule
    )
    {
        _app.Write(ProcessPath, Process(SigningTask("Task_2", RunDefaultValidator)));
        var policy = Policy(
            Rule(
                "1",
                AnyOf(AllOf(SubjectOrg("ttd"))),
                AnyOf(AllOf(ResourceOrg("ttd"), ResourceApp("myapp"))),
                AnyOf(AllOf(Action(action, matchFunction)))
            )
        );
        _app.Write(PolicyPath, policy);
        _app.Write(MetadataPath, Metadata(Configured("signatures", "\"minCount\": 1"), Configured("signeeStates", "")));

        var result = await Migrate();

        Assert.Empty(result.Todos);
        if (insertsRule)
        {
            Assert.Contains("the action(s) [signature-access] on ttd/myapp", Assert.Single(result.Warnings));
            Assert.Contains(">signature-access<", _app.Read(PolicyPath), StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(result.Warnings);
            Assert.Equal(policy, _app.Read(PolicyPath));
        }
    }

    [Fact]
    public async Task ActionsThatDifferInCaseOnly_AreEachCheckedAgainstThePolicy()
    {
        _app.Write(ProcessPath, Process(SigningTask("Task_2", RunDefaultValidator)));
        var policy = Policy(
            Rule(
                "1",
                AnyOf(AllOf(SubjectOrg("ttd"))),
                AnyOf(AllOf(ResourceOrg("ttd"), ResourceApp("myapp"))),
                AnyOf(AllOf(Action("restricted", EqualFunction)))
            )
        );
        _app.Write(PolicyPath, policy);
        _app.Write(
            MetadataPath,
            Metadata(
                """{ "id": "signatures", "allowedContributors": ["app:owned"], "actionRequiredToRead": "restricted", "actionRequiredToWrite": "restricted", "minCount": 1 }""",
                """{ "id": "signeeStates", "allowedContributors": ["app:owned"], "actionRequiredToRead": "Restricted", "actionRequiredToWrite": "Restricted" }"""
            )
        );

        var result = await Migrate();

        Assert.Contains("the action(s) [Restricted] on ttd/myapp", Assert.Single(result.Warnings));
    }

    [Fact]
    public async Task PolicyTargetThatLeavesOutTheAction_GetsATodoThatNamesIt()
    {
        // The rule names the action, but a rule applies only within the Target of the policy.
        _app.Write(ProcessPath, Process(SigningTask("Task_2", RunDefaultValidator)));
        var policy = PolicyWithTarget(
            Target(AnyOf(AllOf(Action("read")), AllOf(Action("write")))),
            Rule(
                "1",
                AnyOf(AllOf(SubjectOrg("ttd"))),
                AnyOf(AllOf(ResourceOrg("ttd"), ResourceApp("myapp"))),
                AnyOf(AllOf(Action("signature-access")))
            )
        );
        _app.Write(PolicyPath, policy);
        _app.Write(MetadataPath, Metadata("""{ "id": "signatures", "minCount": 1 }""", """{ "id": "signeeStates" }"""));

        var result = await Migrate();

        Assert.Equal(policy, _app.Read(PolicyPath));
        Assert.Contains("\"actionRequiredToRead\": \"signature-access\"", _app.Read(MetadataPath));
        var todo = Assert.Single(result.Todos);
        Assert.Contains("<Target> of the <Policy> element", todo, StringComparison.Ordinal);
        Assert.Contains("the action(s) [signature-access] on ttd/myapp", todo, StringComparison.Ordinal);
        Assert.Contains("signatures and signee states", todo, StringComparison.Ordinal);
        Assert.DoesNotContain(result.Warnings, w => w.Contains("policy rule", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GrantOfCompleteAtAnEndEvent_DoesNotCountForTheDataOfASigningTask()
    {
        // The app reads and writes the signatures while the signing task is active.
        _app.Write(
            ProcessPath,
            Process(SigningTask("Task_2", RunDefaultValidator, signeeStates: null), EndEvent("EndEvent_1"))
        );
        var policy = Policy(
            Rule(
                "1",
                AnyOf(AllOf(SubjectOrg("ttd"))),
                AnyOf(AllOf(ResourceOrg("ttd"), ResourceApp("myapp"), ResourceEndEvent("EndEvent_1"))),
                AnyOf(AllOf(Action("complete")))
            )
        );
        _app.Write(PolicyPath, policy);
        _app.Write(
            MetadataPath,
            Metadata(
                """{ "id": "signatures", "allowedContributors": ["app:owned"], "actionRequiredToRead": "complete", "actionRequiredToWrite": "complete", "minCount": 1 }"""
            )
        );

        var result = await Migrate();

        Assert.Empty(result.Todos);
        Assert.Contains(
            "the action(s) [complete] on ttd/myapp in any process state",
            Assert.Single(result.Warnings),
            StringComparison.Ordinal
        );
        Assert.Contains("urn:altinn:example:ruleid:2", _app.Read(PolicyPath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PolicyWithADenyRule_GetsATodoThatNamesTheActions()
    {
        _app.Write(ProcessPath, Process(SigningTask("Task_2", RunDefaultValidator)));
        var policy = PolicyWithoutSigningAction()
            .Replace(
                "</xacml:Policy>",
                "  <xacml:Rule RuleId=\"urn:altinn:example:ruleid:9\" Effect=\"Deny\" />\n</xacml:Policy>"
            );
        _app.Write(PolicyPath, policy);
        _app.Write(MetadataPath, Metadata("""{ "id": "signatures", "minCount": 1 }""", """{ "id": "signeeStates" }"""));

        var result = await Migrate();

        Assert.Equal(policy, _app.Read(PolicyPath));
        Assert.Contains("\"actionRequiredToRead\": \"signature-access\"", _app.Read(MetadataPath));
        var todo = Assert.Single(result.Todos);
        Assert.Contains("Deny rules", todo, StringComparison.Ordinal);
        Assert.Contains("[signature-access]", todo, StringComparison.Ordinal);
        Assert.Contains("signatures and signee states", todo, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MissingPolicy_GetsATodoThatNamesTheActions()
    {
        _app.Write(ProcessPath, Process(SigningTask("Task_2", RunDefaultValidator)));
        _app.Write(MetadataPath, Metadata("""{ "id": "signatures", "minCount": 1 }""", """{ "id": "signeeStates" }"""));

        var result = await Migrate();

        var todo = Assert.Single(result.Todos);
        Assert.Contains("Could not find config/authorization/policy.xml", todo, StringComparison.Ordinal);
        Assert.Contains("Grant the action(s) [signature-access] to the service owner", todo, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ActionWithXmlCharacters_IsEscapedInTheInsertedRule()
    {
        _app.Write(ProcessPath, Process(SigningTask("Task_2", RunDefaultValidator, signeeStates: null)));
        _app.Write(PolicyPath, PolicyWithoutSigningAction());
        _app.Write(
            MetadataPath,
            Metadata(
                """{ "id": "signatures", "allowedContributors": ["app:owned"], "actionRequiredToRead": "a&b", "actionRequiredToWrite": "a&b", "minCount": 1 }"""
            )
        );

        var result = await Migrate();

        Assert.Contains("[a&b]", Assert.Single(result.Warnings), StringComparison.Ordinal);
        Assert.Contains(">a&amp;b</xacml:AttributeValue>", _app.Read(PolicyPath), StringComparison.Ordinal);
    }

    [Theory]
    // Neither the signing validator nor a minCount: the task gets both.
    [InlineData("", "\"minCount\": 0", true, "\"minCount\": 1")]
    [InlineData("", "\"maxCount\": 1", true, "\"maxCount\": 1, \"minCount\": 1")]
    // A minCount that applies in no task, or only in another: the signing validator makes it apply in this one.
    [InlineData("", "\"minCount\": 2", true, "\"minCount\": 2")]
    [InlineData("", "\"minCount\": 1, \"taskIds\": [\"Task_1\"]", true, "\"minCount\": 1, \"taskIds\": [\"Task_1\"]")]
    // The signing validator runs, and has neither a minCount nor signees to require.
    [InlineData(RunDefaultValidator, "\"minCount\": 0", false, "\"minCount\": 1")]
    public async Task MakesASigningTaskRequireASignature(
        string signatureConfig,
        string properties,
        bool addsValidator,
        string propertiesAfter
    )
    {
        var process = Process(Task("Task_1", "data"), SigningTask("Task_2", signatureConfig, signeeStates: null));
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(MetadataPath, Metadata(Configured("signatures", "", properties)));

        var result = await Migrate();

        Assert.Equal(addsValidator ? WithValidator(process) : process, _app.Read(ProcessPath));
        Assert.Equal(Metadata(Configured("signatures", "", propertiesAfter)), _app.Read(MetadataPath));

        var message = Assert.Single(result.Messages);
        Assert.Equal(UpgradeMessageStatus.Warning, message.Status);
        Assert.StartsWith(
            "Signing task 'Task_2' now requires a signature before the instance can move on: the upgrade ",
            message.Text,
            StringComparison.Ordinal
        );
        var setsMinCount = properties != propertiesAfter;
        Assert.Equal(
            addsValidator,
            message.Text.Contains(
                "added <altinn:runDefaultValidator>true</altinn:runDefaultValidator> to its <altinn:signatureConfig> "
                    + "in config/process/process.bpmn",
                StringComparison.Ordinal
            )
        );
        Assert.Equal(
            setsMinCount,
            message.Text.Contains(
                "set minCount to 1 on data type 'signatures' in config/applicationmetadata.json",
                StringComparison.Ordinal
            )
        );
        Assert.EndsWith(
            $"Change {(addsValidator && setsMinCount ? "both" : "it")} back if an instance is meant to leave the task "
                + "unsigned.",
            message.Text,
            StringComparison.Ordinal
        );

        var processAfterFirstRun = _app.Read(ProcessPath);
        var metadataAfterFirstRun = _app.Read(MetadataPath);
        var second = await Migrate();

        Assert.Empty(second.Messages);
        Assert.Equal(processAfterFirstRun, _app.Read(ProcessPath));
        Assert.Equal(metadataAfterFirstRun, _app.Read(MetadataPath));
    }

    [Fact]
    public async Task ATaskWithASigneeProvider_GetsTheValidatorOnly()
    {
        var process = Process(SigningTask("Task_2", "<altinn:signeeProviderId>founders</altinn:signeeProviderId>"));
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        var metadata = Metadata(Configured("signatures", ""), Configured("signeeStates", ""));
        _app.Write(MetadataPath, metadata);

        var result = await Migrate();

        Assert.Equal(WithValidator(process), _app.Read(ProcessPath));
        Assert.Equal(metadata, _app.Read(MetadataPath));
        Assert.StartsWith(
            "Signing task 'Task_2' now requires a signature from every signee before the instance can move on: ",
            Assert.Single(result.Warnings),
            StringComparison.Ordinal
        );
        Assert.Empty(result.Todos);
    }

    [Fact]
    public async Task AddsTheValidatorWhereTheConfigurationIsWritten_OnOneLineOrWithOtherLineEndings()
    {
        var oneLine = """
                <bpmn:task id="Task_2">
                  <bpmn:extensionElements>
                    <altinn:taskExtension>
                      <altinn:taskType>signing</altinn:taskType>
                      <altinn:actions><altinn:action>sign</altinn:action></altinn:actions>
                      <altinn:signatureConfig><altinn:signatureDataType>signatures</altinn:signatureDataType></altinn:signatureConfig>
                    </altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:task>
            """;
        var process = Process(oneLine, SigningTask("Task_3", "", signeeStates: null)).Replace("\n", "\r\n");
        _app.WriteBytes(ProcessPath, [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(process)]);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(MetadataPath, Metadata(Configured("signatures", "\"minCount\": 1")));

        var result = await Migrate();

        var after = _app.ReadBytes(ProcessPath);
        Assert.Equal(Encoding.UTF8.GetPreamble(), after[..3]);
        Assert.Equal(
            process
                .Replace(
                    "</altinn:signatureDataType></altinn:signatureConfig>",
                    $"</altinn:signatureDataType>{RunDefaultValidator}</altinn:signatureConfig>"
                )
                .Replace(
                    "\r\n          </altinn:signatureConfig>",
                    $"\r\n            {RunDefaultValidator}\r\n          </altinn:signatureConfig>"
                ),
            Encoding.UTF8.GetString(after[3..])
        );
        Assert.Equal(2, result.Warnings.Count);
    }

    [Fact]
    public async Task TasksThatShareADataType_AllGetTheValidator_AndTheDataTypeItsMinCountOnce()
    {
        var process = Process(
            SigningTask("Task_2", "", signeeStates: null),
            SigningTask("Task_3", "", signeeStates: null)
        );
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        // Task_gone names no task, so the minCount applies nowhere else.
        _app.Write(
            MetadataPath,
            Metadata(Configured("signatures", "\"taskIds\": [\"Task_2\", \"Task_3\", \"Task_gone\"], \"minCount\": 0"))
        );

        var result = await Migrate();

        Assert.Equal(WithValidator(process), _app.Read(ProcessPath));
        Assert.Equal(
            Metadata(Configured("signatures", "\"taskIds\": [\"Task_2\", \"Task_3\", \"Task_gone\"], \"minCount\": 1")),
            _app.Read(MetadataPath)
        );
        Assert.Collection(
            result.Warnings,
            first => Assert.StartsWith("Signing task 'Task_2' now requires a signature", first),
            second => Assert.StartsWith("Signing task 'Task_3' now requires a signature", second)
        );
        Assert.Empty(result.Todos);
    }

    [Fact]
    public async Task ATaskLeftAlone_GetsATodoForTheDataTypeAsTheUpgradeLeavesIt()
    {
        // Task_3 only offers to reject and does not run the signing validator, so the minCount set for Task_2
        // does not apply in it, and what is left to do there is the validator alone.
        var process = Process(
            SigningTask("Task_2", "", signeeStates: null),
            SigningTask("Task_3", "", signeeStates: null, actions: ["reject"])
        );
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(MetadataPath, Metadata(Configured("signatures", "\"minCount\": 0")));

        var first = await Migrate();

        Assert.Equal(
            process.Replace(
                "            <altinn:action>sign</altinn:action>\n            <altinn:action>reject</altinn:action>\n"
                    + "          </altinn:actions>\n          <altinn:signatureConfig>\n"
                    + "            <altinn:signatureDataType>signatures</altinn:signatureDataType>\n",
                "            <altinn:action>sign</altinn:action>\n            <altinn:action>reject</altinn:action>\n"
                    + "          </altinn:actions>\n          <altinn:signatureConfig>\n"
                    + "            <altinn:signatureDataType>signatures</altinn:signatureDataType>\n"
                    + $"            {RunDefaultValidator}\n"
            ),
            _app.Read(ProcessPath)
        );
        Assert.Equal(Metadata(Configured("signatures", "\"minCount\": 1")), _app.Read(MetadataPath));
        Assert.StartsWith(
            "Signing task 'Task_2' now requires a signature",
            Assert.Single(first.Warnings),
            StringComparison.Ordinal
        );
        var todo = Assert.Single(first.Todos);
        Assert.Equal(
            "Nothing in the configuration of signing task 'Task_3' requires a signature: "
                + "<altinn:runDefaultValidator> in the task's <altinn:signatureConfig> is not true, and the minCount of "
                + "the data type 'signatures' applies only in a task that its taskIds lists. The upgrade leaves it as "
                + "it is, since the task does not list the sign action, so requiring a signature would leave no way "
                + "to complete it. Set <altinn:runDefaultValidator> in the task's <altinn:signatureConfig> to true, "
                + "unless a validator of the app's own requires the signatures.",
            todo
        );

        var processAfterFirstRun = _app.Read(ProcessPath);
        var metadataAfterFirstRun = _app.Read(MetadataPath);
        var second = await Migrate();

        Assert.Equal(todo, Assert.Single(second.Messages).Text);
        Assert.Equal(processAfterFirstRun, _app.Read(ProcessPath));
        Assert.Equal(metadataAfterFirstRun, _app.Read(MetadataPath));
    }

    [Theory]
    // A signing task that only offers to reject, and whose signing validator would read the minCount.
    [InlineData("reject-only")]
    // A signing task whose signing validator requires every signee to sign.
    [InlineData("signees")]
    // A task of another type that the data type's taskIds lists.
    [InlineData("data")]
    public async Task LeavesATask_WhenTheMinCountWouldApplyInATaskTheUpgradeDoesNotChange(string other)
    {
        var otherTask = other switch
        {
            "reject-only" => SigningTask("Task_3", RunDefaultValidator, signeeStates: null, actions: ["reject"]),
            "signees" => SigningTask(
                "Task_3",
                RunDefaultValidator + "<altinn:signeeProviderId>founders</altinn:signeeProviderId>"
            ),
            _ => Task("Task_3", "data"),
        };
        var process = Process(SigningTask("Task_2", "", signeeStates: null), otherTask);
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        var metadata = Metadata(
            Configured("signatures", other == "data" ? "\"taskIds\": [\"Task_2\", \"Task_3\"]" : ""),
            Configured("signeeStates", "")
        );
        _app.Write(MetadataPath, metadata);

        var result = await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Equal(metadata, _app.Read(MetadataPath));
        Assert.Empty(result.Warnings);
        var todo = Assert.Single(
            result.Todos,
            todo => todo.Contains("signing task 'Task_2'", StringComparison.Ordinal)
        );
        Assert.Contains(
            "The upgrade leaves it as it is, since a minCount on the data type 'signatures' would apply in task(s) "
                + "'Task_3' as well. Set <altinn:runDefaultValidator> in the task's <altinn:signatureConfig> to true, and "
                + "minCount on the data type 'signatures' to the number of signatures the task needs, unless a "
                + "validator of the app's own requires the signatures.",
            todo,
            StringComparison.Ordinal
        );
        Assert.Equal(other == "reject-only" ? 2 : 1, result.Todos.Count);
    }

    [Fact]
    public async Task LeavesATaskThatDoesNotListTheSignAction()
    {
        var process = Process(SigningTask("Task_2", "", signeeStates: null, actions: ["reject", "Sign"]));
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        var metadata = Metadata(Configured("signatures", "\"minCount\": 0"));
        _app.Write(MetadataPath, metadata);

        var result = await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Equal(metadata, _app.Read(MetadataPath));
        var todo = Assert.Single(result.Messages);
        Assert.Equal(UpgradeMessageStatus.Todo, todo.Status);
        Assert.StartsWith(
            "Nothing in the configuration of signing task 'Task_2' requires a signature: ",
            todo.Text,
            StringComparison.Ordinal
        );
        Assert.Contains("since the task does not list the sign action", todo.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("false")]
    [InlineData(" 0 ")]
    public async Task LeavesATaskWhoseValidatorIsWrittenOutAsFalse(string value)
    {
        var process = Process(
            SigningTask(
                "Task_2",
                $"<altinn:runDefaultValidator>{value}</altinn:runDefaultValidator>",
                signeeStates: null
            )
        );
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        var metadata = Metadata(Configured("signatures", "\"minCount\": 1"));
        _app.Write(MetadataPath, metadata);

        var result = await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Equal(metadata, _app.Read(MetadataPath));
        var todo = Assert.Single(result.Messages);
        Assert.Equal(UpgradeMessageStatus.Todo, todo.Status);
        Assert.Contains(
            "since <altinn:runDefaultValidator> is written out as false. Set <altinn:runDefaultValidator> in the "
                + "task's <altinn:signatureConfig> to true, unless a validator of the app's own requires the signatures.",
            todo.Text,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task LeavesBothFiles_WhenTheValidatorCannotBeAddedSafely()
    {
        // The first closing tag after the configuration opens is inside a comment.
        var process = Process(
            SigningTask("Task_2", "<!-- </altinn:signatureConfig> -->", signeeStates: null),
            SigningTask("Task_3", RunDefaultValidator, signeeStates: null, signatureDataType: "other")
        );
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        var metadata = Metadata(Configured("signatures", "\"minCount\": 0"), Configured("other", "\"minCount\": 0"));
        _app.Write(MetadataPath, metadata);

        var result = await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Equal(metadata, _app.Read(MetadataPath));
        Assert.Empty(result.Warnings);
        Assert.Equal(2, result.Todos.Count);
        Assert.All(
            result.Todos,
            todo => Assert.Contains("could not add <altinn:runDefaultValidator>", todo, StringComparison.Ordinal)
        );
    }

    [Theory]
    // The data type's minCount applies in the task.
    [InlineData("", "\"minCount\": 1, \"taskIds\": [\"Task_2\"]")]
    // The signing validator requires the minCount.
    [InlineData(RunDefaultValidator, "\"minCount\": 1")]
    // The signing validator requires every signee to sign.
    [InlineData(RunDefaultValidator + "<altinn:signeeProviderId>founders</altinn:signeeProviderId>", "\"minCount\": 0")]
    // Configuration the app cannot read is for the build checks to report.
    [InlineData("<altinn:runDefaultValidator>yes</altinn:runDefaultValidator>", "\"minCount\": 0")]
    [InlineData("", "\"minCount\": \"1\"")]
    public async Task LeavesASigningTaskThatRequiresASignature(string signatureConfig, string properties)
    {
        var process = Process(SigningTask("Task_2", signatureConfig));
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        var metadata = Metadata(Configured("signatures", properties), Configured("signeeStates", ""));
        _app.Write(MetadataPath, metadata);

        var result = await Migrate();

        Assert.Empty(result.Messages);
        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Equal(metadata, _app.Read(MetadataPath));
    }

    [Fact]
    public async Task UnreadableProcess_GetsATodo()
    {
        _app.Write(ProcessPath, "<bpmn:definitions");
        var metadata = Metadata("""{ "id": "signatures" }""");
        _app.Write(MetadataPath, metadata);

        var result = await Migrate();

        Assert.Equal(metadata, _app.Read(MetadataPath));
        Assert.Contains(ProcessPath, Assert.Single(result.Todos), StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnreadableMetadata_GetsATodo()
    {
        _app.Write(ProcessPath, Process(SigningTask("Task_2", RunDefaultValidator)));
        var policy = PolicyWithoutSigningAction();
        _app.Write(PolicyPath, policy);
        _app.Write(MetadataPath, """{ "dataTypes": [{ "id": "signatures" """);

        var result = await Migrate();

        Assert.Equal(policy, _app.Read(PolicyPath));
        Assert.Contains(MetadataPath, Assert.Single(result.Todos), StringComparison.Ordinal);
    }

    private const string RunDefaultValidator = "<altinn:runDefaultValidator>true</altinn:runDefaultValidator>";

    /// <summary>
    /// A data type that is app-owned and restricted, with <paramref name="properties"/> after its id and
    /// <paramref name="last"/> at its end.
    /// </summary>
    private static string Configured(string id, string properties, string last = "") =>
        $$"""{ "id": "{{id}}", {{(properties.Length > 0 ? properties + ", " : "")}}"allowedContributors": ["app:owned"], "actionRequiredToRead": "signature-access", "actionRequiredToWrite": "signature-access"{{(last.Length > 0 ? ", " + last : "")}} }""";

    /// <summary>The process with the signing validator as the last line of every signature configuration.</summary>
    private static string WithValidator(string process) =>
        process.Replace(
            "\n          </altinn:signatureConfig>",
            $"\n            {RunDefaultValidator}\n          </altinn:signatureConfig>"
        );

    /// <summary>
    /// A signing task as Studio writes it, which keeps its signatures in <paramref name="signatureDataType"/> and
    /// its signee states in <paramref name="signeeStates"/>, with <paramref name="signatureConfig"/> after them
    /// and <paramref name="after"/> after its signature configuration. It lists the sign and reject actions,
    /// unless <paramref name="actions"/> says otherwise.
    /// </summary>
    private static string SigningTask(
        string id,
        string signatureConfig,
        string? signeeStates = "signeeStates",
        string taskType = "signing",
        string after = "",
        string[]? actions = null,
        string signatureDataType = "signatures"
    )
    {
        var config = new List<string> { $"<altinn:signatureDataType>{signatureDataType}</altinn:signatureDataType>" };
        if (signeeStates is not null)
            config.Add($"<altinn:signeeStatesDataTypeId>{signeeStates}</altinn:signeeStatesDataTypeId>");
        if (signatureConfig.Length > 0)
            config.Add(signatureConfig);

        string[] lines =
        [
            $"    <bpmn:task id=\"{id}\" name=\"{id}\">",
            "      <bpmn:extensionElements>",
            "        <altinn:taskExtension>",
            $"          <altinn:taskType>{taskType}</altinn:taskType>",
            "          <altinn:actions>",
            .. (actions ?? ["sign", "reject"]).Select(action => $"            <altinn:action>{action}</altinn:action>"),
            "          </altinn:actions>",
            "          <altinn:signatureConfig>",
            .. config.Select(line => "            " + line),
            $"          </altinn:signatureConfig>{after}",
            "        </altinn:taskExtension>",
            "      </bpmn:extensionElements>",
            "    </bpmn:task>",
        ];
        return string.Join("\n", lines);
    }

    /// <summary>A policy that grants the service owner what the workflow engine needs, and users read and write.</summary>
    private static string PolicyWithoutSigningAction() => PolicyGranting();

    /// <summary>
    /// <see cref="PolicyWithoutSigningAction"/> with a rule that grants the service owner <paramref name="actions"/>.
    /// </summary>
    private static string PolicyGranting(params string[] actions)
    {
        var rules = new List<string>
        {
            Rule(
                "1",
                AnyOf(AllOf(SubjectRole("dagl"))),
                AnyOf(AllOf(ResourceOrg("ttd"), ResourceApp("myapp"))),
                AnyOf(AllOf(Action("read")), AllOf(Action("write")))
            ),
            Rule(
                "2",
                AnyOf(AllOf(SubjectOrg("ttd"))),
                AnyOf(AllOf(ResourceOrg("ttd"), ResourceApp("myapp"))),
                AnyOf(AllOf(Action("write")), AllOf(Action("complete")))
            ),
        };
        if (actions.Length > 0)
        {
            rules.Add(
                Rule(
                    "3",
                    AnyOf(AllOf(SubjectOrg("ttd"))),
                    AnyOf(AllOf(ResourceOrg("ttd"), ResourceApp("myapp"))),
                    AnyOf([.. actions.Select(action => AllOf(Action(action)))])
                )
            );
        }

        return Policy([.. rules]);
    }
}
