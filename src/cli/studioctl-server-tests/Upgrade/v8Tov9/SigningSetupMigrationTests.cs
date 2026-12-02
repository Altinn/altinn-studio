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
    // The data type lists the task, so a minCount applies there without the signing validator.
    [InlineData("", "\"taskIds\": [\"Task_2\"], \"minCount\": 0", "\"taskIds\": [\"Task_2\"], \"minCount\": 1")]
    [InlineData("", "\"taskIds\": [\"Task_2\"]", "\"taskIds\": [\"Task_2\"], \"minCount\": 1")]
    // The signing validator runs already, and has no minCount to require.
    [InlineData(RunDefaultValidator, "\"minCount\": 0", "\"minCount\": 1")]
    // An empty signee provider names no provider.
    [InlineData(
        "<altinn:signeeProviderId></altinn:signeeProviderId>",
        "\"taskIds\": [\"Task_2\"]",
        "\"taskIds\": [\"Task_2\"], \"minCount\": 1"
    )]
    public async Task ATaskWithoutASigneeProvider_GetsAMinCountAndNoValidator(
        string signatureConfig,
        string properties,
        string propertiesAfter
    )
    {
        var process = Process(Task("Task_1", "data"), SigningTask("Task_2", signatureConfig));
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(MetadataPath, Metadata(Configured("signatures", "", properties), Configured("signeeStates", "")));

        var result = await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Equal(
            Metadata(Configured("signatures", "", propertiesAfter), Configured("signeeStates", "")),
            _app.Read(MetadataPath)
        );
        var message = Assert.Single(result.Messages);
        Assert.Equal(UpgradeMessageStatus.Warning, message.Status);
        Assert.Equal(
            "Signing task 'Task_2' now requires a signature before the instance can move on: the upgrade set "
                + "minCount to 1 on data type 'signatures' in config/applicationmetadata.json. Change it back if an "
                + "instance is meant to leave the task unsigned.",
            message.Text
        );

        var metadataAfterFirstRun = _app.Read(MetadataPath);
        var second = await Migrate();

        Assert.Empty(second.Messages);
        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Equal(metadataAfterFirstRun, _app.Read(MetadataPath));
    }

    [Theory]
    [InlineData("\"minCount\": 0", "\"minCount\": 1", true)]
    // A minCount that applies in no task: the signing validator makes it apply in this one.
    [InlineData("\"minCount\": 2", "\"minCount\": 2", false)]
    public async Task ATaskWithASigneeProvider_GetsTheValidator_AndATodoToCheckIt(
        string properties,
        string propertiesAfter,
        bool setsMinCount
    )
    {
        var process = Process(SigningTask("Task_2", SigneeProvider));
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(MetadataPath, Metadata(Configured("signatures", properties), Configured("signeeStates", "")));

        var result = await Migrate();

        Assert.Equal(WithValidator(process), _app.Read(ProcessPath));
        Assert.Equal(
            Metadata(Configured("signatures", propertiesAfter), Configured("signeeStates", "")),
            _app.Read(MetadataPath)
        );
        var message = Assert.Single(result.Messages);
        Assert.Equal(UpgradeMessageStatus.Todo, message.Status);
        Assert.Equal(
            "Check signing task 'Task_2': it now requires a signature from every signee that its signee provider "
                + "names, and at least one signature, before the instance can move on. The upgrade added "
                + "<altinn:runDefaultValidator>true</altinn:runDefaultValidator> to its <altinn:signatureConfig> in "
                + "config/process/process.bpmn"
                + (
                    setsMinCount
                        ? " and set minCount to 1 on data type 'signatures' in config/applicationmetadata.json"
                        : ""
                )
                + ". If a validator of the app's own lets the task end with fewer signatures, such as some of the "
                + "signees or without an optional signee, set <altinn:runDefaultValidator> to false to keep that rule.",
            message.Text
        );

        var processAfterFirstRun = _app.Read(ProcessPath);
        var metadataAfterFirstRun = _app.Read(MetadataPath);
        var second = await Migrate();

        Assert.Empty(second.Messages);
        Assert.Equal(processAfterFirstRun, _app.Read(ProcessPath));
        Assert.Equal(metadataAfterFirstRun, _app.Read(MetadataPath));
    }

    [Fact]
    public async Task ATaskWhoseValidatorRunsForASigneeProvider_GetsAMinCount()
    {
        var process = Process(SigningTask("Task_2", RunDefaultValidator + SigneeProvider));
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(MetadataPath, Metadata(Configured("signatures", ""), Configured("signeeStates", "")));

        var result = await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Equal(
            Metadata(Configured("signatures", "", "\"minCount\": 1"), Configured("signeeStates", "")),
            _app.Read(MetadataPath)
        );
        Assert.StartsWith(
            "Signing task 'Task_2' now requires at least one signature, also when its signee provider names no "
                + "signees, before the instance can move on: the upgrade set minCount to 1 on data type 'signatures'",
            Assert.Single(result.Warnings),
            StringComparison.Ordinal
        );
        Assert.Empty(result.Todos);
    }

    [Theory]
    // Without a signee states data type the app reads no signees back.
    [InlineData("", "\"taskIds\": [\"Task_2\"]")]
    public async Task ASigneeProviderWithoutSigneeStates_IsReadAsNoSigneeProvider(
        string signeeStates,
        string properties
    )
    {
        var process = Process(SigningTask("Task_2", SigneeProvider, signeeStates: signeeStates));
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(MetadataPath, Metadata(Configured("signatures", properties)));

        var result = await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Equal(Metadata(Configured("signatures", properties, "\"minCount\": 1")), _app.Read(MetadataPath));
        Assert.StartsWith("Signing task 'Task_2' now requires a signature before", Assert.Single(result.Warnings));
        Assert.Empty(result.Todos);
    }

    [Fact]
    public async Task AddsTheValidatorWhereTheConfigurationIsWritten_OnOneLineOrWithOtherLineEndings()
    {
        var oneLine = $"""
                <bpmn:task id="Task_2">
                  <bpmn:extensionElements>
                    <altinn:taskExtension>
                      <altinn:taskType>signing</altinn:taskType>
                      <altinn:actions><altinn:action>sign</altinn:action></altinn:actions>
                      <altinn:signatureConfig><altinn:signatureDataType>signatures</altinn:signatureDataType><altinn:signeeStatesDataTypeId>signeeStates</altinn:signeeStatesDataTypeId>{SigneeProvider}</altinn:signatureConfig>
                    </altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:task>
            """;
        var process = Process(oneLine, SigningTask("Task_3", SigneeProvider, signatureDataType: "other"))
            .Replace("\n", "\r\n");
        _app.WriteBytes(ProcessPath, [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(process)]);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(
            MetadataPath,
            Metadata(
                Configured("signatures", "\"minCount\": 1"),
                Configured("other", "\"minCount\": 1"),
                Configured("signeeStates", "")
            )
        );

        var result = await Migrate();

        var after = _app.ReadBytes(ProcessPath);
        Assert.Equal(Encoding.UTF8.GetPreamble(), after[..3]);
        Assert.Equal(
            process
                .Replace(
                    $"{SigneeProvider}</altinn:signatureConfig>",
                    $"{SigneeProvider}{RunDefaultValidator}</altinn:signatureConfig>"
                )
                .Replace(
                    "\r\n          </altinn:signatureConfig>",
                    $"\r\n            {RunDefaultValidator}\r\n          </altinn:signatureConfig>"
                ),
            Encoding.UTF8.GetString(after[3..])
        );
        Assert.Equal(2, result.Todos.Count);
        Assert.All(result.Todos, todo => Assert.StartsWith("Check signing task 'Task_", todo));
    }

    [Theory]
    // The first task gets its minCount, which a signature from it then meets in the second.
    [InlineData("\"taskIds\": [\"Task_2\"], \"minCount\": 0", "\"taskIds\": [\"Task_2\"], \"minCount\": 1", null)]
    // The count applies in both, and the second task is not one the upgrade changes.
    [InlineData(
        "\"taskIds\": [\"Task_2\", \"Task_3\"], \"minCount\": 0",
        "\"taskIds\": [\"Task_2\", \"Task_3\"], \"minCount\": 0",
        "would apply in task(s) 'Task_3' as well"
    )]
    // Nothing is missing in either task by itself.
    [InlineData(
        "\"taskIds\": [\"Task_2\", \"Task_3\"], \"minCount\": 1",
        "\"taskIds\": [\"Task_2\", \"Task_3\"], \"minCount\": 1",
        null
    )]
    public async Task ATaskThatKeepsItsSignaturesWhereAnEarlierTaskDoes_GetsATodo(
        string properties,
        string propertiesAfter,
        string? firstTaskLeftBecause
    )
    {
        var process = Process(
            SigningTask("Task_2", "", signeeStates: null),
            SigningTask("Task_3", "", signeeStates: null),
            Flow("Flow_1", "Task_2", "Gateway_1"),
            Flow("Flow_2", "Gateway_1", "Task_3")
        );
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(MetadataPath, Metadata(Configured("signatures", properties)));

        var first = await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Equal(Metadata(Configured("signatures", propertiesAfter)), _app.Read(MetadataPath));
        const string Sharing =
            "Signing task 'Task_3' keeps its signatures in the data type 'signatures', as signing task 'Task_2' "
            + "does, so a signature from 'Task_2' also counts towards the data type's minCount in 'Task_3'. The "
            + "upgrade leaves the task as it is. Give each signing task a signature data type of its own, unless a "
            + "validator of the app's own requires the signatures of 'Task_3'.";
        Assert.Equal(Sharing, first.Todos[^1]);
        if (firstTaskLeftBecause is null)
        {
            Assert.Single(first.Todos);
            Assert.Equal(properties != propertiesAfter ? 1 : 0, first.Warnings.Count);
        }
        else
        {
            Assert.Empty(first.Warnings);
            Assert.Equal(2, first.Todos.Count);
            Assert.StartsWith(
                "Nothing in the configuration of signing task 'Task_2' requires a signature",
                first.Todos[0]
            );
            Assert.Contains(firstTaskLeftBecause, first.Todos[0], StringComparison.Ordinal);
        }

        var metadataAfterFirstRun = _app.Read(MetadataPath);
        var second = await Migrate();

        Assert.Equal(first.Todos, second.Todos);
        Assert.Empty(second.Warnings);
        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Equal(metadataAfterFirstRun, _app.Read(MetadataPath));
    }

    [Fact]
    public async Task TasksThatShareADataTypeWithNoWayFromOneToTheOther_GetTheMinCountOnce()
    {
        var process = Process(
            SigningTask("Task_2", "", signeeStates: null),
            SigningTask("Task_3", "", signeeStates: null),
            Flow("Flow_1", "Task_1", "Task_2"),
            Flow("Flow_2", "Task_1", "Task_3")
        );
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        // Task_gone names no task, so the minCount applies nowhere else.
        _app.Write(
            MetadataPath,
            Metadata(Configured("signatures", "\"taskIds\": [\"Task_2\", \"Task_3\", \"Task_gone\"], \"minCount\": 0"))
        );

        var result = await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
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

    [Theory]
    // A signing task whose signing validator requires the minCount for its signees.
    [InlineData("signees")]
    // A task of another type that the data type's taskIds lists.
    [InlineData("data")]
    public async Task LeavesATask_WhenTheMinCountWouldApplyInATaskTheUpgradeDoesNotChange(string other)
    {
        var otherTask =
            other == "signees" ? SigningTask("Task_3", RunDefaultValidator + SigneeProvider) : Task("Task_3", "data");
        var process = Process(
            SigningTask("Task_2", "", signeeStates: null),
            otherTask,
            Flow("Flow_1", "Task_2", "Task_3")
        );
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        var metadata = Metadata(
            Configured(
                "signatures",
                other == "data" ? "\"taskIds\": [\"Task_2\", \"Task_3\"]" : "\"taskIds\": [\"Task_2\"]"
            ),
            Configured("signeeStates", "")
        );
        _app.Write(MetadataPath, metadata);

        var result = await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Equal(metadata, _app.Read(MetadataPath));
        Assert.Empty(result.Warnings);
        Assert.Equal(
            "Nothing in the configuration of signing task 'Task_2' requires a signature: the data type 'signatures' "
                + "has no minCount above 0. The upgrade leaves it as it is, since a minCount on the data type "
                + "'signatures' would apply in task(s) 'Task_3' as well. Set minCount on the data type 'signatures' to "
                + "the number of signatures the task needs, unless a validator of the app's own requires the "
                + "signatures.",
            result.Todos[0]
        );
        Assert.Equal(other == "signees" ? 2 : 1, result.Todos.Count);
    }

    [Theory]
    [InlineData("\"minCount\": 0", "\"minCount\": 1", "\"taskIds\": [\"Task_2\"]", true)]
    [InlineData("", "", "\"taskIds\": [\"Task_2\"], \"minCount\": 1", true)]
    [InlineData("\"minCount\": 1", "\"minCount\": 1", "\"taskIds\": [\"Task_2\"]", false)]
    // An empty list binds the data type to no task, as none does.
    [InlineData("\"taskIds\": [], \"minCount\": 2", "\"taskIds\": [\"Task_2\"], \"minCount\": 2", "", false)]
    [InlineData("\"taskIds\": null", "\"taskIds\": [\"Task_2\"]", "\"minCount\": 1", true)]
    public async Task ADataTypeWithoutTaskIds_GetsTheTaskAsItsTaskIds(
        string properties,
        string propertiesAfter,
        string added,
        bool setsMinCount
    )
    {
        var process = Process(Task("Task_1", "data"), SigningTask("Task_2", "", signeeStates: null));
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(MetadataPath, Metadata(Configured("signatures", properties)));

        var result = await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Equal(Metadata(Configured("signatures", propertiesAfter, added)), _app.Read(MetadataPath));
        var message = Assert.Single(result.Messages);
        Assert.Equal(UpgradeMessageStatus.Warning, message.Status);
        Assert.Equal(
            "Signing task 'Task_2' now requires a signature before the instance can move on: the upgrade set "
                + $"taskIds to [\"Task_2\"]{(setsMinCount ? " and minCount to 1" : "")} on data type 'signatures' in "
                + "config/applicationmetadata.json. A data type's minCount and maxCount apply in the tasks that its "
                + "taskIds lists, and its data can change in those tasks only. Change it back if an instance is "
                + "meant to leave the task unsigned.",
            message.Text
        );

        var metadataAfterFirstRun = _app.Read(MetadataPath);
        var second = await Migrate();

        Assert.Empty(second.Messages);
        Assert.Equal(metadataAfterFirstRun, _app.Read(MetadataPath));
    }

    [Fact]
    public async Task ADataTypeWithoutTaskIds_GetsEverySigningTaskThatUsesIt()
    {
        var process = Process(
            SigningTask("Task_2", "", signeeStates: null),
            SigningTask("Task_3", "", signeeStates: null),
            Flow("Flow_1", "Task_1", "Task_2"),
            Flow("Flow_2", "Task_1", "Task_3")
        );
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(MetadataPath, Metadata(Configured("signatures", "")));

        var result = await Migrate();

        Assert.Equal(
            Metadata(Configured("signatures", "", "\"taskIds\": [\"Task_2\", \"Task_3\"], \"minCount\": 1")),
            _app.Read(MetadataPath)
        );
        Assert.Equal(2, result.Warnings.Count);
        Assert.Empty(result.Todos);
    }

    [Fact]
    public async Task LeavesADataTypeWithoutTaskIds_WhenASigningTaskTheUpgradeDoesNotChangeUsesItToo()
    {
        var process = Process(
            SigningTask("Task_2", "", signeeStates: null),
            SigningTask("Task_3", RunDefaultValidator + SigneeProvider),
            Flow("Flow_1", "Task_1", "Task_2"),
            Flow("Flow_2", "Task_1", "Task_3")
        );
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        var metadata = Metadata(Configured("signatures", "\"minCount\": 1"), Configured("signeeStates", ""));
        _app.Write(MetadataPath, metadata);

        var result = await Migrate();

        Assert.Equal(metadata, _app.Read(MetadataPath));
        var todo = Assert.Single(result.Messages);
        Assert.Equal(UpgradeMessageStatus.Todo, todo.Status);
        Assert.Contains(
            "since the data type 'signatures' has no taskIds, and signing task(s) 'Task_3' use it as well: taskIds "
                + "would have to list them too, and the minCount would then apply in them. Add the task to the data "
                + "type's taskIds, unless",
            todo.Text,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task LeavesATaskWithoutASigneeProvider_WhenItsDataTypeListsOtherTasksOnly()
    {
        var process = Process(Task("Task_1", "data"), SigningTask("Task_2", "", signeeStates: null));
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        var metadata = Metadata(Configured("signatures", "\"minCount\": 1, \"taskIds\": [\"Task_1\"]"));
        _app.Write(MetadataPath, metadata);

        var result = await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Equal(metadata, _app.Read(MetadataPath));
        var todo = Assert.Single(result.Messages);
        Assert.Equal(UpgradeMessageStatus.Todo, todo.Status);
        Assert.Equal(
            "Nothing in the configuration of signing task 'Task_2' requires a signature: the minCount of the data "
                + "type 'signatures' applies in a task only when the data type's taskIds lists the task or "
                + "<altinn:runDefaultValidator> in the task's <altinn:signatureConfig> is true. The upgrade leaves it "
                + "as it is, since the taskIds of the data type 'signatures' do not list the task, and the upgrade "
                + "sets taskIds only on a data type that has none. Add the task to the data type's taskIds, unless a "
                + "validator of the app's own requires the signatures.",
            todo.Text
        );
    }

    [Theory]
    // Reject leaves the task without its validation, so the task gets a minCount as well.
    [InlineData("reject", 1)]
    [InlineData("reject,confirm", 0)]
    public async Task ATaskThatDoesNotListSign_GetsASignatureDataTypeOfItsOwn_WhenItSharesOne(
        string actions,
        int minCount
    )
    {
        string process(string ownDataType) =>
            Process(
                SigningTask("Task_2", "", signeeStates: null),
                SigningTask(
                    "Task_3",
                    "",
                    signeeStates: null,
                    actions: actions.Split(','),
                    signatureDataType: ownDataType
                ),
                Flow("Flow_1", "Task_2", "Gateway_1"),
                Flow("Flow_2", "Gateway_1", "Task_3"),
                Flow("Flow_3", "Task_3", "Task_2")
            );
        _app.Write(ProcessPath, process("signatures"));
        _app.Write(PolicyPath, PolicyGranting("custom"));
        _app.Write(
            MetadataPath,
            Metadata(
                """{ "id": "signatures", "taskIds": ["Task_2"], "allowedContributors": ["app:owned"], "actionRequiredToRead": "custom", "actionRequiredToWrite": "custom" }""",
                Configured("signatures-Task_3", "")
            )
        );

        var first = await Migrate();

        Assert.Equal(process("signatures-Task_3-2"), _app.Read(ProcessPath));
        Assert.Equal(
            Metadata(
                """{ "id": "signatures", "taskIds": ["Task_2"], "allowedContributors": ["app:owned"], "actionRequiredToRead": "custom", "actionRequiredToWrite": "custom", "minCount": 1 }""",
                $$"""{ "id": "signatures-Task_3-2", "allowedContentTypes": ["application/json"], "allowedContributors": ["app:owned"], "actionRequiredToRead": "custom", "actionRequiredToWrite": "custom", "taskIds": ["Task_3"], "maxCount": 1, "minCount": {{minCount}} }""",
                Configured("signatures-Task_3", "")
            ),
            _app.Read(MetadataPath)
        );
        Assert.Equal(
            "Signing task 'Task_3' kept its signatures in the data type 'signatures', as signing task 'Task_2' does, "
                + "and a data type counts its signatures whatever task they were made in. The task does not list the "
                + "sign action, so the upgrade gave it a signature data type of its own: it added the data type "
                + "'signatures-Task_3-2' to config/applicationmetadata.json and named it in "
                + "<altinn:signatureDataType> of the task in config/process/process.bpmn.",
            first.Warnings[0]
        );
        Assert.StartsWith("Signing task 'Task_2' now requires a signature", first.Warnings[1]);
        if (minCount == 1)
        {
            Assert.Equal(
                "Signing task 'Task_3' now requires a signature before the instance can move on: the upgrade set "
                    + "minCount to 1 on data type 'signatures-Task_3-2' in config/applicationmetadata.json. The task "
                    + "lists only the reject action, which needs no signature. Change it back if an instance is "
                    + "meant to leave the task unsigned.",
                first.Warnings[2]
            );
            Assert.Empty(first.Todos);
        }
        else
        {
            Assert.Equal(2, first.Warnings.Count);
            Assert.Contains("since the task does not list the sign action", Assert.Single(first.Todos));
        }

        var processAfterFirstRun = _app.Read(ProcessPath);
        var metadataAfterFirstRun = _app.Read(MetadataPath);
        var second = await Migrate();

        Assert.Empty(second.Warnings);
        Assert.Equal(first.Todos, second.Todos);
        Assert.Equal(processAfterFirstRun, _app.Read(ProcessPath));
        Assert.Equal(metadataAfterFirstRun, _app.Read(MetadataPath));
    }

    [Fact]
    public async Task LeavesASharedSignatureDataType_WhenTheProcessCannotBeChangedSafely()
    {
        var process = Process(
            SigningTask("Task_2", "", signeeStates: null),
            SigningTask(
                "Task_3",
                "",
                signeeStates: null,
                actions: ["reject"],
                signatureDataType: "<![CDATA[signatures]]>"
            ),
            Flow("Flow_1", "Task_2", "Task_3")
        );
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(MetadataPath, Metadata(Configured("signatures", "\"taskIds\": [\"Task_2\"]")));

        var result = await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Equal(
            Metadata(Configured("signatures", "\"taskIds\": [\"Task_2\"]", "\"minCount\": 1")),
            _app.Read(MetadataPath)
        );
        Assert.StartsWith(
            "Signing task 'Task_3' keeps its signatures in the data type 'signatures', as signing task 'Task_2' does",
            Assert.Single(result.Todos)
        );
    }

    [Fact]
    public async Task ATaskThatListsOnlyReject_GetsAMinCount()
    {
        var process = Process(SigningTask("Task_2", "", signeeStates: null, actions: ["reject"]));
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(MetadataPath, Metadata(Configured("signatures", "\"taskIds\": [\"Task_2\"], \"minCount\": 0")));

        var result = await Migrate();

        Assert.Equal(
            Metadata(Configured("signatures", "\"taskIds\": [\"Task_2\"], \"minCount\": 1")),
            _app.Read(MetadataPath)
        );
        Assert.Contains(
            "The task lists only the reject action, which needs no signature.",
            Assert.Single(result.Warnings),
            StringComparison.Ordinal
        );
        Assert.Empty(result.Todos);
    }

    [Fact]
    public async Task LeavesATaskThatDoesNotListTheSignAction()
    {
        var process = Process(SigningTask("Task_2", "", signeeStates: null, actions: ["reject", "Sign"]));
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        var metadata = Metadata(Configured("signatures", "\"taskIds\": [\"Task_2\"], \"minCount\": 0"));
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
            SigningTask("Task_2", $"<altinn:runDefaultValidator>{value}</altinn:runDefaultValidator>" + SigneeProvider)
        );
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        var metadata = Metadata(Configured("signatures", "\"minCount\": 1"), Configured("signeeStates", ""));
        _app.Write(MetadataPath, metadata);

        var result = await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Equal(metadata, _app.Read(MetadataPath));
        var todo = Assert.Single(result.Messages);
        Assert.Equal(UpgradeMessageStatus.Todo, todo.Status);
        Assert.Contains(
            "since <altinn:runDefaultValidator> is written out as false. Set <altinn:runDefaultValidator> in "
                + "the task's <altinn:signatureConfig> to true, which requires every signee to sign, unless a "
                + "validator of the app's own requires the signatures.",
            todo.Text,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task LeavesBothFiles_WhenTheValidatorCannotBeAddedSafely()
    {
        // The first closing tag after the configuration opens is inside a comment.
        var process = Process(
            SigningTask("Task_2", "<!-- </altinn:signatureConfig> -->" + SigneeProvider),
            SigningTask("Task_3", "", signeeStates: null, signatureDataType: "other")
        );
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        var metadata = Metadata(
            Configured("signatures", "\"minCount\": 0"),
            Configured("other", "\"taskIds\": [\"Task_3\"], \"minCount\": 0"),
            Configured("signeeStates", "")
        );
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
    [InlineData(RunDefaultValidator + SigneeProvider, "\"minCount\": 1")]
    // Configuration the app cannot read is for the build checks to report.
    [InlineData("<altinn:runDefaultValidator>yes</altinn:runDefaultValidator>", "\"minCount\": 0")]
    [InlineData("<altinn:runDefaultValidator></altinn:runDefaultValidator>", "\"minCount\": 0")]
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

    [Theory]
    [InlineData("nope", "signeeStates", "signatureDataType")]
    [InlineData("signatures", "nope", "signeeStatesDataTypeId")]
    public async Task ATaskThatNamesADataTypeTheAppDoesNotHave_GetsATodo(
        string signatureDataType,
        string signeeStates,
        string setting
    )
    {
        _app.Write(
            ProcessPath,
            Process(
                SigningTask(
                    "Task_2",
                    RunDefaultValidator,
                    signeeStates: signeeStates,
                    signatureDataType: signatureDataType
                )
            )
        );
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        var metadata = Metadata(Configured("signatures", "\"minCount\": 1"), Configured("signeeStates", ""));
        _app.Write(MetadataPath, metadata);

        var result = await Migrate();

        Assert.Equal(metadata, _app.Read(MetadataPath));
        var todo = Assert.Single(result.Messages);
        Assert.Equal(UpgradeMessageStatus.Todo, todo.Status);
        Assert.Equal(
            $"Signing task 'Task_2' names the data type 'nope' in <altinn:{setting}>, and "
                + "config/applicationmetadata.json has no data type with that id, so the upgrade could not set it up. "
                + "Add the data type with allowedContributors of [\"app:owned\"], and with actionRequiredToRead and "
                + "actionRequiredToWrite of an action that policy.xml grants to the service owner only.",
            todo.Text
        );
    }

    [Theory]
    [InlineData("signature-access", "")]
    [InlineData("read", "\"actionRequiredToRead\": \"read\", \"actionRequiredToWrite\": \"read\", ")]
    public async Task ActionThatARuleCanGrantToOthers_GetsATodoThatNamesTheRule(string action, string actions)
    {
        _app.Write(ProcessPath, Process(SigningTask("Task_2", RunDefaultValidator, signeeStates: null)));
        var policy = Policy(
            Rule(
                "1",
                AnyOf(AllOf(SubjectRole("dagl"))),
                AnyOf(AllOf(ResourceOrg("ttd"), ResourceApp("myapp"), ResourceTask("Task_2"))),
                AnyOf(AllOf(Action(action)), AllOf(Action("sign")))
            ),
            Rule(
                "2",
                AnyOf(AllOf(SubjectOrg("ttd"))),
                AnyOf(AllOf(ResourceOrg("ttd"), ResourceApp("myapp"))),
                AnyOf(AllOf(Action(action)))
            ),
            Rule(
                "3",
                AnyOf(AllOf(SubjectRole("dagl"))),
                AnyOf(AllOf(ResourceOrg("ttd"), ResourceApp("another-app"))),
                AnyOf(AllOf(Action(action)))
            ),
            Rule("4", AnyOf(AllOf(ResourceOrg("ttd"), ResourceApp("myapp"))))
        );
        _app.Write(PolicyPath, policy);
        _app.Write(
            MetadataPath,
            "{ \"id\": \"ttd/myapp\", \"dataTypes\": [{ \"id\": \"signatures\", \"allowedContributors\": [\"app:owned\"], "
                + actions
                + "\"minCount\": 1 }] }"
        );

        var result = await Migrate();

        Assert.Equal(policy, _app.Read(PolicyPath));
        Assert.Equal(
            "In policy.xml, rule(s) 'urn:altinn:example:ruleid:1', 'urn:altinn:example:ruleid:4' can grant the "
                + $"action '{action}' on ttd/myapp to others than the app owner 'ttd'. The data types a signing task "
                + "keeps its signatures and signee states in require the action, which keeps that data to the app "
                + "when the policy grants the action to the service owner only. Name an action of their own in "
                + "actionRequiredToRead and actionRequiredToWrite of those data types, or take the action out of the "
                + "rule(s).",
            Assert.Single(result.Todos)
        );
    }

    [Fact]
    public async Task MetadataWithCommentsAndAnOrgThatIsNotText_StillNamesTheAppInTheInsertedRule()
    {
        _app.Write(ProcessPath, Process(SigningTask("Task_2", RunDefaultValidator, signeeStates: null)));
        // The first org and app the policy names are another app's.
        _app.Write(
            PolicyPath,
            Policy(
                Rule(
                    "1",
                    AnyOf(AllOf(SubjectOrg("brg"))),
                    AnyOf(AllOf(ResourceOrg("brg"), ResourceApp("their-app"))),
                    AnyOf(AllOf(Action("read")))
                )
            )
        );
        _app.Write(
            MetadataPath,
            """
            {
              // The app
              "id": "ttd/myapp",
              "org": 5,
              "dataTypes": [{ "id": "signatures", "allowedContributors": ["app:owned"], "actionRequiredToRead": "signature-access", "actionRequiredToWrite": "signature-access", "minCount": 1 }],
            }
            """
        );

        var result = await Migrate();

        Assert.Contains(
            "[signature-access] on ttd/myapp",
            Assert.Single(result.Messages).Text,
            StringComparison.Ordinal
        );
        Assert.Contains("grants the app owner ttd the action(s) signature-access on ttd/myapp", _app.Read(PolicyPath));
    }

    [Fact]
    public async Task PolicyThatCannotBeWritten_GetsATodoThatNamesTheActions()
    {
        if (Environment.IsPrivilegedProcess)
            Assert.Skip("A privileged process can write a read-only file.");

        _app.Write(ProcessPath, Process(SigningTask("Task_2", RunDefaultValidator)));
        var policy = PolicyWithoutSigningAction();
        var policyFile = _app.Write(PolicyPath, policy);
        _app.Write(MetadataPath, Metadata("""{ "id": "signatures", "minCount": 1 }""", """{ "id": "signeeStates" }"""));
        File.SetAttributes(policyFile, FileAttributes.ReadOnly);
        try
        {
            var result = await Migrate();

            Assert.Equal(policy, _app.Read(PolicyPath));
            Assert.Contains("\"actionRequiredToRead\": \"signature-access\"", _app.Read(MetadataPath));
            Assert.Equal(
                "Grant the app owner 'ttd' the action(s) [signature-access] on ttd/myapp in policy.xml by hand, which "
                    + "the app needs to read and write the signatures and signee states of its signing tasks.",
                Assert.Single(result.Todos)
            );
            Assert.Contains(result.Warnings, w => w.StartsWith("Could not write policy.xml", StringComparison.Ordinal));
        }
        finally
        {
            File.SetAttributes(policyFile, FileAttributes.Normal);
        }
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
    private const string SigneeProvider = "<altinn:signeeProviderId>founders</altinn:signeeProviderId>";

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
