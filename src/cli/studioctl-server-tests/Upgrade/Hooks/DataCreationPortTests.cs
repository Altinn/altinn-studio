using Altinn.Studio.Common.AppTesting;
using static Studioctl.Tests.Upgrade.Hooks.StorageExamples;

namespace Studioctl.Tests.Upgrade.Hooks;

public sealed class DataCreationPortTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AWriteInDataCreation_StaysAsItIs_AndIsATodoOnlyWithAnAutoCreatedForm(bool autoCreate)
    {
        var app = TestApp.Empty();
        var source = """
            public class InstantiationProcessor(IInstanceClient instanceClient) : IInstantiationProcessor
            {
                public async Task DataCreation(Instance instance, object data, Dictionary<string, string>? prefill)
                {
                    await instanceClient.UpdateDataValue(instance, "status", "mottatt");
                }
            }
            """;
        app = app.WithFile("App/" + HookPath, InApp(source));
        app = app.WithFile("App/" + MetadataPath, AutoCreatedForm(autoCreate));

        var result = await ConvertHooks(app);

        Assert.Equal(InApp(source), result.Text(HookPath));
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
    public async Task DataCreation_DoesNotSuggestANonexistentMutatorOperation(string write, string advice)
    {
        var app = TestApp.Empty();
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
        app = app.WithFile("App/" + HookPath, InApp(source));
        app = app.WithFile("App/" + MetadataPath, AutoCreatedForm(autoCreate: true));

        var result = await ConvertHooks(app);

        Assert.EndsWith(advice + ".", Assert.Single(result.Todos), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AReadInDataCreation_IsNotReported()
    {
        var app = TestApp.Empty();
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
        app = app.WithFile("App/" + HookPath, InApp(source));
        app = app.WithFile("App/" + MetadataPath, AutoCreatedForm(autoCreate: true));

        var result = await ConvertHooks(app);

        Assert.Equal(InApp(source), result.Text(HookPath));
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
    public async Task TheCallerRead_InADataCreation_IsATodoOnlyWithAnAutoCreatedForm(bool autoCreate)
    {
        var app = TestApp.Empty();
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
        app = app.WithFile("App/" + HookPath, InApp(source));
        app = app.WithFile("App/" + MetadataPath, AutoCreatedForm(autoCreate));

        var result = await ConvertHooks(app);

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
