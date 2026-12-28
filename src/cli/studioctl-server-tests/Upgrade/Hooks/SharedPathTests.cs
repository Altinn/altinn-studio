using Altinn.Studio.Common.AppTesting;
using static Studioctl.Tests.Upgrade.Hooks.StorageExamples;

namespace Studioctl.Tests.Upgrade.Hooks;

public sealed class SharedPathTests
{
    [Theory]
    [InlineData("await pdf.GenerateAndStorePdf(instance, \"task\", default);", "Verify redaction")]
    [InlineData("await client.CreateInstance(\"org\", \"app\", new Instance());", "make the call idempotent")]
    public async Task SharedCallsKeepSpecificGuidance(string operation, string guidance)
    {
        var source = InApp(
            $$"""
            public class Form { }
            public class Hook(IDataClient data, IInstanceClient client, Altinn.App.Core.Internal.Pdf.IPdfService pdf) : IProcessTaskEnd
            {
                public Task End(string taskId, Instance instance) => Shared(instance);
                public Task Outside(Instance instance) => Shared(instance);
                async Task Shared(Instance instance) { {{operation}} }
            }
            """
        );
        var result = await ConvertHooks(TestApp.Empty().WithFile("App/" + HookPath, source));
        Assert.Contains(operation, result.Text(HookPath));
        Assert.Contains(result.Todos, t => t.Contains(guidance));
    }

    [Fact]
    public async Task AnUnthreadableReadStillNeedsTokenGuidance()
    {
        var source = InApp(
            """
            public class Hook(IDataClient data) : IProcessTaskEnd
            {
                public Task End(string taskId, Instance instance) => Read(instance);
                protected virtual async Task Read(Instance instance)
                {
                    await data.GetFormData(instance, instance.Data.First(), StorageAuthenticationMethod.CurrentUser());
                }
            }
            """
        );
        var result = await ConvertHooks(TestApp.Empty().WithFile("App/" + HookPath, source));
        Assert.Contains(result.Todos, t => t.Contains("OverrideAuthenticationMethod"));
    }

    [Fact]
    public async Task AValidatorCanReachAWriteBeyondTheHookDepthLimit()
    {
        var chain = string.Join(
            Environment.NewLine,
            Enumerable.Range(1, 12).Select(i => $"Task Step{i}(Instance instance) => Step{i + 1}(instance);")
        );
        var source = InApp(
            $$"""
            public class Hook(IDataClient data) : IProcessTaskEnd, ITaskValidator
            {
                public Task End(string taskId, Instance instance) => Step1(instance);
                {{chain}}
                Task Step13(Instance instance) => data.Update(instance, instance.Data.First());
                public async Task<List<object>> ValidateTask(Instance instance, string taskId, string? language)
                {
                    await Step13(instance);
                    return [];
                }
            }
            """
        );
        var result = await ConvertHooks(TestApp.Empty().WithFile("App/" + HookPath, source));
        Assert.Contains(result.Warnings, t => t.Contains("more than 12 calls deep"));
        Assert.Contains(result.Todos, t => t.Contains("409 instanceChanged"));
    }

    [Fact]
    public async Task DataCreationProbesHttpEvenWithoutAutoCreate()
    {
        var source = InApp(
            """
            public class Processor(System.Net.Http.HttpClient http) : IInstantiationProcessor
            {
                public Task DataCreation(Instance instance, object data, Dictionary<string, string>? prefill)
                    => http.PostAsync("/instances", null);
            }
            """
        );
        var result = await ConvertHooks(TestApp.Empty().WithFile("App/" + HookPath, source));
        Assert.Contains(result.Todos, t => t.Contains("HttpClient.PostAsync writes to another instance"));
    }

    [Fact]
    public async Task DataCreationDoesNotRepeatAWriteAlreadyReachedFromAHook()
    {
        var source = InApp(
            """
            public class Processor(IInstanceClient client) : IInstantiationProcessor, IProcessTaskEnd
            {
                public Task End(string taskId, Instance instance) => Save(instance);
                public Task DataCreation(Instance instance, object data, Dictionary<string, string>? prefill) => Save(instance);
                Task Save(Instance instance) => client.UpdateDataValue(instance, "k", "v");
            }
            """
        );
        var app = TestApp
            .Empty()
            .WithFile("App/" + HookPath, source)
            .WithFile(
                "App/" + MetadataPath,
                """{"id":"org/app","dataTypes":[{"id":"form","appLogic":{"autoCreate":true}}]}"""
            );
        var result = await ConvertHooks(app);
        Assert.DoesNotContain(result.Todos, t => t.Contains("writes to Storage in Processor.DataCreation"));
    }
}
