using Altinn.Studio.Common.AppTesting;
using static Studioctl.Tests.Upgrade.Hooks.StorageExamples;

namespace Studioctl.Tests.Upgrade.Hooks;

public sealed class StorageSafetyTests
{
    private static Task<HookResult> Run(string body, string members = "", string metadata = "")
    {
        var source = InApp(
            $$"""
            public class Form { public string Total { get; set; } = ""; public int Count { get; set; } }
            public class Hook(IDataClient data, IInstanceClient client) : IProcessTaskEnd
            {
                {{members}}
                public async Task End(string taskId, Instance instance)
                {
                    {{body}}
                }
            }
            """
        );
        var app = TestApp.Empty().WithFile("App/" + HookPath, source);
        if (metadata.Length > 0)
            app = app.WithFile("App/" + MetadataPath, metadata);
        return ConvertHooks(app);
    }

    [Theory]
    [InlineData("var model = Copy(await data.GetFormData<Form>(instance, element));")]
    [InlineData("var model = await data.GetFormData<Form>(instance, element) ?? new Form();")]
    [InlineData("var model = await data.GetFormData<Form>(instance, element); Replace(ref model);")]
    public async Task AReplacementMustStillBeSaved(string read)
    {
        var result = await Run(
            $$"""
            var element = instance.Data.First();
            {{read}}
            model.Total = "x";
            await data.UpdateFormData(instance, model, element);
            """,
            """
            static Form Copy(Form form) => new();
            static void Replace(ref Form form) => form = new();
            """
        );
        Assert.Contains("ReplaceFormData(dataMutator, element, model)", result.Text(HookPath));
        result.Compiles(Target.Value);
    }

    [Theory]
    [InlineData("var tags = element.Tags; tags.Add(\"hoved\");")]
    [InlineData("var alias = element; alias.Tags.Add(\"hoved\");")]
    [InlineData("element = instance.Data.Last();")]
    public async Task MetadataMayHaveChangedSinceLock(string change)
    {
        var result = await Run(
            $$"""
            var element = await data.LockDataElement(new InstanceIdentifier(instance), new Guid(instance.Data.First().Id));
            {{change}}
            await data.Update(instance, element);
            """
        );
        Assert.Contains("data.Update(instance, element)", result.Text(HookPath));
        Assert.Contains(result.Todos, t => t.Contains("metadata or tags"));
    }

    [Theory]
    [InlineData(
        "Task<DataElement> pending; pending = data.LockDataElement(new InstanceIdentifier(instance), new Guid(instance.Data.First().Id)); await pending;",
        true
    )]
    [InlineData(
        "Current = await data.LockDataElement(new InstanceIdentifier(instance), new Guid(instance.Data.First().Id));",
        false
    )]
    public async Task OnlyDropAssignmentsToElements(string body, bool keep)
    {
        var result = await Run(body, "DataElement Current { get; set; } = new();");
        Assert.Equal(keep, result.Text(HookPath).Contains("data.LockDataElement"));
        result.Compiles(Target.Value);
    }

    [Theory]
    [InlineData("await Save(instance, instance.Data.First(d => d.DataType == \"a\" || d.DataType == taskId));")]
    [InlineData(
        "await Save(instance, instance.Data.First(d => d.DataType == \"a\")); await Save(instance, instance.Data.First());"
    )]
    public async Task AnIncompleteLookupCannotRuleOutTheAddedForm(string calls)
    {
        var result = await Run(
            $$"""
            await data.InsertFormData(instance, "b", new Form());
            {{calls}}
            """,
            """
            async Task Save(Instance instance, DataElement element)
            {
                await data.UpdateFormData(instance, new Form(), element);
            }
            """
        );
        Assert.Contains("data.UpdateFormData", result.Text(HookPath));
        Assert.Contains(result.Todos, t => t.Contains("ReplaceFormData cannot target"));
    }
}
