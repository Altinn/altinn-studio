using System.Text;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using static Studioctl.Tests.Upgrade.PolicyText;

namespace Studioctl.Tests.Upgrade;

public sealed class SigningSetupTests
{
    private const string MetadataPath = AppPaths.Metadata;
    private const string ProcessPath = AppPaths.Process;
    private const string PolicyPath = AppPaths.Policy;
    private const string EqualFunction = "urn:oasis:names:tc:xacml:1.0:function:string-equal";
    private const string EqualIgnoreCaseFunction = "urn:oasis:names:tc:xacml:3.0:function:string-equal-ignore-case";

    private readonly Files _app = new();

    private async Task<Result> Migrate()
    {
        var run = await UpgradeRun.Of(_app.ToApp(), new SigningSetup());
        _app.Take(run);
        return new Result(run);
    }

    // The files of the app, which a run leaves as the upgrade left them.
    private sealed class Files
    {
        private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);

        public void Write(string path, string text) => _files[path] = Encoding.UTF8.GetBytes(text);

        public void WriteBytes(string path, byte[] bytes) => _files[path] = bytes;

        public string Read(string path) => Encoding.UTF8.GetString(_files[path]);

        public byte[] ReadBytes(string path) => _files[path];

        public TestApp ToApp() =>
            _files.Aggregate(TestApp.Empty(), (app, file) => app.WithFile(file.Key, file.Value.AsSpan()));

        public void Take(UpgradeRun run)
        {
            foreach (var path in _files.Keys.ToList())
                _files[path] = run.Bytes(path);
        }
    }

    private sealed record Message(string Text, string Status);

    // What a run said: what it changed, what it left to a person, and everything.
    private sealed class Result(UpgradeRun run)
    {
        public IReadOnlyList<Finding> Findings { get; } = [.. run.Step("app.signingSetup").Findings];

        public IReadOnlyList<string> Changes => Of(FindingKind.Changed, FindingKind.Info);

        public IReadOnlyList<string> Todos => Of(FindingKind.Manual);

        public IReadOnlyList<Message> Messages =>
            [
                .. Findings.Select(finding => new Message(
                    finding.Message,
                    finding.Kind switch
                    {
                        FindingKind.Manual => "TODO",
                        FindingKind.Changed => "CHANGED",
                        FindingKind.Info => "INFO",
                        _ => finding.Kind.ToString(),
                    }
                )),
            ];

        private List<string> Of(params FindingKind[] kinds) =>
            [.. Findings.Where(finding => kinds.Contains(finding.Kind)).Select(finding => finding.Message)];
    }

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
            result.Changes,
            actions =>
                Assert.StartsWith(
                    """Set actionRequiredToRead and actionRequiredToWrite to "signature-access" on data type 'signatures' in """,
                    actions,
                    StringComparison.Ordinal
                ),
            appOwned =>
            {
                Assert.StartsWith(
                    """Set allowedContributors to ["app:owned"] on data type 'signeeStates' in """,
                    appOwned,
                    StringComparison.Ordinal
                );
                Assert.Contains("leaves writing them to the app", appOwned, StringComparison.Ordinal);
            },
            actions =>
            {
                Assert.StartsWith(
                    """Set actionRequiredToRead and actionRequiredToWrite to "signature-access" on data type 'signeeStates' in """,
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
        Assert.Empty(result.Todos);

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

    [Theory]
    // "Signing" is not the task type the app matches.
    [InlineData("Signing")]
    [InlineData("data")]
    public async Task ATaskOfAnotherTypeWithASignatureConfiguration_GetsItsSignatureDataTypeSetUpAndNothingElse(
        string taskType
    )
    {
        var process = Process(Task("Task_1", "data"), SigningTask("Task_2", "", taskType: taskType));
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyWithoutSigningAction());
        _app.Write(MetadataPath, Metadata("""{ "id": "signatures" }""", """{ "id": "signeeStates" }"""));

        var result = await Migrate();

        Assert.Equal(
            Metadata(
                """{ "id": "signatures", "allowedContributors": ["app:owned"], "actionRequiredToRead": "signature-access", "actionRequiredToWrite": "signature-access" }""",
                """{ "id": "signeeStates" }"""
            ),
            _app.Read(MetadataPath)
        );
        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Contains(
            "<xacml:AttributeValue DataType=\"http://www.w3.org/2001/XMLSchema#string\">signature-access<",
            _app.Read(PolicyPath),
            StringComparison.Ordinal
        );
        Assert.Empty(result.Todos);
        Assert.Contains(
            "Task 'Task_2' is not a signing task and has a <altinn:signatureConfig>, so the sign action stores "
                + "signatures in the data type 'signatures' there too. The upgrade treats that data type as it does "
                + "the signature data type of a signing task.",
            result.Messages.Select(message => message.Text)
        );
    }

    [Fact]
    public async Task ATaskOfAnotherTypeThatNamesASignatureDataTypeTheMetadataLacks_GetsATodo()
    {
        _app.Write(
            ProcessPath,
            Process(SigningTask("Task_2", "", signeeStates: null, taskType: "data", signatureDataType: "nope"))
        );
        var policy = PolicyWithoutSigningAction();
        _app.Write(PolicyPath, policy);
        var metadata = Metadata("""{ "id": "signatures" }""");
        _app.Write(MetadataPath, metadata);

        var result = await Migrate();

        Assert.Equal(metadata, _app.Read(MetadataPath));
        Assert.Equal(policy, _app.Read(PolicyPath));
        Assert.Equal(
            "Task 'Task_2' names the data type 'nope' in <altinn:signatureDataType>, and "
                + "App/config/applicationmetadata.json has no data type with that id, so the upgrade could not set it up. "
                + "Add the data type with allowedContributors of [\"app:owned\"], and with actionRequiredToRead and "
                + "actionRequiredToWrite of an action that the policy grants to the service owner only.",
            Assert.Single(result.Messages).Text
        );
    }

    [Fact]
    public async Task LeavesAnAppWithoutASignatureConfigurationAlone()
    {
        // The data types share their ids with the ones a signing task would name.
        _app.Write(ProcessPath, Process(Task("Task_1", "data"), Task("Task_2", "signing")));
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
            result.Changes,
            actions =>
                Assert.StartsWith(
                    """Set actionRequiredToWrite to "signature-access" on data type 'signatures' in """,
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
        Assert.StartsWith("Set actionRequiredToRead to ", Assert.Single(result.Changes), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReplacesWhatAContributorListHolds()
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
                  "allowedContributors": ["app:owned"],
                  "actionRequiredToRead": "signature-access",
                  "actionRequiredToWrite": "signature-access",
                  "minCount": 1
                }
              ]
            }
            """,
            _app.Read(MetadataPath)
        );
        Assert.Contains("'signatures'", Assert.Single(result.Changes), StringComparison.Ordinal);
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
        Assert.Single(result.Changes);
    }

    [Theory]
    [InlineData(""" "allowedContributers": ["org:ttd"], "allowedContributors": ["app:owned"],""")]
    [InlineData(""" "allowedContributers": ["org:ttd"], "allowedContributors": ["org:ttd", "org:nav"],""")]
    public async Task ReplacesTheListV8Reads_WhenTheAppStillUsesIt(string lists)
    {
        // The step that renames the list leaves a data type whose two lists differ to a person, and the app uses
        // the one v8 reads when it lists anyone.
        _app.Write(ProcessPath, Process(SigningTask("Task_2", RunDefaultValidator, signeeStates: null)));
        _app.Write(PolicyPath, PolicyGranting("read"));
        const string metadata =
            """{ "dataTypes": [{ "id": "signatures",LISTS "actionRequiredToRead": "read", "actionRequiredToWrite": "read", "minCount": 1 }] }""";
        _app.Write(MetadataPath, metadata.Replace("LISTS", lists));

        var result = await Migrate();

        Assert.Equal(metadata.Replace("LISTS", """ "allowedContributors": ["app:owned"],"""), _app.Read(MetadataPath));
        var change = Assert.Single(result.Changes);
        Assert.StartsWith("""Set allowedContributors to ["app:owned"] on data type 'signatures' in """, change);
        Assert.Contains(", and removed its allowedContributers. ", change, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LeavesADataTypeThatTheListV8ReadsMakesAppOwned()
    {
        _app.Write(ProcessPath, Process(SigningTask("Task_2", RunDefaultValidator, signeeStates: null)));
        _app.Write(PolicyPath, PolicyGranting("read"));
        const string metadata =
            """{ "dataTypes": [{ "id": "signatures", "allowedContributers": ["app:owned"], "allowedContributors": ["org:ttd"], "actionRequiredToRead": "read", "actionRequiredToWrite": "read", "minCount": 1 }] }""";
        _app.Write(MetadataPath, metadata);

        var result = await Migrate();

        Assert.Equal(metadata, _app.Read(MetadataPath));
        Assert.Empty(result.Changes);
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
    public async Task ChangesOnlyTheFirstDataTypeWithAnId()
    {
        _app.Write(ProcessPath, Process(SigningTask("Task_2", RunDefaultValidator, signeeStates: null)));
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
        Assert.Equal(4, result.Changes.Count);
        Assert.DoesNotContain(result.Changes, w => w.Contains("Added rule", StringComparison.Ordinal));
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
            Assert.Contains("the action(s) [signature-access] on ttd/myapp", Assert.Single(result.Changes));
            Assert.Contains(">signature-access<", _app.Read(PolicyPath), StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(result.Changes);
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

        Assert.Contains("the action(s) [Restricted] on ttd/myapp", Assert.Single(result.Changes));
        Assert.True(Assert.Single(result.Findings, f => f.Code == "signing.addedOwnerGrant").NeedsReview);
    }

    [Fact]
    public async Task TargetOfThePolicyItself_IsNotRead()
    {
        // The platform decides from the rules alone, so the rule grants the action whatever this Target names.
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
        Assert.Empty(result.Todos);
        Assert.DoesNotContain(result.Changes, w => w.Contains("Added rule", StringComparison.Ordinal));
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
            "the action(s) [complete] on ttd/myapp in any task",
            Assert.Single(result.Changes),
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
        Assert.Contains("rules that deny", todo, StringComparison.Ordinal);
        Assert.Contains("[signature-access]", todo, StringComparison.Ordinal);
        Assert.Contains("signatures and signee states", todo, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PolicyWithADenyRule_StillNamesARuleThatCanGrantTheActionToOthers()
    {
        _app.Write(ProcessPath, Process(SigningTask("Task_2", RunDefaultValidator, signeeStates: null)));
        var policy = Policy(
                Rule(
                    "1",
                    AnyOf(AllOf(SubjectRole("dagl"))),
                    AnyOf(AllOf(ResourceOrg("ttd"), ResourceApp("myapp"))),
                    AnyOf(AllOf(Action("signature-access")))
                )
            )
            .Replace(
                "</xacml:Policy>",
                "  <xacml:Rule RuleId=\"urn:altinn:example:ruleid:9\" Effect=\"Deny\" />\n</xacml:Policy>"
            );
        _app.Write(PolicyPath, policy);
        _app.Write(MetadataPath, Metadata(Configured("signatures", "\"minCount\": 1")));

        var result = await Migrate();

        Assert.Equal(policy, _app.Read(PolicyPath));
        Assert.Collection(
            result.Todos,
            deny => Assert.Contains("rules that deny", deny, StringComparison.Ordinal),
            others =>
                Assert.StartsWith(
                    "In App/config/authorization/policy.xml, rule(s) 'urn:altinn:example:ruleid:1' can grant the action 'signature-access'",
                    others
                )
        );
    }

    [Fact]
    public async Task RuleThatNamesTheAppAsWrittenOut_CountsBesideRulesThatUseThePlaceholders()
    {
        _app.Write(ProcessPath, Process(SigningTask("Task_2", RunDefaultValidator, signeeStates: null)));
        var policy = Policy(
            Rule(
                "1",
                AnyOf(AllOf(SubjectOrg("[ORG]"))),
                AnyOf(AllOf(ResourceOrg("[ORG]"), ResourceApp("[APP]"))),
                AnyOf(AllOf(Action("signature-access")))
            ),
            Rule(
                "2",
                AnyOf(AllOf(SubjectRole("dagl"))),
                AnyOf(AllOf(ResourceOrg("ttd"), ResourceApp("myapp"))),
                AnyOf(AllOf(Action("signature-access")))
            ),
            Rule(
                "3",
                AnyOf(AllOf(SubjectOrg("ttd"))),
                AnyOf(AllOf(ResourceOrg("ttd"), ResourceApp("myapp"))),
                AnyOf(AllOf(Action("signature-access")))
            )
        );
        _app.Write(PolicyPath, policy);
        _app.Write(MetadataPath, Metadata(Configured("signatures", "\"minCount\": 1")));

        var result = await Migrate();

        Assert.Equal(policy, _app.Read(PolicyPath));
        Assert.StartsWith(
            "In App/config/authorization/policy.xml, rule(s) 'urn:altinn:example:ruleid:2' can grant the action 'signature-access' on "
                + "[ORG]/[APP] to others than the service owner [ORG].",
            Assert.Single(result.Messages).Text
        );
    }

    [Theory]
    // The platform reads the subject of one AllOf with the action of another.
    [InlineData("an AllOf that holds both subject and action")]
    // The platform takes any AllOf of a category, whichever AnyOf it is in.
    [InlineData("the subject in two AnyOfs")]
    public async Task RuleThatGrantsOthersTheActionAsThePlatformReadsIt_GetsATodoThatNamesTheRule(string shape)
    {
        _app.Write(ProcessPath, Process(SigningTask("Task_2", RunDefaultValidator, signeeStates: null)));
        var resource = AnyOf(AllOf(ResourceOrg("ttd"), ResourceApp("myapp")));
        var rule = shape switch
        {
            "an AllOf that holds both subject and action" => Rule(
                "1",
                AnyOf(AllOf(SubjectOrg("ttd"), Action("signature-access")), AllOf(SubjectRole("dagl"), Action("read"))),
                resource
            ),
            _ => Rule(
                "1",
                AnyOf(AllOf(SubjectOrg("ttd"))),
                AnyOf(AllOf(SubjectRole("dagl"))),
                resource,
                AnyOf(AllOf(Action("signature-access")))
            ),
        };
        var owner = Rule("2", AnyOf(AllOf(SubjectOrg("ttd"))), resource, AnyOf(AllOf(Action("signature-access"))));
        var policy = Policy(rule, owner);
        _app.Write(PolicyPath, policy);
        _app.Write(MetadataPath, Metadata(Configured("signatures", "\"minCount\": 1")));

        var result = await Migrate();

        Assert.Equal(policy, _app.Read(PolicyPath));
        Assert.StartsWith(
            "In App/config/authorization/policy.xml, rule(s) 'urn:altinn:example:ruleid:1' can grant the action 'signature-access' on "
                + "ttd/myapp to others than the service owner ttd.",
            Assert.Single(result.Messages).Text
        );
    }

    [Fact]
    public async Task RuleForOthersThatNamesTheAppByALowerCasePlaceholder_GetsATodoThatNamesTheRule()
    {
        _app.Write(ProcessPath, Process(SigningTask("Task_2", RunDefaultValidator, signeeStates: null)));
        var policy = Policy(
            Rule(
                "1",
                AnyOf(AllOf(SubjectOrg("[ORG]"))),
                AnyOf(AllOf(ResourceOrg("[ORG]"), ResourceApp("[APP]"))),
                AnyOf(AllOf(Action("signature-access")))
            ),
            // The app owner by the placeholder in lower case, which rules out everyone else.
            Rule(
                "3",
                AnyOf(AllOf(SubjectOrg("[org]"))),
                AnyOf(AllOf(ResourceOrg("[org]"), ResourceApp("[app]"))),
                AnyOf(AllOf(Action("signature-access")))
            ),
            Rule(
                "2",
                AnyOf(AllOf(SubjectRole("dagl"))),
                AnyOf(AllOf(ResourceOrg("[org]"), ResourceApp("[app]"))),
                AnyOf(AllOf(Action("signature-access")))
            )
        );
        _app.Write(PolicyPath, policy);
        _app.Write(MetadataPath, Metadata(Configured("signatures", "\"minCount\": 1")));

        var result = await Migrate();

        Assert.Equal(policy, _app.Read(PolicyPath));
        Assert.StartsWith(
            "In App/config/authorization/policy.xml, rule(s) 'urn:altinn:example:ruleid:2' can grant the action 'signature-access' on "
                + "[ORG]/[APP] to others than the service owner [ORG].",
            Assert.Single(result.Messages).Text
        );
    }

    [Fact]
    public async Task RuleThatNamesTheAppOwnerWithAFunctionTheUpgradeDoesNotKnow_GetsATodoThatNamesTheRule()
    {
        _app.Write(ProcessPath, Process(SigningTask("Task_2", RunDefaultValidator, signeeStates: null)));
        var policy = Policy(
            Rule(
                "1",
                AnyOf(AllOf(SubjectOrg("ttd"))),
                AnyOf(AllOf(ResourceOrg("ttd"), ResourceApp("myapp"))),
                AnyOf(AllOf(Action("signature-access")))
            ),
            Rule(
                "2",
                AnyOf(
                    AllOf(
                        Match(
                            "urn:oasis:names:tc:xacml:1.0:function:string-regexp-match",
                            "ttd",
                            "urn:altinn:org",
                            "urn:oasis:names:tc:xacml:1.0:subject-category:access-subject"
                        )
                    )
                ),
                AnyOf(AllOf(ResourceOrg("ttd"), ResourceApp("myapp"))),
                AnyOf(AllOf(Action("signature-access")))
            )
        );
        _app.Write(PolicyPath, policy);
        _app.Write(MetadataPath, Metadata(Configured("signatures", "\"minCount\": 1")));

        var result = await Migrate();

        Assert.Equal(policy, _app.Read(PolicyPath));
        Assert.StartsWith(
            "In App/config/authorization/policy.xml, rule(s) 'urn:altinn:example:ruleid:2' can grant the action 'signature-access' on "
                + "ttd/myapp to others than the service owner ttd.",
            Assert.Single(result.Messages).Text
        );
    }

    [Fact]
    public async Task MissingPolicy_GetsATodoThatNamesTheActions()
    {
        _app.Write(ProcessPath, Process(SigningTask("Task_2", RunDefaultValidator)));
        _app.Write(MetadataPath, Metadata("""{ "id": "signatures", "minCount": 1 }""", """{ "id": "signeeStates" }"""));

        var result = await Migrate();

        var todo = Assert.Single(result.Todos);
        Assert.Contains("The app has no App/config/authorization/policy.xml", todo, StringComparison.Ordinal);
        Assert.Contains(
            "was not granted the action(s) [signature-access]. Grant them to the service owner",
            todo,
            StringComparison.Ordinal
        );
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

        Assert.Contains("[a&b]", Assert.Single(result.Changes), StringComparison.Ordinal);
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
        Assert.True(Assert.Single(result.Findings, f => f.Code == "signing.requiredSignature").NeedsReview);
        var message = Assert.Single(result.Messages);
        Assert.Equal("CHANGED", message.Status);
        Assert.Equal(
            "Signing task 'Task_2' now requires a signature before the instance can move on: the upgrade set "
                + "minCount to 1 on data type 'signatures' in App/config/applicationmetadata.json. Change it back if an "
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
    [InlineData("\"minCount\": 0", "\"minCount\": 1", true, ListTheTask)]
    // A minCount that applies in no task: the signing validator makes it apply in this one.
    [InlineData("\"minCount\": 2", "\"minCount\": 2", false, ListTheTask)]
    // The minCount applies in the task without the validator as well.
    [InlineData("\"taskIds\": [\"Task_2\"], \"minCount\": 0", "\"taskIds\": [\"Task_2\"], \"minCount\": 1", true, "")]
    public async Task ATaskWithASigneeProvider_GetsTheValidator_AndATodoToCheckIt(
        string properties,
        string propertiesAfter,
        bool setsMinCount,
        string withoutValidator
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
        Assert.Collection(
            result.Messages,
            changed =>
            {
                Assert.Equal("CHANGED", changed.Status);
                Assert.Equal(
                    "Signing task 'Task_2' now requires a signature from every signee that its signee provider "
                        + "names, and at least one signature, before the instance can move on: the upgrade added "
                        + "<altinn:runDefaultValidator>true</altinn:runDefaultValidator> to its "
                        + "<altinn:signatureConfig> in App/config/process/process.bpmn"
                        + (
                            setsMinCount
                                ? " and set minCount to 1 on data type 'signatures' in App/config/applicationmetadata.json"
                                : ""
                        )
                        + ".",
                    changed.Text
                );
            },
            check =>
            {
                Assert.Equal("TODO", check.Status);
                Assert.Equal(
                    "Check signing task 'Task_2', which now requires a signature from every signee that its signee "
                        + "provider names. The validator this turns on also requires each signature to carry a "
                        + "national identity number or an organisation number. If a validator of the app's own lets "
                        + "the task end with fewer signatures, such as some of the signees or without an optional "
                        + "signee, or a signee signs without either number, set <altinn:runDefaultValidator> to "
                        + $"false{withoutValidator}.",
                    check.Text
                );
            }
        );

        var processAfterFirstRun = _app.Read(ProcessPath);
        var metadataAfterFirstRun = _app.Read(MetadataPath);
        var second = await Migrate();

        Assert.Empty(second.Messages);
        Assert.Equal(processAfterFirstRun, _app.Read(ProcessPath));
        Assert.Equal(metadataAfterFirstRun, _app.Read(MetadataPath));
    }

    [Theory]
    [InlineData(
        true,
        ". Signing task(s) 'Task_3' keep signatures in the data type as well: list them too if the same minCount is "
            + "right in them, and if not, give the task a signature data type of its own instead, which lists the "
            + "task in its taskIds and has the minCount."
    )]
    // No one signs in the other task, so a minCount that applied there would leave no way to complete it.
    [InlineData(false, ".")]
    public async Task TheTodoToCheckTheValidator_NamesAnotherTaskToListOnlyWhenSignaturesAreMadeInIt(
        bool otherListsSign,
        string ending
    )
    {
        _app.Write(
            ProcessPath,
            Process(
                SigningTask("Task_2", SigneeProvider),
                SigningTask("Task_3", SigneeProvider, actions: otherListsSign ? null : ["reject"])
            )
        );
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(MetadataPath, Metadata(Configured("signatures", "\"minCount\": 0"), Configured("signeeStates", "")));

        var result = await Migrate();

        var todo = Assert.Single(
            result.Todos,
            todo => todo.StartsWith("Check signing task 'Task_2'", StringComparison.Ordinal)
        );
        Assert.EndsWith(
            $"set <altinn:runDefaultValidator> to false{ListTheTask}{ending}",
            todo,
            StringComparison.Ordinal
        );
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
            Assert.Single(result.Changes),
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
        Assert.StartsWith("Signing task 'Task_2' now requires a signature before", Assert.Single(result.Changes));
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
            StartEvent("StartEvent_1"),
            Gateway("Gateway_1", "Flow_2"),
            Flow("Flow_0", "StartEvent_1", "Task_2"),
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
            "Signing task 'Task_3' names the data type 'signatures' in <altinn:signatureDataType>, as signing task "
            + "'Task_2' does, and the upgrade leaves it as it is. Each signing task needs a signature data type of "
            + "its own, which lists the task in its taskIds and has a minCount of at least 1, unless a validator of "
            + "the app's own requires the signatures of 'Task_3'.";
        Assert.Equal(Sharing, first.Todos[^1]);
        if (firstTaskLeftBecause is null)
        {
            Assert.Single(first.Todos);
            Assert.Equal(properties != propertiesAfter ? 1 : 0, first.Changes.Count);
        }
        else
        {
            Assert.Empty(first.Changes);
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
        Assert.Empty(second.Changes);
        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Equal(metadataAfterFirstRun, _app.Read(MetadataPath));
    }

    [Theory]
    // The second task is reached only by rejecting the first, which removes the signatures of the first.
    [InlineData("[\"equals\", [\"gatewayAction\"], \"reject\"]", "Flow_2", false)]
    [InlineData("[\"equals\", \"reject\", [\"gatewayAction\"]]", "Flow_2", false)]
    // The gateway does not take a flow that it does not list.
    [InlineData("[\"equals\", [\"gatewayAction\"], \"sign\"]", "Flow_3", false)]
    [InlineData("[\"equals\", [\"gatewayAction\"], \"sign\"]", "Flow_2", true)]
    [InlineData("[\"notEquals\", [\"gatewayAction\"], \"sign\"]", "Flow_2", true)]
    public async Task ATaskCountsAsEarlier_OnlyWhenAnInstanceCanMoveOnFromItWithoutRejectingIt(
        string condition,
        string listed,
        bool shares
    )
    {
        var process = Process(
            SigningTask("Task_2", "", signeeStates: null),
            SigningTask("Task_3", "", signeeStates: null),
            StartEvent("StartEvent_1"),
            Gateway("Gateway_1", listed),
            // No instance can reach this task, so its signatures count nowhere.
            SigningTask("Task_4", "", signeeStates: null),
            Flow("Flow_0", "StartEvent_1", "Task_2"),
            Flow("Flow_1", "Task_2", "Gateway_1"),
            ConditionalFlow("Flow_2", "Gateway_1", "Task_3", condition),
            Flow("Flow_4", "Task_4", "Task_2")
        );
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(
            MetadataPath,
            Metadata(Configured("signatures", "\"taskIds\": [\"Task_2\", \"Task_3\", \"Task_4\"]"))
        );

        var result = await Migrate();

        Assert.Equal(
            shares,
            result.Todos.Any(todo =>
                todo.StartsWith("Signing task 'Task_3' names the data type", StringComparison.Ordinal)
            )
        );
        Assert.DoesNotContain(
            result.Todos,
            todo => todo.StartsWith("Signing task 'Task_2' names", StringComparison.Ordinal)
        );
    }

    [Theory]
    // The gateway takes its default flow without reading the condition on it.
    [InlineData("a default flow with the reject condition", true)]
    // The gateway after the first one is still right after the task, so it decides on the task's action.
    [InlineData("the reject condition on a second gateway", false)]
    // A task in between takes the action, so the gateway after it decides on that task's action.
    [InlineData("the reject condition after another task", true)]
    // The way on from the task leads back to it, and from there only rejecting it leads to the other.
    [InlineData("a loop back to the task", false)]
    // Two nodes with one id: the instance can be in either.
    [InlineData("an end event and a task with the same id", true)]
    [InlineData("a condition the app cannot read", true)]
    public async Task ATaskCountsAsEarlier_FollowingTheProcessAsTheAppDoes(string shape, bool shares)
    {
        const string Reject = "[\"equals\", [\"gatewayAction\"], \"reject\"]";
        string[] between = shape switch
        {
            "a default flow with the reject condition" =>
            [
                "    <bpmn:exclusiveGateway id=\"Gateway_1\" default=\"Flow_2\">\n"
                    + "      <bpmn:outgoing>Flow_2</bpmn:outgoing>\n"
                    + "    </bpmn:exclusiveGateway>",
                Flow("Flow_1", "Task_2", "Gateway_1"),
                ConditionalFlow("Flow_2", "Gateway_1", "Task_3", Reject),
            ],
            "the reject condition on a second gateway" =>
            [
                Gateway("Gateway_1", "Flow_2"),
                Gateway("Gateway_2", "Flow_3"),
                Flow("Flow_1", "Task_2", "Gateway_1"),
                Flow("Flow_2", "Gateway_1", "Gateway_2"),
                ConditionalFlow("Flow_3", "Gateway_2", "Task_3", Reject),
            ],
            "the reject condition after another task" =>
            [
                Task("Task_between", "data"),
                Gateway("Gateway_1", "Flow_3"),
                Flow("Flow_1", "Task_2", "Task_between"),
                Flow("Flow_2", "Task_between", "Gateway_1"),
                ConditionalFlow("Flow_3", "Gateway_1", "Task_3", Reject),
            ],
            "a loop back to the task" =>
            [
                Task("Task_between", "data"),
                Gateway("Gateway_1", "Flow_2", "Flow_3"),
                Flow("Flow_1", "Task_2", "Gateway_1"),
                ConditionalFlow("Flow_2", "Gateway_1", "Task_3", Reject),
                ConditionalFlow("Flow_3", "Gateway_1", "Task_between", "[\"equals\", [\"gatewayAction\"], \"sign\"]"),
                Flow("Flow_4", "Task_between", "Task_2"),
            ],
            "an end event and a task with the same id" =>
            [
                EndEvent("Twice"),
                Task("Twice", "data"),
                Flow("Flow_1", "Task_2", "Twice"),
                Flow("Flow_2", "Twice", "Task_3"),
            ],
            "a condition the app cannot read" =>
            [
                Gateway("Gateway_1", "Flow_2"),
                Flow("Flow_1", "Task_2", "Gateway_1"),
                ConditionalFlow("Flow_2", "Gateway_1", "Task_3", "[\"equals\", [\"gatewayAction\"], \"\\ud800\"]"),
            ],
            _ => throw new ArgumentOutOfRangeException(nameof(shape)),
        };
        var process = Process([
            SigningTask("Task_2", "", signeeStates: null),
            SigningTask("Task_3", "", signeeStates: null),
            StartEvent("StartEvent_1"),
            Flow("Flow_0", "StartEvent_1", "Task_2"),
            .. between,
        ]);
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(MetadataPath, Metadata(Configured("signatures", "\"taskIds\": [\"Task_2\", \"Task_3\"]")));

        var result = await Migrate();

        Assert.Equal(
            shares,
            result.Todos.Any(todo =>
                todo.StartsWith("Signing task 'Task_3' names the data type", StringComparison.Ordinal)
            )
        );
    }

    [Fact]
    public async Task TasksThatShareADataTypeWithNoWayFromOneToTheOther_GetTheMinCountOnce()
    {
        var process = Process(
            SigningTask("Task_2", "", signeeStates: null),
            SigningTask("Task_3", "", signeeStates: null),
            StartEvent("StartEvent_1"),
            Flow("Flow_1", "StartEvent_1", "Task_2"),
            Flow("Flow_2", "StartEvent_1", "Task_3")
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
            result.Changes,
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
            StartEvent("StartEvent_1"),
            Flow("Flow_0", "StartEvent_1", "Task_2"),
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
        Assert.Empty(result.Changes);
        Assert.Equal(
            "Nothing in the configuration of signing task 'Task_2' requires a signature: the data type 'signatures' "
                + "has no minCount above 0. The upgrade does not change that, since a minCount on the data type "
                + "'signatures' would apply in task(s) 'Task_3' as well. If the same minCount is right in task(s) "
                + "'Task_3' too, set minCount on the data type 'signatures' to the number of signatures the task "
                + "needs. If not, first give the task a signature data type of its own, which lists the task in its "
                + "taskIds, and set the minCount on that one instead. Neither is needed when a validator of the "
                + "app's own requires the signatures.",
            result.Todos[0]
        );
        Assert.Equal(other == "signees" ? 2 : 1, result.Todos.Count);
    }

    [Fact]
    public async Task ATaskWithASigneeProviderThatIsLeftForASharedMinCount_IsToldOfTheValidatorToo()
    {
        var process = Process(SigningTask("Task_2", SigneeProvider), Task("Task_3", "data"));
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        var metadata = Metadata(
            Configured("signatures", "\"taskIds\": [\"Task_2\", \"Task_3\"]"),
            Configured("signeeStates", "")
        );
        _app.Write(MetadataPath, metadata);

        var result = await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Equal(metadata, _app.Read(MetadataPath));
        Assert.EndsWith(
            "would apply in task(s) 'Task_3' as well. If the same minCount is right in task(s) 'Task_3' too, set "
                + "<altinn:runDefaultValidator> in the task's <altinn:signatureConfig> to true, which requires every "
                + "signee to sign, and set minCount on the data type 'signatures' to at least 1. If not, first give "
                + "the task a signature data type of its own, which lists the task in its taskIds, and set the "
                + "minCount on that one instead. Neither is needed when a validator of the app's own requires the "
                + "signatures.",
            Assert.Single(result.Todos),
            StringComparison.Ordinal
        );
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
        Assert.Equal("CHANGED", message.Status);
        Assert.Equal(
            "Signing task 'Task_2' now requires a signature before the instance can move on: the upgrade set "
                + $"taskIds to [\"Task_2\"]{(setsMinCount ? " and minCount to 1" : "")} on data type 'signatures' in "
                + "App/config/applicationmetadata.json. A data type's minCount and maxCount apply in the tasks that its "
                + "taskIds lists, and its data can change in those tasks only. Change it back if an instance is "
                + "meant to leave the task unsigned.",
            message.Text
        );

        var metadataAfterFirstRun = _app.Read(MetadataPath);
        var second = await Migrate();

        Assert.Empty(second.Messages);
        Assert.Equal(metadataAfterFirstRun, _app.Read(MetadataPath));
    }

    [Theory]
    // No limit.
    [InlineData("\"maxCount\": 0", null)]
    [InlineData("\"maxCount\": 1", "1")]
    [InlineData("\"minCount\": 2, \"maxCount\": 3", "3")]
    public async Task ADataTypeWithoutTaskIds_ThatHasAMaxCount_GetsATodoToCheckIt(string properties, string? limit)
    {
        _app.Write(ProcessPath, Process(Task("Task_1", "data"), SigningTask("Task_2", "", signeeStates: null)));
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(MetadataPath, Metadata(Configured("signatures", properties)));

        var result = await Migrate();

        Assert.Contains("\"taskIds\": [\"Task_2\"]", _app.Read(MetadataPath));
        var change = result.Messages[0];
        Assert.Equal("CHANGED", change.Status);
        Assert.StartsWith("Signing task 'Task_2' now requires a signature", change.Text);
        if (limit is null)
        {
            Assert.Single(result.Messages);
            return;
        }

        Assert.Equal(2, result.Messages.Count);
        Assert.Equal("TODO", result.Messages[1].Status);
        Assert.Equal(
            $"Check signing task 'Task_2': the data type 'signatures' has a maxCount of {limit}, which now applies "
                + $"in the task, so the task takes no more than {limit} signature(s). Raise maxCount if more are to "
                + "sign in the task.",
            result.Messages[1].Text
        );
    }

    [Fact]
    public async Task ADataTypeWithATaskIdsThatAlreadyListsTheTask_GetsNoTodoForItsMaxCount()
    {
        _app.Write(ProcessPath, Process(SigningTask("Task_2", "", signeeStates: null)));
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(MetadataPath, Metadata(Configured("signatures", "\"taskIds\": [\"Task_2\"], \"maxCount\": 1")));

        var result = await Migrate();

        Assert.Equal("CHANGED", Assert.Single(result.Messages).Status);
    }

    [Fact]
    public async Task ADataTypeWithoutTaskIds_GetsEverySigningTaskThatUsesIt()
    {
        var process = Process(
            SigningTask("Task_2", "", signeeStates: null),
            SigningTask("Task_3", "", signeeStates: null),
            StartEvent("StartEvent_1"),
            Flow("Flow_1", "StartEvent_1", "Task_2"),
            Flow("Flow_2", "StartEvent_1", "Task_3")
        );
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(MetadataPath, Metadata(Configured("signatures", "")));

        var result = await Migrate();

        Assert.Equal(
            Metadata(Configured("signatures", "", "\"taskIds\": [\"Task_2\", \"Task_3\"], \"minCount\": 1")),
            _app.Read(MetadataPath)
        );
        Assert.Equal(2, result.Changes.Count);
        Assert.Empty(result.Todos);
    }

    [Fact]
    public async Task LeavesADataTypeWithoutTaskIds_WhenASigningTaskTheUpgradeDoesNotChangeUsesItToo()
    {
        var process = Process(
            SigningTask("Task_2", "", signeeStates: null),
            SigningTask("Task_3", RunDefaultValidator + SigneeProvider),
            StartEvent("StartEvent_1"),
            Flow("Flow_1", "StartEvent_1", "Task_2"),
            Flow("Flow_2", "StartEvent_1", "Task_3")
        );
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        var metadata = Metadata(Configured("signatures", "\"minCount\": 1"), Configured("signeeStates", ""));
        _app.Write(MetadataPath, metadata);

        var result = await Migrate();

        Assert.Equal(metadata, _app.Read(MetadataPath));
        var todo = Assert.Single(result.Messages);
        Assert.Equal("TODO", todo.Status);
        Assert.Contains(
            "since the data type 'signatures' has no taskIds, and signing task(s) 'Task_3' use it as well: taskIds "
                + "would have to list them too, and the minCount would then apply in them. If the same minCount is "
                + "right in task(s) 'Task_3' too, list them and the task in the taskIds of the data type "
                + "'signatures'. If not, give the task a signature data type of its own, which lists the task in its "
                + "taskIds and has the minCount. Neither is needed when a validator of the app's own requires the "
                + "signatures.",
            todo.Text,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData("")]
    [InlineData(RunDefaultValidator)]
    public async Task LeavesASigningTask_WhenATaskOfAnotherTypeKeepsSignaturesInTheSameDataType(string signatureConfig)
    {
        var process = Process(
            SigningTask("Task_1", "", signeeStates: null, taskType: "data"),
            SigningTask("Task_2", signatureConfig, signeeStates: null),
            StartEvent("StartEvent_1"),
            Flow("Flow_1", "StartEvent_1", "Task_1"),
            Flow("Flow_2", "Task_1", "Task_2")
        );
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        var metadata = Metadata(Configured("signatures", "\"minCount\": 0"));
        _app.Write(MetadataPath, metadata);

        var result = await Migrate();

        Assert.Equal(metadata, _app.Read(MetadataPath));
        Assert.Equal(process, _app.Read(ProcessPath));
        var todo = Assert.Single(result.Messages);
        Assert.Equal("TODO", todo.Status);
        Assert.StartsWith("Nothing in the configuration of signing task 'Task_2' requires a signature", todo.Text);
        Assert.EndsWith(
            "The upgrade does not change that, since task(s) 'Task_1', of another type than signing, keep "
                + "signatures in the data type 'signatures' as well. Give the signing task a signature data type of "
                + "its own, which lists the task in its taskIds and has a minCount of the number of signatures the "
                + "task needs, unless a validator of the app's own requires the signatures.",
            todo.Text
        );
    }

    [Theory]
    [InlineData("Task_1", "Task_2", "\"minCount\": 1", true)]
    [InlineData("Task_1", "Task_2", "\"minCount\": 1, \"taskIds\": [\"Task_1\", \"Task_2\"]", true)]
    [InlineData("Task_1", "Task_2", "\"minCount\": 1, \"taskIds\": [\"Task_2\"]", false)]
    [InlineData("Task_2", "Task_1", "\"minCount\": 1", false)]
    public async Task ASigningTaskThatRequiresASignature_GetsAToDo_WhenAnEarlierTaskOfAnotherTypeKeepsSignaturesInItsDataType(
        string first,
        string second,
        string properties,
        bool shares
    )
    {
        var process = Process(
            SigningTask("Task_1", "", signeeStates: null, taskType: "data"),
            SigningTask("Task_2", RunDefaultValidator, signeeStates: null),
            StartEvent("StartEvent_1"),
            Flow("Flow_1", "StartEvent_1", first),
            Flow("Flow_2", first, second)
        );
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        var metadata = Metadata(Configured("signatures", properties));
        _app.Write(MetadataPath, metadata);

        var result = await Migrate();

        Assert.Equal(metadata, _app.Read(MetadataPath));
        Assert.Equal(process, _app.Read(ProcessPath));
        if (!shares)
        {
            Assert.Empty(result.Messages);
            return;
        }

        var todo = Assert.Single(result.Messages);
        Assert.Equal("TODO", todo.Status);
        Assert.Equal(
            "Signing task 'Task_2' names the data type 'signatures' in <altinn:signatureDataType>, as task 'Task_1', "
                + "of another type than signing, does, and the upgrade leaves it as it is. Each signing task needs a "
                + "signature data type of its own, which lists the task in its taskIds and has a minCount of at "
                + "least 1, unless a validator of the app's own requires the signatures of 'Task_2'.",
            todo.Text
        );
    }

    [Fact]
    public async Task LeavesATaskThatDoesNotListSign_WhenATaskOfAnotherTypeKeepsSignaturesInTheSameDataType()
    {
        var process = Process(
            SigningTask("Task_1", "", signeeStates: null, taskType: "data"),
            SigningTask("Task_2", "", signeeStates: null),
            SigningTask("Task_3", "", signeeStates: null, actions: ["reject"]),
            StartEvent("StartEvent_1"),
            Flow("Flow_1", "StartEvent_1", "Task_1"),
            Flow("Flow_2", "Task_1", "Task_3"),
            Flow("Flow_3", "Task_3", "Task_2")
        );
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        var metadata = Metadata(Configured("signatures", "\"minCount\": 0"));
        _app.Write(MetadataPath, metadata);

        await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Equal(metadata, _app.Read(MetadataPath));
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
        Assert.Equal("TODO", todo.Status);
        Assert.Equal(
            "Nothing in the configuration of signing task 'Task_2' requires a signature: the minCount of the data "
                + "type 'signatures' applies in a task only when the data type's taskIds lists the task or "
                + "<altinn:runDefaultValidator> in the task's <altinn:signatureConfig> is true. The upgrade does not "
                + "change that, since the taskIds of the data type 'signatures' do not list the task, and list 'Task_1', "
                + "where a minCount on the data type applies. Give the task a signature data type of its own, which "
                + "lists the task in its taskIds and has a minCount of the number of signatures the task needs. Or, "
                + "if no other task uses the data type 'signatures', replace what its taskIds list with the task, "
                + "and set its minCount, unless a validator of the app's own requires the signatures.",
            todo.Text
        );
    }

    [Theory]
    [InlineData(
        1,
        "the minCount of the data type 'signatures' applies in a task only when the data type's taskIds lists the "
            + "task or <altinn:runDefaultValidator> in the task's <altinn:signatureConfig> is true",
        ". "
    )]
    [InlineData(0, "the data type 'signatures' has no minCount above 0", ", and set its minCount to at least 1. ")]
    public async Task LeavesATaskWithASigneeProvider_WhenItsDataTypeListsOtherTasksOnly(
        int minCount,
        string reason,
        string minCountOnTheSameDataType
    )
    {
        var process = Process(Task("Task_1", "data"), SigningTask("Task_2", SigneeProvider));
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        var metadata = Metadata(
            Configured("signatures", $"\"minCount\": {minCount}, \"taskIds\": [\"Task_1\"]"),
            Configured("signeeStates", "")
        );
        _app.Write(MetadataPath, metadata);

        var result = await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Equal(metadata, _app.Read(MetadataPath));
        var todo = Assert.Single(result.Messages);
        Assert.Equal("TODO", todo.Status);
        Assert.Equal(
            $"Nothing in the configuration of signing task 'Task_2' requires a signature: {reason}. The upgrade "
                + "does not change that, since the taskIds of the data type 'signatures' do not list the task, and "
                + "list 'Task_1', where a minCount on the data type applies. A data type's data can change only in "
                + "the tasks that its taskIds lists. Give the task a signature data type of its own, which lists "
                + "the task in its taskIds and has a minCount of at least 1. Or, if no other task uses the data "
                + $"type 'signatures', replace what its taskIds list with the task{minCountOnTheSameDataType}Then "
                + "set <altinn:runDefaultValidator> in the task's <altinn:signatureConfig> to true, which requires "
                + "every signee to sign, unless a validator of the app's own requires the signatures.",
            todo.Text
        );
    }

    [Theory]
    [InlineData("reject", "", "\"maxCount\": 0")]
    [InlineData("reject,confirm", "\"maxCount\": 3, ", "\"maxCount\": 3")]
    public async Task ATaskThatDoesNotListSign_GetsASignatureDataTypeOfItsOwn_WhenALaterTaskSignsInTheSameOne(
        string actions,
        string maxCount,
        string maxCountOfItsOwn
    )
    {
        // The second task is reached only by rejecting the first, and an instance goes on from it to the first.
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
                StartEvent("StartEvent_1"),
                Gateway("Gateway_1", "Flow_2", "Flow_4"),
                EndEvent("EndEvent_1"),
                Flow("Flow_0", "StartEvent_1", "Task_2"),
                Flow("Flow_1", "Task_2", "Gateway_1"),
                ConditionalFlow("Flow_2", "Gateway_1", "Task_3", "[\"equals\", [\"gatewayAction\"], \"reject\"]"),
                Flow("Flow_3", "Task_3", "Task_2"),
                ConditionalFlow("Flow_4", "Gateway_1", "EndEvent_1", "[\"equals\", [\"gatewayAction\"], \"sign\"]")
            );
        _app.Write(ProcessPath, process("signatures"));
        _app.Write(PolicyPath, PolicyGranting("custom"));
        _app.Write(
            MetadataPath,
            Metadata(
                $$"""{ "id": "signatures", "taskIds": ["Task_2"], {{maxCount}}"allowedContributors": ["app:owned"], "actionRequiredToRead": "custom", "actionRequiredToWrite": "custom" }""",
                Configured("signatures-Task_3", "")
            )
        );

        var first = await Migrate();

        Assert.Equal(process("signatures-Task_3-2"), _app.Read(ProcessPath));
        Assert.Equal(
            Metadata(
                $$"""{ "id": "signatures", "taskIds": ["Task_2"], {{maxCount}}"allowedContributors": ["app:owned"], "actionRequiredToRead": "custom", "actionRequiredToWrite": "custom", "minCount": 1 }""",
                Configured("signatures-Task_3", ""),
                $$"""{ "id": "signatures-Task_3-2", "allowedContentTypes": ["application/json"], "allowedContributors": ["app:owned"], "actionRequiredToRead": "custom", "actionRequiredToWrite": "custom", "taskIds": ["Task_3"], {{maxCountOfItsOwn}}, "minCount": 0 }"""
            ),
            _app.Read(MetadataPath)
        );
        Assert.Collection(
            first.Changes,
            separated =>
                Assert.Equal(
                    "Signing task 'Task_3' named the data type 'signatures' in <altinn:signatureDataType>, as signing "
                        + "task 'Task_2' does, and each signing task needs a signature data type of its own. The "
                        + "upgrade gave 'Task_3' one: it added the data type 'signatures-Task_3-2' to "
                        + "App/config/applicationmetadata.json, with the settings of 'signatures', and named it in "
                        + "<altinn:signatureDataType> of the task in App/config/process/process.bpmn.",
                    separated
                ),
            required => Assert.StartsWith("Signing task 'Task_2' now requires a signature", required)
        );
        Assert.Equal(
            "Nothing in the configuration of signing task 'Task_3' requires a signature: the data type "
                + "'signatures-Task_3-2' has no minCount above 0. The upgrade does not change that, since the task does "
                + "not list the sign action, so requiring a signature would leave no way to complete it. If the task "
                + "is for signing, list the sign action in it, and set minCount on the data type "
                + "'signatures-Task_3-2' to the number of signatures the task needs. If no one signs in the task, a "
                + "task type other than signing fits it.",
            Assert.Single(first.Todos)
        );

        var processAfterFirstRun = _app.Read(ProcessPath);
        var metadataAfterFirstRun = _app.Read(MetadataPath);
        var second = await Migrate();

        Assert.Empty(second.Changes);
        Assert.Equal(first.Todos, second.Todos);
        Assert.Equal(processAfterFirstRun, _app.Read(ProcessPath));
        Assert.Equal(metadataAfterFirstRun, _app.Read(MetadataPath));
    }

    [Fact]
    public async Task ATaskWithASigneeProviderThatDoesNotListSign_GetsADataTypeOfItsOwn_AndNoValidator()
    {
        string process(string ownDataType) =>
            Process(
                SigningTask("Task_2", "", signeeStates: null),
                SigningTask("Task_3", SigneeProvider, actions: ["reject"], signatureDataType: ownDataType),
                StartEvent("StartEvent_1"),
                Flow("Flow_0", "StartEvent_1", "Task_3"),
                Flow("Flow_1", "Task_3", "Task_2")
            );
        _app.Write(ProcessPath, process("signatures"));
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(
            MetadataPath,
            Metadata(
                Configured("signatures", "\"taskIds\": [\"Task_2\"], \"maxCount\": 1"),
                Configured("signeeStates", "")
            )
        );

        var result = await Migrate();

        Assert.Equal(process("signatures-Task_3"), _app.Read(ProcessPath));
        Assert.Contains(
            "\"id\": \"signatures-Task_3\", \"allowedContentTypes\": [\"application/json\"], \"allowedContributors\": "
                + "[\"app:owned\"], \"actionRequiredToRead\": \"signature-access\", \"actionRequiredToWrite\": "
                + "\"signature-access\", \"taskIds\": [\"Task_3\"], \"maxCount\": 1, \"minCount\": 0 }",
            _app.Read(MetadataPath)
        );
        Assert.Equal(2, result.Changes.Count);
        var todo = Assert.Single(result.Todos);
        Assert.StartsWith("Nothing in the configuration of signing task 'Task_3' requires a signature", todo);
        Assert.Contains("set <altinn:runDefaultValidator> in the task's <altinn:signatureConfig> to true", todo);
    }

    [Theory]
    // The task that signs comes first, so the other shows its signatures.
    [InlineData("Task_2", "Task_3")]
    // An instance can come to the task from the one that signs, and go on from it to that one.
    [InlineData("Task_3", "Task_2", "Task_3")]
    public async Task LeavesATaskThatDoesNotListSign_WhenATaskThatSignsInTheSameDataTypeIsEarlier(params string[] order)
    {
        var flows = order
            .Zip(order.Skip(1))
            .Select((flow, index) => Flow($"Flow_{index + 1}", flow.First, flow.Second))
            .ToList();
        var process = Process([
            SigningTask("Task_2", "", signeeStates: null),
            SigningTask("Task_3", "", signeeStates: null, actions: ["reject"]),
            StartEvent("StartEvent_1"),
            Flow("Flow_0", "StartEvent_1", order[0]),
            .. flows,
        ]);
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        var metadata = Metadata(Configured("signatures", "\"taskIds\": [\"Task_2\"]"));
        _app.Write(MetadataPath, metadata);

        var result = await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.DoesNotContain("signatures-Task_3", _app.Read(MetadataPath), StringComparison.Ordinal);
        Assert.Contains(
            "Signing task 'Task_3' names the data type 'signatures' in <altinn:signatureDataType>, as signing task "
                + "'Task_2' does, and the upgrade leaves it as it is. Each signing task needs a signature data type of "
                + "its own, which lists the task in its taskIds and has a minCount of at least 1. 'Task_3' does not "
                + "list the sign action. If no one signs in the task, a task type other than signing fits it.",
            result.Todos
        );
    }

    [Fact]
    public async Task ATaskThatDoesNotListSign_GetsADataTypeOfItsOwn_AlsoWhenItNamesTheSharedOneInACDataSection()
    {
        string process(string signatureDataType) =>
            Process(
                SigningTask("Task_2", "", signeeStates: null),
                SigningTask(
                    "Task_3",
                    "",
                    signeeStates: null,
                    actions: ["reject"],
                    signatureDataType: signatureDataType
                ),
                StartEvent("StartEvent_1"),
                Flow("Flow_0", "StartEvent_1", "Task_3"),
                Flow("Flow_1", "Task_3", "Task_2")
            );
        _app.Write(ProcessPath, process("<![CDATA[signatures]]>"));
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(MetadataPath, Metadata(Configured("signatures", "\"taskIds\": [\"Task_2\"]")));

        var result = await Migrate();

        Assert.Equal(process("signatures-Task_3"), _app.Read(ProcessPath));
        Assert.Contains("\"id\": \"signatures-Task_3\"", _app.Read(MetadataPath), StringComparison.Ordinal);
        Assert.Collection(
            result.Changes,
            separated => Assert.StartsWith("Signing task 'Task_3' named the data type 'signatures'", separated),
            required => Assert.StartsWith("Signing task 'Task_2' now requires a signature", required)
        );
        Assert.StartsWith(
            "Nothing in the configuration of signing task 'Task_3'",
            Assert.Single(result.Todos),
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData("reject")]
    [InlineData("reject", "confirm")]
    public async Task LeavesATaskThatDoesNotListSign_AlsoWhenItListsOnlyReject(params string[] actions)
    {
        var process = Process(SigningTask("Task_2", "", signeeStates: null, actions: actions));
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        var metadata = Metadata(Configured("signatures", "\"taskIds\": [\"Task_2\"], \"minCount\": 0"));
        _app.Write(MetadataPath, metadata);

        var result = await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Equal(metadata, _app.Read(MetadataPath));
        Assert.Empty(result.Changes);
        Assert.Equal(
            "Nothing in the configuration of signing task 'Task_2' requires a signature: the data type 'signatures' "
                + "has no minCount above 0. The upgrade does not change that, since the task does not list the sign "
                + "action, so requiring a signature would leave no way to complete it. If the task is for signing, "
                + "list the sign action in it, and set minCount on the data type 'signatures' to the number of "
                + "signatures the task needs. If no one signs in the task, a task type other than signing fits it.",
            Assert.Single(result.Todos)
        );
    }

    [Fact]
    public async Task ATaskLeftBesideOneThatGetsAMinCount_IsToldWhatIsLeftForIt()
    {
        var process = Process(
            SigningTask("Task_2", "", signeeStates: null),
            SigningTask("Task_3", "", signeeStates: null, actions: ["reject", "confirm"]),
            StartEvent("StartEvent_1"),
            Flow("Flow_1", "StartEvent_1", "Task_2"),
            Flow("Flow_2", "StartEvent_1", "Task_3")
        );
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(MetadataPath, Metadata(Configured("signatures", "\"taskIds\": [\"Task_2\"], \"minCount\": 0")));

        var result = await Migrate();

        Assert.Equal(
            Metadata(Configured("signatures", "\"taskIds\": [\"Task_2\"], \"minCount\": 1")),
            _app.Read(MetadataPath)
        );
        Assert.Equal(
            "Nothing in the configuration of signing task 'Task_3' requires a signature: the minCount of the data "
                + "type 'signatures' applies in a task only when the data type's taskIds lists the task or "
                + "<altinn:runDefaultValidator> in the task's <altinn:signatureConfig> is true. The upgrade does not "
                + "change that, since the task does not list the sign action, so requiring a signature would leave no "
                + "way to complete it. If the task is for signing, list the sign action in it, and add the task to "
                + "the data type's taskIds. If no one signs in the task, a task type other than signing fits it.",
            Assert.Single(result.Todos)
        );

        var second = await Migrate();

        Assert.Equal(result.Todos, second.Todos);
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
        Assert.Equal("TODO", todo.Status);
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
        Assert.Equal("TODO", todo.Status);
        Assert.Contains(
            "since <altinn:runDefaultValidator> is written out as false. Set <altinn:runDefaultValidator> in "
                + "the task's <altinn:signatureConfig> to true, which requires every signee to sign, unless a "
                + "validator of the app's own requires the signatures.",
            todo.Text,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task AddsTheValidatorAtTheEndOfTheConfiguration_AlsoWhenACommentInItHoldsAnEndTag()
    {
        const string comment = "<!-- </altinn:signatureConfig> -->";
        var process = Process(SigningTask("Task_2", comment + SigneeProvider));
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(MetadataPath, Metadata(Configured("signatures", "\"minCount\": 1"), Configured("signeeStates", "")));

        await Migrate();

        Assert.Equal(WithValidator(process), _app.Read(ProcessPath));
    }

    [Theory]
    // The data type's minCount applies in the task.
    [InlineData("", "\"minCount\": 1, \"taskIds\": [\"Task_2\"]")]
    // The signing validator requires the minCount.
    [InlineData(RunDefaultValidator, "\"minCount\": 1")]
    [InlineData(RunDefaultValidator + SigneeProvider, "\"minCount\": 1")]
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
        Assert.Equal("TODO", todo.Status);
        Assert.Equal(
            $"Signing task 'Task_2' names the data type 'nope' in <altinn:{setting}>, and "
                + "App/config/applicationmetadata.json has no data type with that id, so the upgrade could not set it up. "
                + "Add the data type with allowedContributors of [\"app:owned\"], and with actionRequiredToRead and "
                + "actionRequiredToWrite of an action that the policy grants to the service owner only.",
            todo.Text
        );
    }

    private const string RequireTheAction =
        "The data types a signing task keeps its signatures and signee states in require the action";

    private const string ForBoth =
        RequireTheAction
        + " to read and to write, which keeps that data to the app when the policy grants the action to the service "
        + "owner only. Name an action of their own in actionRequiredToRead and actionRequiredToWrite of those data "
        + "types. If users are to read the stored data, which holds national identity numbers, name a separate "
        + "action in actionRequiredToRead and grant that one to those users and the service owner.";

    private const string ForReading =
        RequireTheAction
        + " to read, which keeps the stored data to the app when the policy grants the action to the service owner "
        + "only. The stored data holds national identity numbers. If users are to read it, see that the rule(s) "
        + "grant the action to those users and the service owner only. If not, name an action of their own in "
        + "actionRequiredToRead of those data types.";

    private const string ForWriting =
        RequireTheAction
        + " to write, which leaves writing that data to the app when the policy grants the action to the service "
        + "owner only. Name an action of their own in actionRequiredToWrite of those data types.";

    [Theory]
    [InlineData("signature-access", "", ForBoth)]
    [InlineData("read", "\"actionRequiredToRead\": \"read\", \"actionRequiredToWrite\": \"read\", ", ForBoth)]
    [InlineData(
        "read-signatures",
        "\"actionRequiredToRead\": \"read-signatures\", \"actionRequiredToWrite\": \"signature-access\", ",
        ForReading
    )]
    [InlineData(
        "write-signatures",
        "\"actionRequiredToRead\": \"signature-access\", \"actionRequiredToWrite\": \"write-signatures\", ",
        ForWriting
    )]
    public async Task ActionThatARuleCanGrantToOthers_GetsATodoThatNamesTheRuleAndWhatTheActionIsRequiredFor(
        string action,
        string actions,
        string whatToDo
    )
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
                AnyOf(AllOf(Action(action)), AllOf(Action("signature-access")))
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
            "In App/config/authorization/policy.xml, rule(s) 'urn:altinn:example:ruleid:1', 'urn:altinn:example:ruleid:4' can grant the "
                + $"action '{action}' on ttd/myapp to others than the service owner ttd. {whatToDo}",
            Assert.Single(result.Todos, todo => todo.Contains($"'{action}'", StringComparison.Ordinal))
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
    public async Task ARunThatChangesTheProcessOnly_LeavesTheOtherFiles()
    {
        _app.Write(ProcessPath, Process(SigningTask("Task_2", SigneeProvider)));
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(MetadataPath, Metadata(Configured("signatures", "\"minCount\": 2"), Configured("signeeStates", "")));

        var metadata = _app.Read(MetadataPath);
        var policy = _app.Read(PolicyPath);

        await Migrate();

        Assert.Contains("runDefaultValidator", _app.Read(ProcessPath), StringComparison.Ordinal);
        Assert.Equal(metadata, _app.Read(MetadataPath));
        Assert.Equal(policy, _app.Read(PolicyPath));
    }

    [Fact]
    public async Task ADataTypeOfATasksOwn_GetsNoIdThatTheProcessNamesWithoutTheMetadataHavingIt()
    {
        string process(string ownDataType) =>
            Process(
                SigningTask("Task_2", "", signeeStates: "signatures-Task_3"),
                SigningTask("Task_3", "", signeeStates: null, actions: ["reject"], signatureDataType: ownDataType),
                StartEvent("StartEvent_1"),
                Gateway("Gateway_1", "Flow_2", "Flow_4"),
                EndEvent("EndEvent_1"),
                Flow("Flow_0", "StartEvent_1", "Task_2"),
                Flow("Flow_1", "Task_2", "Gateway_1"),
                ConditionalFlow("Flow_2", "Gateway_1", "Task_3", "[\"equals\", [\"gatewayAction\"], \"reject\"]"),
                Flow("Flow_3", "Task_3", "Task_2"),
                ConditionalFlow("Flow_4", "Gateway_1", "EndEvent_1", "[\"equals\", [\"gatewayAction\"], \"sign\"]")
            );
        _app.Write(ProcessPath, process("signatures"));
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(MetadataPath, Metadata(Configured("signatures", "\"taskIds\": [\"Task_2\"]")));

        var result = await Migrate();

        Assert.Equal(process("signatures-Task_3-2"), _app.Read(ProcessPath));
        Assert.DoesNotContain("\"signatures-Task_3\"", _app.Read(MetadataPath), StringComparison.Ordinal);
        Assert.Contains(
            result.Todos,
            todo =>
                todo.StartsWith(
                    "Signing task 'Task_2' names the data type 'signatures-Task_3' in "
                        + "<altinn:signeeStatesDataTypeId>, and App/config/applicationmetadata.json has no data type with "
                        + "that id",
                    StringComparison.Ordinal
                )
        );
    }

    private const string RunDefaultValidator = "<altinn:runDefaultValidator>true</altinn:runDefaultValidator>";
    private const string SigneeProvider = "<altinn:signeeProviderId>founders</altinn:signeeProviderId>";

    [Fact]
    public async Task ReadsADataTypeAsTheStepsBeforeItLeaveIt()
    {
        _app.Write(ProcessPath, Process(Task("Task_1", "data"), SigningTask("Task_2", "", signeeStates: null)));
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(
            MetadataPath,
            Metadata(
                """{ "id": "signatures", "allowedContributers": ["app:owned"], "taskId": "Task_2", "minCount": 1 }"""
            )
        );

        var result = await MigrateAfterTheStepsBeforeIt();

        Assert.Equal(
            Metadata(
                """{ "id": "signatures", "allowedContributors": ["app:owned"], "taskIds": ["Task_2"], "minCount": 1, "actionRequiredToRead": "signature-access", "actionRequiredToWrite": "signature-access" }"""
            ),
            _app.Read(MetadataPath)
        );

        // The minCount applies in the task through the taskIds that replace taskId, so the task is left as it is.
        Assert.StartsWith("Set actionRequiredToRead and actionRequiredToWrite", Assert.Single(result.Messages).Text);
    }

    [Fact]
    public async Task SeesThatATaskIdBindsTheDataTypeToAnotherTask()
    {
        _app.Write(ProcessPath, Process(Task("Task_1", "data"), SigningTask("Task_2", "", signeeStates: null)));
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(MetadataPath, Metadata(Configured("signatures", "\"taskId\": \"Task_1\", \"minCount\": 1")));

        var result = await MigrateAfterTheStepsBeforeIt();

        Assert.Empty(result.Changes);
        Assert.Contains(
            "the taskIds of the data type 'signatures' do not list the task, and list 'Task_1'",
            Assert.Single(result.Todos),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task LeavesTheMinCount_WhenATaskThatRunsTheValidatorCannotKeepSignaturesInTheDataType()
    {
        // Two tasks an instance comes to by separate paths. The second already runs the signing validator, and the
        // data type's taskIds leave it out, so it can keep no signature there.
        var process = Process(
            SigningTask("Task_2", "", signeeStates: null),
            SigningTask("Task_3", RunDefaultValidator, signeeStates: null),
            StartEvent("StartEvent_1"),
            Gateway("Gateway_1", "Flow_1", "Flow_2"),
            Flow("Flow_0", "StartEvent_1", "Gateway_1"),
            Flow("Flow_1", "Gateway_1", "Task_2"),
            Flow("Flow_2", "Gateway_1", "Task_3")
        );
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        var metadata = Metadata(Configured("signatures", "\"taskIds\": [\"Task_2\"], \"minCount\": 0"));
        _app.Write(MetadataPath, metadata);

        var result = await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Equal(metadata, _app.Read(MetadataPath));
        Assert.Empty(result.Changes);
        Assert.Equal(2, result.Todos.Count);
        Assert.Contains(
            result.Todos,
            todo =>
                todo.StartsWith(
                    "Nothing in the configuration of signing task 'Task_3' requires a signature",
                    StringComparison.Ordinal
                )
                && todo.Contains(
                    "the taskIds of the data type 'signatures' do not list the task",
                    StringComparison.Ordinal
                )
        );
        Assert.Contains(
            result.Todos,
            todo =>
                todo.StartsWith(
                    "Nothing in the configuration of signing task 'Task_2' requires a signature",
                    StringComparison.Ordinal
                ) && todo.Contains("would apply in task(s) 'Task_3' as well", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task SaysThatItCannotReadASignatureConfigurationThatIsWrittenTwice()
    {
        var process = Process(
            SigningTask(
                "Task_2",
                "",
                signeeStates: null,
                after: "\n          <altinn:signatureConfig><altinn:signatureDataType>other</altinn:signatureDataType></altinn:signatureConfig>"
            )
        );
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        var metadata = Metadata("""{ "id": "signatures" }""", """{ "id": "other" }""");
        _app.Write(MetadataPath, metadata);

        var result = await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Equal(metadata, _app.Read(MetadataPath));
        Assert.Empty(result.Changes);
        var todo = Assert.Single(result.Todos);
        Assert.StartsWith("Could not read ", todo, StringComparison.Ordinal);
        Assert.Contains("signatureConfig", todo, StringComparison.Ordinal);
        Assert.Contains("written more than once", todo, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        "<altinn:runDefaultValidator>yes</altinn:runDefaultValidator>",
        "\"minCount\": 0",
        "runDefaultValidator"
    )]
    [InlineData("<altinn:runDefaultValidator></altinn:runDefaultValidator>", "\"minCount\": 0", "runDefaultValidator")]
    [InlineData("", "\"minCount\": \"1\"", "/dataTypes/0/minCount")]
    [InlineData("", "\"actionRequiredToRead\": 1", "/dataTypes/0/actionRequiredToRead")]
    public async Task LeavesASigningTaskWithASettingItCannotRead_AndSaysWhich(
        string signatureConfig,
        string properties,
        string setting
    )
    {
        var process = Process(SigningTask("Task_2", signatureConfig, signeeStates: null));
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        var metadata = Metadata($$"""{ "id": "signatures", {{properties}} }""");
        _app.Write(MetadataPath, metadata);

        var result = await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Equal(metadata, _app.Read(MetadataPath));
        var message = Assert.Single(result.Messages);
        Assert.Equal("TODO", message.Status);
        Assert.StartsWith("Could not read ", message.Text, StringComparison.Ordinal);
        Assert.Contains(setting, message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SaysThatItCannotReadACountOfASignatureDataType()
    {
        var process = Process(SigningTask("Task_2", "", signeeStates: null));
        _app.Write(ProcessPath, process);
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        var metadata = Metadata(
            """{ "id": "signatures", "minCount": "one" }""",
            """{ "id": "model", "minCount": "one" }"""
        );
        _app.Write(MetadataPath, metadata);

        var result = await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Equal(metadata, _app.Read(MetadataPath));
        Assert.Empty(result.Changes);

        // Only for the data type a signing task names.
        var todo = Assert.Single(result.Todos);
        Assert.StartsWith("Could not read /dataTypes/0/minCount in ", todo, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADataTypeOfItsOwn_GetsNoIdThatTheProcessNamesElsewhere()
    {
        // The id the upgrade would pick is named as where the first task keeps its PDF, and no data type has it.
        string process(string ownDataType) =>
            Process(
                SigningTask(
                    "Task_2",
                    "",
                    signeeStates: null,
                    after: "\n          <altinn:signingPdfDataType>signatures-Task_3</altinn:signingPdfDataType>"
                ),
                SigningTask("Task_3", "", signeeStates: null, actions: ["reject"], signatureDataType: ownDataType),
                StartEvent("StartEvent_1"),
                Gateway("Gateway_1", "Flow_2", "Flow_4"),
                EndEvent("EndEvent_1"),
                Flow("Flow_0", "StartEvent_1", "Task_2"),
                Flow("Flow_1", "Task_2", "Gateway_1"),
                ConditionalFlow("Flow_2", "Gateway_1", "Task_3", "[\"equals\", [\"gatewayAction\"], \"reject\"]"),
                Flow("Flow_3", "Task_3", "Task_2"),
                ConditionalFlow("Flow_4", "Gateway_1", "EndEvent_1", "[\"equals\", [\"gatewayAction\"], \"sign\"]")
            );
        _app.Write(ProcessPath, process("signatures"));
        _app.Write(PolicyPath, PolicyGranting("signature-access"));
        _app.Write(MetadataPath, Metadata(Configured("signatures", "\"taskIds\": [\"Task_2\"]")));

        await Migrate();

        Assert.Equal(process("signatures-Task_3-2"), _app.Read(ProcessPath));
    }

    [Fact]
    public void TheUpgradeRunsItAfterTheStepsThatGiveADataTypeItsV9TaskIdsAndContributors()
    {
        var migrations = new V8ToV9Upgrade().Migrations().Select(migration => migration.Id).ToList();

        var signing = migrations.IndexOf("app.signingSetup");
        Assert.True(signing > migrations.IndexOf("app.dataTypeTaskIds"));
        Assert.True(signing > migrations.IndexOf("app.allowedContributors"));
        Assert.True(
            migrations.IndexOf("app.dataTypeTaskIds") >= 0 && migrations.IndexOf("app.allowedContributors") >= 0
        );
    }

    // Runs the step after the ones that give a data type its v9 taskIds and allowedContributors, as the upgrade does.
    private async Task<Result> MigrateAfterTheStepsBeforeIt()
    {
        var run = await UpgradeRun.Of(
            _app.ToApp(),
            new DataTypeTaskIds(),
            new AllowedContributors(),
            new SigningSetup(),
            new GeneratedFileContentTypes()
        );
        _app.Take(run);
        return new Result(run);
    }

    private const string ListTheTask =
        ", and list the task in the taskIds of the data type 'signatures', so that its minCount still requires a "
        + "signature in the task. A data type's minCount and maxCount apply in the tasks that its taskIds lists, and "
        + "its data can change in those tasks only";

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
    internal static string SigningTask(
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

    private static string Process(params string[] elements) =>
        """
            <?xml version="1.0" encoding="UTF-8"?>
            <bpmn:definitions xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:bpmndi="http://www.omg.org/spec/BPMN/20100524/DI" xmlns:dc="http://www.omg.org/spec/DD/20100524/DC" xmlns:di="http://www.omg.org/spec/DD/20100524/DI" xmlns:altinn="http://altinn.no/process" id="Definitions_1" targetNamespace="http://bpmn.io/schema/bpmn">
              <bpmn:process id="Process_1" isExecutable="false">
            """
        + "\n"
        + string.Join("\n", elements)
        + "\n"
        + """
              </bpmn:process>
            </bpmn:definitions>
            """;

    /// <param name="id">The BPMN element id.</param>
    /// <param name="taskType">The <c>altinn:taskType</c> value.</param>
    /// <param name="actions">Process actions the task declares (the default <c>processAction</c> type).</param>
    private static string Task(string id, string taskType, string[]? actions = null)
    {
        var declared = string.Concat((actions ?? []).Select(a => $"<altinn:action>{a}</altinn:action>"));
        var actionsXml = declared.Length == 0 ? "" : $"\n          <altinn:actions>{declared}</altinn:actions>";

        return $"""
                <bpmn:task id="{id}" name="{id}">
                  <bpmn:extensionElements>
                    <altinn:taskExtension>
                      <altinn:taskType>{taskType}</altinn:taskType>{actionsXml}
                    </altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:task>
            """;
    }

    private static string StartEvent(string id) => $"    <bpmn:startEvent id=\"{id}\" />";

    private static string EndEvent(string id) => $"    <bpmn:endEvent id=\"{id}\" />";

    /// <summary>A gateway that lists the sequence flows it takes, as Studio writes it.</summary>
    private static string Gateway(string id, params string[] outgoing) =>
        $"    <bpmn:exclusiveGateway id=\"{id}\">\n"
        + string.Concat(outgoing.Select(flow => $"      <bpmn:outgoing>{flow}</bpmn:outgoing>\n"))
        + "    </bpmn:exclusiveGateway>";

    private static string Flow(string id, string sourceRef, string targetRef) =>
        $"    <bpmn:sequenceFlow id=\"{id}\" sourceRef=\"{sourceRef}\" targetRef=\"{targetRef}\" />";

    private static string ConditionalFlow(string id, string sourceRef, string targetRef, string expression) =>
        $"""
                <bpmn:sequenceFlow id="{id}" sourceRef="{sourceRef}" targetRef="{targetRef}">
                  <bpmn:conditionExpression>{expression}</bpmn:conditionExpression>
                </bpmn:sequenceFlow>
            """;

    private static string Metadata(params string[] dataTypes) =>
        """
            {
              "id": "ttd/myapp",
              "org": "ttd",
              "dataTypes": [
            """
        + "\n"
        + string.Join(",\n", dataTypes)
        + "\n"
        + """
              ]
            }
            """;

    private static string PolicyWithTarget(string target, params string[] rules) =>
        Policy(rules).Replace("  <xacml:Target />", target, StringComparison.Ordinal);

    private static string Target(params string[] anyOfs) =>
        "  <xacml:Target>\n" + string.Join("\n", anyOfs) + "\n  </xacml:Target>";

    private static string Action(string action, string matchFunction = EqualIgnoreCaseFunction) =>
        Match(
            matchFunction,
            action,
            "urn:oasis:names:tc:xacml:1.0:action:action-id",
            "urn:oasis:names:tc:xacml:3.0:attribute-category:action"
        );
}
