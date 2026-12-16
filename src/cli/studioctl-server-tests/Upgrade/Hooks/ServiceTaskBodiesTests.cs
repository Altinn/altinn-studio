using Altinn.Studio.Common.AppTesting;
using static Studioctl.Tests.Upgrade.Hooks.StorageExamples;

namespace Studioctl.Tests.Upgrade.Hooks;

public sealed class ServiceTaskBodiesTests
{
    [Fact]
    public async Task AServiceTask_WritesThroughItsContextsMutator_AndAWriteBeforeAFailureIsWarnedAbout()
    {
        var app = TestApp.Empty();
        var source = """
            public class Model { public string? Error { get; set; } }

            public class SfagApiServiceTask(IDataClient dataClient) : Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks.IServiceTask
            {
                public string Type => "SfagApiServiceTask";

                public async Task<Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks.ServiceTaskResult> Execute(Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks.ServiceTaskContext context)
                {
                    Instance instance = context.InstanceDataMutator.Instance;
                    var dataElement = instance.Data.Find(x => x.DataType == "model")!;
                    var instanceIdentifier = new InstanceIdentifier(instance);
                    var guid = new Guid(dataElement.Id);
                    dataElement = await dataClient.UnlockDataElement(instanceIdentifier, guid);
                    dataElement = await dataClient.Update(instance, dataElement);
                    await dataClient.UpdateFormData(instance, new Model { Error = "e" }, dataElement);
                    dataElement = await dataClient.LockDataElement(instanceIdentifier, guid);
                    return Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks.ServiceTaskResult.FailedContinueProcessNext();
                }
            }
            """;
        app = app.WithFile("App/" + HookPath, InApp(source));
        app = app.WithFile(
            "App/" + MetadataPath,
            """{ "id": "org/app", "dataTypes": [ { "id": "model", "appLogic": { "classRef": "App.Logic.Model" } } ] }"""
        );

        var result = await ConvertHooks(app);

        Assert.Equal(
            InApp(
                $$"""
                public class Model { public string? Error { get; set; } }

                public class SfagApiServiceTask : Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks.IServiceTask
                {
                    public string Type => "SfagApiServiceTask";

                    public async Task<Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks.ServiceTaskResult> Execute(Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks.ServiceTaskContext context)
                    {
                        Instance instance = context.InstanceDataMutator.Instance;
                        var dataElement = instance.Data.Find(x => x.DataType == "model")!;
                        var instanceIdentifier = new InstanceIdentifier(instance);
                        var guid = new Guid(dataElement.Id);
                        await {{IInstanceDataMutatorExtensions}}.ReplaceFormData(context.InstanceDataMutator, dataElement, new Model { Error = "e" });
                        return Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks.ServiceTaskResult.FailedContinueProcessNext();
                    }
                }
                """
            ),
            result.Text(HookPath)
        );
        Assert.Contains(
            At(
                source,
                "await dataClient.UpdateFormData(instance, new Model { Error = \"e\" }, dataElement);",
                "WARN",
                "IDataClient.UpdateFormData is saved only if the service task succeeds: v9 keeps nothing from an attempt that returns a failure. If it must be stored, return ServiceTaskResult.EndTask with the action the failure leads to."
            ),
            result.Messages
        );
        result.Compiles(Target.Value);
    }
}
