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
    // The signing validator does not run, and the data type's minCount applies in no task.
    [InlineData(
        "",
        "\"minCount\": 1",
        "Set <altinn:runDefaultValidator> in the task's <altinn:signatureConfig> to true,"
    )]
    [InlineData(
        "<altinn:runDefaultValidator>false</altinn:runDefaultValidator>",
        "\"minCount\": 1, \"taskIds\": [\"Task_1\"]",
        "Set <altinn:runDefaultValidator> in the task's <altinn:signatureConfig> to true,"
    )]
    // The signing validator does not run, and there is no minCount.
    [InlineData(
        "",
        "\"minCount\": 0",
        "to true, and minCount on the data type 'signatures' to the number of signatures the task needs,"
    )]
    [InlineData("", "\"maxCount\": 1", "to true, and minCount on the data type 'signatures' to the number of")]
    // The signing validator runs, and has neither a minCount nor signees to require.
    [InlineData(RunDefaultValidator, "\"minCount\": 0", "Set minCount on the data type 'signatures' to the number of")]
    public async Task ReportsASigningTaskThatRequiresNoSignature(string signatureConfig, string properties, string fix)
    {
        _app.Write(ProcessPath, Process(SigningTask("Task_2", signatureConfig, signeeStates: null)));
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        var metadata = Metadata(
            $$"""{ "id": "signatures", "allowedContributors": ["app:owned"], "actionRequiredToRead": "signature-access", "actionRequiredToWrite": "signature-access", {{properties}} }"""
        );
        _app.Write(MetadataPath, metadata);
        var process = _app.Read(ProcessPath);

        var result = await Migrate();

        var todo = Assert.Single(result.Messages);
        Assert.Equal(UpgradeMessageStatus.Todo, todo.Status);
        Assert.StartsWith(
            "Nothing in the configuration of signing task 'Task_2' requires a signature: ",
            todo.Text,
            StringComparison.Ordinal
        );
        Assert.Contains(fix, todo.Text, StringComparison.Ordinal);
        Assert.Contains("unless a validator of the app's own requires the signatures", todo.Text);
        Assert.Equal(metadata, _app.Read(MetadataPath));
        Assert.Equal(process, _app.Read(ProcessPath));
    }

    [Fact]
    public async Task ReportsThatEverySigneeMustSign_WhenTheTaskHasASigneeProvider()
    {
        _app.Write(
            ProcessPath,
            Process(SigningTask("Task_2", "<altinn:signeeProviderId>founders</altinn:signeeProviderId>"))
        );
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(MetadataPath, Metadata(Configured("signatures", ""), Configured("signeeStates", "")));

        var result = await Migrate();

        Assert.EndsWith(
            "to true, which requires every signee to sign, unless a validator of the app's own requires the "
                + "signatures. The upgrade leaves this to you, since the app then rejects instances it accepts today.",
            Assert.Single(result.Todos),
            StringComparison.Ordinal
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
    public async Task DoesNotReportASigningTaskThatRequiresASignature(string signatureConfig, string properties)
    {
        _app.Write(ProcessPath, Process(SigningTask("Task_2", signatureConfig)));
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(MetadataPath, Metadata(Configured("signatures", properties), Configured("signeeStates", "")));

        var result = await Migrate();

        Assert.Empty(result.Messages);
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

    /// <summary>A data type that is app-owned and restricted, with <paramref name="properties"/> after its id.</summary>
    private static string Configured(string id, string properties) =>
        $$"""{ "id": "{{id}}", {{(properties.Length > 0 ? properties + ", " : "")}}"allowedContributors": ["app:owned"], "actionRequiredToRead": "signature-access", "actionRequiredToWrite": "signature-access" }""";

    /// <summary>
    /// A signing task that keeps its signatures in <c>signatures</c> and its signee states in
    /// <paramref name="signeeStates"/>, with <paramref name="signatureConfig"/> after them and
    /// <paramref name="after"/> after its signature configuration.
    /// </summary>
    private static string SigningTask(
        string id,
        string signatureConfig,
        string? signeeStates = "signeeStates",
        string taskType = "signing",
        string after = ""
    )
    {
        var signeeStatesElement = signeeStates is null
            ? ""
            : $"<altinn:signeeStatesDataTypeId>{signeeStates}</altinn:signeeStatesDataTypeId>";
        return $"""
                <bpmn:task id="{id}" name="{id}">
                  <bpmn:extensionElements>
                    <altinn:taskExtension>
                      <altinn:taskType>{taskType}</altinn:taskType>
                      <altinn:signatureConfig><altinn:signatureDataType>signatures</altinn:signatureDataType>{signeeStatesElement}{signatureConfig}</altinn:signatureConfig>{after}
                    </altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:task>
            """;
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
