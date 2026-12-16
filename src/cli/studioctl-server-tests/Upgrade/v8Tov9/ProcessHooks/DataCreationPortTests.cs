using Altinn.Studio.Cli.Upgrade;
using static Studioctl.Tests.Upgrade.v8Tov9.ProcessHooks.StorageCallStubs;

namespace Studioctl.Tests.Upgrade.v8Tov9.ProcessHooks;

/// <summary>
/// <c>DataCreation</c> stays on the overload that gets the instance; what it does in the workflow engine's callback is
/// reported only when the app has an auto-created form.
/// </summary>
public sealed class DataCreationPortTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private string AppFolder => Path.Combine(_app.Root, "App");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AWriteInDataCreation_StaysAsItIs_AndIsATodoOnlyWithAnAutoCreatedForm(bool autoCreate)
    {
        var source = """
            public class InstantiationProcessor(IInstanceClient instanceClient) : IInstantiationProcessor
            {
                public async Task DataCreation(Instance instance, object data, Dictionary<string, string>? prefill)
                {
                    await instanceClient.UpdateDataValue(instance, "status", "mottatt");
                }
            }
            """;
        _app.Write(HookPath, InApp(source));
        _app.Write(MetadataPath, AutoCreatedForm(autoCreate));

        var result = Port(AppFolder);

        Assert.Equal(InApp(source), _app.Read(HookPath));
        Assert.Equal(
            autoCreate
                ?
                [
                    At(
                        source,
                        "await instanceClient.UpdateDataValue(instance, \"status\", \"mottatt\");",
                        "TODO",
                        "IInstanceClient.UpdateDataValue writes to Storage in InstantiationProcessor.DataCreation, which v9 also runs in the process transition when a task with an autoCreate data type starts. A direct write saves data values separately, even if the step later fails. Implement DataCreation(IInstanceDataMutator, object, Dictionary<string, string>?) and set the values on dataMutator.Instance.DataValues so they are saved with the step."
                    ),
                ]
                : [],
            result.Messages.Where(static message => message.Status == "TODO")
        );
    }

    [Theory]
    [InlineData(
        "client.UpdateSubstatus(id.InstanceOwnerPartyId, id.InstanceGuid, new Substatus { Label = \"mottatt\" })",
        "setting the instance substatus is not yet supported and will be added to the instance data mutator"
    )]
    [InlineData(
        "dataClient.Update(instance, instance.Data.First())",
        "updating data element metadata or tags is not yet supported and will be added to the instance data mutator"
    )]
    [InlineData(
        "client.AddCompleteConfirmation(id.InstanceOwnerPartyId, id.InstanceGuid)",
        "if confirmation belongs at process end, set onProcessEnd.confirm to true and grant the service owner complete at the end event"
    )]
    public void DataCreation_DoesNotSuggestANonexistentMutatorOperation(string write, string advice)
    {
        var source = $$"""
            public class Processor(IInstanceClient client, IDataClient dataClient) : IInstantiationProcessor
            {
                public async Task DataCreation(Instance instance, object data, Dictionary<string, string>? prefill)
                {
                    var id = new InstanceIdentifier(instance);
                    await {{write}};
                }
            }
            """;
        _app.Write(HookPath, InApp(source));
        _app.Write(MetadataPath, AutoCreatedForm(autoCreate: true));

        var result = Port(AppFolder);

        Assert.EndsWith(advice + ".", Assert.Single(result.Todos), StringComparison.Ordinal);
    }

    [Fact]
    public void AReadInDataCreation_IsNotReported()
    {
        var source = """
            public class InstantiationProcessor(IInstanceClient instanceClient) : IInstantiationProcessor
            {
                public async Task DataCreation(Instance instance, object data, Dictionary<string, string>? prefill)
                {
                    var id = new InstanceIdentifier(instance);
                    var stored = await instanceClient.GetInstance("app", "org", id.InstanceOwnerPartyId, id.InstanceGuid);
                    Console.WriteLine(stored.Id);
                }
            }
            """;
        _app.Write(HookPath, InApp(source));
        _app.Write(MetadataPath, AutoCreatedForm(autoCreate: true));

        var result = Port(AppFolder);

        Assert.Equal(InApp(source), _app.Read(HookPath));
        Assert.Empty(result.Todos);
    }

    private static string AutoCreatedForm(bool autoCreate) =>
        $$"""
            {
              "id": "nfk/app",
              "dataTypes": [
                {
                  "id": "skjema",
                  "appLogic": {
                    "classRef": "App.Logic.Model",
                    "autoCreate": {{(autoCreate ? "true" : "false")}}
                  }
                }
              ]
            }
            """;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheCallerRead_InADataCreation_IsATodoOnlyWithAnAutoCreatedForm(bool autoCreate)
    {
        // nfk ×15 InstantiationProcessor reading IAuthenticationContext.Current. Without an auto-created form,
        // DataCreation runs only on the user's own requests.
        var source = """
            public class InstantiationProcessor(Altinn.App.Core.Features.Auth.IAuthenticationContext authenticationContext, ILogger<InstantiationProcessor> logger) : IInstantiationProcessor
            {
                public Task DataCreation(Instance instance, object data, Dictionary<string, string>? prefill)
                {
                    logger.LogInformation("{Caller}", authenticationContext.Current);
                    return Task.CompletedTask;
                }
            }
            """;
        _app.Write(HookPath, InApp(source));
        _app.Write(MetadataPath, AutoCreatedForm(autoCreate));

        var result = Port(AppFolder);

        Assert.Equal(
            autoCreate
                ?
                [
                    At(
                        source,
                        "logger.LogInformation(\"{Caller}\", authenticationContext.Current);",
                        "TODO",
                        "reads IAuthenticationContext.Current in InstantiationProcessor.DataCreation. "
                            + CallerIdentityGuidance
                    ),
                ]
                : [],
            result.Messages.Where(static message =>
                message.Text.Contains("IAuthenticationContext.Current", StringComparison.Ordinal)
            )
        );
    }
}
