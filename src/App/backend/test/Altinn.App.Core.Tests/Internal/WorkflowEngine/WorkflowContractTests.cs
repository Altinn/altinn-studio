using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Internal.WorkflowEngine;
using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Internal.WorkflowEngine.Models;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Tests.Common.Utils;

namespace Altinn.App.Core.Tests.Internal.WorkflowEngine;

public class WorkflowContractTests
{
    private const string UpdateVariable = "UPDATE_WORKFLOW_CONTRACT";

    private static readonly JsonSerializerOptions _indented = new() { WriteIndented = true };

    /// <summary>
    /// Fails when the commands this library can plan, their payloads, the callback state, the actor in the callback
    /// token, the format marker of encrypted values or the pipelines of the built-in service tasks change shape, also
    /// in the Storage types they carry. An
    /// older pod reads none of the code that changed, so the snapshot is where the change gets a decision.
    /// </summary>
    [Fact]
    public void Shape_MatchesTheSnapshotOfThisVersion()
    {
        string path = SnapshotPath(WorkflowContract.Version);
        string actual = Describe();

        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            File.WriteAllText(path, actual);
        }

        Assert.True(
            File.Exists(path),
            $"Workflow contract version {WorkflowContract.Version} has no snapshot at '{path}'. Write it by running this test with {UpdateVariable}=1, and keep the snapshots of earlier versions."
        );

        string[] expectedLines = Lines(File.ReadAllText(path));
        string[] actualLines = Lines(actual);
        int difference = Enumerable
            .Range(0, Math.Max(expectedLines.Length, actualLines.Length))
            .FirstOrDefault(i => expectedLines.ElementAtOrDefault(i) != actualLines.ElementAtOrDefault(i), -1);

        Assert.True(
            difference < 0,
            $"""
            What this library plans or writes to callback state no longer matches the snapshot of workflow contract version {WorkflowContract.Version}.
            First difference, at line {difference + 1}:
              snapshot: {expectedLines.ElementAtOrDefault(difference)}
              now:      {actualLines.ElementAtOrDefault(difference)}

            If a pod on the previous library version cannot run this or would drop part of it, raise WorkflowContract.Version and run this test with {UpdateVariable}=1 to write the new version's snapshot.
            If such a pod still reads it, run the test with {UpdateVariable}=1 without raising the version, and say in the pull request why it is safe.
            """
        );
    }

    /// <summary>
    /// A pod on this version runs the steps an earlier version planned. It finds a built-in service task's stage by
    /// position, and when it runs a step again after the earlier pod's response was lost, the pipeline's length
    /// decides whether a stage or the next process step follows. An appended stage would have both enqueued. A
    /// built-in pipeline therefore keeps its shape in every version.
    /// </summary>
    [Fact]
    public void BuiltInServiceTaskPipelines_MatchEveryEarlierVersion()
    {
        JsonObject current = BuiltInServiceTaskPipelines();
        for (int earlier = 1; earlier < WorkflowContract.Version; earlier++)
        {
            string path = SnapshotPath(earlier);
            Assert.True(File.Exists(path), $"Keep the snapshot of workflow contract version {earlier} at '{path}'.");
            JsonObject snapshot = Assert.IsType<JsonObject>(JsonNode.Parse(File.ReadAllText(path)));
            JsonObject pipelines = Assert.IsType<JsonObject>(snapshot["builtInServiceTaskPipelines"]);
            foreach ((string taskType, JsonNode? stages) in pipelines)
            {
                Assert.True(
                    current.TryGetPropertyValue(taskType, out JsonNode? currentStages),
                    $"Workflow contract version {earlier} has the built-in service task '{taskType}', and this version does not."
                );
                Assert.True(
                    JsonNode.DeepEquals(stages, currentStages),
                    $"The '{taskType}' pipeline was {stages?.ToJsonString()} in workflow contract version {earlier} and is {currentStages?.ToJsonString()} now. A built-in pipeline keeps its shape in every version, since steps from an earlier version still run on this one."
                );
            }
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"payload":"p","signature":"s","secretId":"1"}""")]
    [InlineData("""{"contractVersion":null,"payload":"p"}""")]
    [InlineData("""{"contractVersion":0,"payload":"p"}""")]
    public void IsWrittenUnderNewerVersion_NoVersionOrAnOlderOne_IsNotNewer(string? envelope)
    {
        Assert.False(WorkflowContract.IsWrittenUnderNewerVersion(envelope, out string? version));
        Assert.Null(version);
    }

    [Fact]
    public void IsWrittenUnderNewerVersion_ThisVersion_IsNotNewer()
    {
        string envelope = $$"""{"contractVersion":{{WorkflowContract.Version}},"payload":"p"}""";

        Assert.False(WorkflowContract.IsWrittenUnderNewerVersion(envelope, out _));
    }

    [Fact]
    public void IsWrittenUnderNewerVersion_HigherVersion_IsNewer()
    {
        int newer = WorkflowContract.Version + 1;
        string envelope = $$"""{"payload":"p","contractVersion":{{newer}}}""";

        Assert.True(WorkflowContract.IsWrittenUnderNewerVersion(envelope, out string? version));
        Assert.Equal(newer.ToString(System.Globalization.CultureInfo.InvariantCulture), version);
    }

    /// <summary>
    /// This library always writes a whole number, so anything else comes from a version it does not know.
    /// </summary>
    [Theory]
    [InlineData("\"1\"")]
    [InlineData("1.5")]
    [InlineData("99999999999999999999")]
    [InlineData("true")]
    [InlineData("{\"major\":1}")]
    public void IsWrittenUnderNewerVersion_VersionThatIsNotAWholeNumber_IsNewer(string contractVersion)
    {
        string envelope = $$"""{"contractVersion":{{contractVersion}},"payload":"p"}""";

        Assert.True(WorkflowContract.IsWrittenUnderNewerVersion(envelope, out string? version));
        Assert.Equal(contractVersion, version);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    public void StampWithThisVersion_NoVersionOrAnOlderOne_SetsThisVersionAndKeepsTheRest(int? contractVersion)
    {
        var envelope = new SignedWorkflowState
        {
            ContractVersion = contractVersion,
            Payload = "{\"a\":\"<b>\"}",
            Signature = "signature",
            SecretId = "1",
        };

        string stamped = WorkflowContract.StampWithThisVersion(JsonSerializer.Serialize(envelope));

        Assert.Equal(
            envelope with
            {
                ContractVersion = WorkflowContract.Version,
            },
            JsonSerializer.Deserialize<SignedWorkflowState>(stamped)
        );
    }

    [Fact]
    public void StampWithThisVersion_ThisVersion_LeavesTheEnvelopeAsItIs()
    {
        string envelope =
            $$"""{"contractVersion":{{WorkflowContract.Version}},"payload":"p","signature":"s","secretId":"1"}""";

        Assert.Same(envelope, WorkflowContract.StampWithThisVersion(envelope));
    }

    [Fact]
    public void LibraryVersion_IsThePackageVersionWithoutBuildMetadata()
    {
        AssemblyInformationalVersionAttribute? informational =
            typeof(WorkflowContract).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>();

        Assert.NotNull(informational);
        Assert.Equal(informational.InformationalVersion.Split('+')[0], WorkflowContract.LibraryVersion);
    }

    private static string Describe()
    {
        var description = new JsonObject
        {
            ["contractVersion"] = WorkflowContract.Version,
            ["commandKeys"] = new JsonArray([.. CommandKeys().Select(key => (JsonNode)key)]),
            ["commandPayload"] = Schema(typeof(CommandRequestPayload), CommandPayloadJsonContext.Default.Options),
            ["signedEnvelope"] = Schema(typeof(SignedWorkflowState), JsonSerializerOptions.Default),
            ["callbackState"] = Schema(typeof(WorkflowCallbackState), JsonSerializerOptions.Default),
            ["callbackTokenActor"] = Schema(typeof(Actor), JsonSerializerOptions.Default),
            ["encryptedValueMarker"] = WorkflowDataEncryptor.Marker,
            ["builtInServiceTaskPipelines"] = BuiltInServiceTaskPipelines(),
        };
        return description.ToJsonString(_indented) + "\n";
    }

    private static IEnumerable<string> CommandKeys()
    {
        IEnumerable<Type> commands = typeof(WorkflowContract)
            .Assembly.GetTypes()
            .Where(type =>
                type is { IsClass: true, IsAbstract: false }
                && (typeof(IWorkflowEngineCommand).IsAssignableFrom(type) || type == typeof(ProcessingStatusAcquirer))
            );

        const BindingFlags anyStatic = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        return commands
            .Select(type =>
                (type.GetProperty("Key", anyStatic)?.GetValue(null) ?? type.GetField("Key", anyStatic)?.GetValue(null))
                    as string
                ?? throw new InvalidOperationException(
                    $"{type.Name} has no static string Key, so the snapshot cannot list its command key."
                )
            )
            .Order(StringComparer.Ordinal);
    }

    /// <summary>
    /// The pipeline of each service task this library ships, by its task type. The Fiks arkiv service task ships in
    /// another package, and <c>FiksArkivServiceTaskTest</c> guards its pipeline.
    /// </summary>
    private static JsonObject BuiltInServiceTaskPipelines()
    {
        IEnumerable<Type> serviceTasks = typeof(WorkflowContract)
            .Assembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(IServiceTask).IsAssignableFrom(type));

        return new JsonObject(
            serviceTasks
                .Select(type =>
                    KeyValuePair.Create(
                        ((IServiceTask)RuntimeHelpers.GetUninitializedObject(type)).Type,
                        (JsonNode?)ServiceTaskPipelineShape.Describe(type)
                    )
                )
                .OrderBy(pipeline => pipeline.Key, StringComparer.Ordinal)
        );
    }

    /// <summary>
    /// The JSON shape of a type as the serializer writes it, including the types of Storage's package it carries,
    /// such as <c>Instance</c>. An older pod would drop a field that a newer Storage package adds to them.
    /// </summary>
    private static JsonNode Schema(Type type, JsonSerializerOptions options) => options.GetJsonSchemaAsNode(type);

    private static string[] Lines(string text) => text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');

    private static string SnapshotPath(int version, [CallerFilePath] string testFile = "") =>
        Path.Combine(Path.GetDirectoryName(testFile) ?? ".", $"WorkflowContract.v{version}.json");
}
