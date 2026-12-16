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

    private const string Derived = """
        { "id": "org/app", "dataTypes": [{"id":"model"}],
          "dataFields": [{"id":"sum","dataTypeId":"model","path":"Total"}] }
        """;

    [Theory]
    [InlineData("instance.DataValues.Add(\"sum\", \"42\");", "derives from Total")]
    [InlineData("Populate(instance.DataValues);", "could not follow")]
    [InlineData("", "could not follow")]
    [InlineData("instance.DataValues.Add(\"key\", \"42\"); Populate(instance.DataValues);", "could not follow")]
    public async Task AnUnprovenDictionaryUpdateStaysIntact(string change, string reason)
    {
        var result = await Run(
            $$"""
            instance.DataValues ??= new();
            {{change}}
            await client.UpdateDataValues(instance, instance.DataValues);
            """,
            "static void Populate(Dictionary<string, string?> values) { }",
            Derived
        );
        var code = result.Text(HookPath);
        Assert.Contains("instance.DataValues ??= new();", code);
        Assert.Contains(change, code);
        Assert.Contains("client.UpdateDataValues", code);
        Assert.Contains(result.Todos, t => t.Contains(reason));
    }

    [Theory]
    [InlineData("instance.DataValues.Add(\"sum\", form.Total);")]
    [InlineData("instance.DataValues[\"sum\"] = form.Total;")]
    public async Task DerivedEntriesAreDroppedForBothFormsOfAssignment(string change)
    {
        var result = await Run(
            $$"""
            var form = new Form();
            instance.DataValues ??= new();
            {{change}}
            await client.UpdateDataValues(instance, instance.DataValues);
            """,
            metadata: Derived
        );
        Assert.DoesNotContain("DataValues", result.Text(HookPath));
        Assert.Contains(result.Warnings, t => t.Contains("dropped sum"));
    }

    [Fact]
    public async Task ReturningADerivedUpdateStillNeedsTheMutator()
    {
        var result = await Run(
            "var updated = await Save(instance, new Form());",
            "async Task<Instance> Save(Instance instance, Form form) => await client.UpdateDataValue(instance, \"sum\", form.Total);",
            Derived
        );
        Assert.Contains("return dataMutator.Instance;", result.Text(HookPath));
        result.Compiles(Target.Value);
    }

    [Fact]
    public async Task AClientPassedToARetainedCallStaysInjected()
    {
        var result = await Run(
            """
            await client.UpdateDataValue(instance, "k", await Read(data, instance));
            """,
            """
            public static Task<string> Read(IDataClient source, Instance instance) => Task.FromResult(instance.Id);
            public Task<string> Outside(IDataClient other, Instance instance) => Read(other, instance);
            """
        );
        Assert.Contains("Hook(IDataClient data)", result.Text(HookPath));
        result.Compiles(Target.Value);
    }

    [Theory]
    [InlineData("await GetValues()")]
    [InlineData("GetValues().Result")]
    public async Task ALoopUsesTheWrittenDictionaryArgument(string source)
    {
        var result = await Run(
            $"await client.UpdateDataValues(instance, {source});",
            "static Task<Dictionary<string,string?>> GetValues() => throw new Exception();"
        );
        Assert.Contains($" in {source})", result.Text(HookPath));
        result.Compiles(Target.Value);
    }

    [Fact]
    public async Task StreamCopyAwaitsTheStreamFirst()
    {
        var result = await Run(
            """
            await data.InsertBinaryData(instance.Id, "file", "text/plain", "file.txt", await Open());
            """,
            "static Task<Stream> Open() => throw new Exception();"
        );
        Assert.Contains("(await Open()).CopyToAsync", result.Text(HookPath));
        result.Compiles(Target.Value);
    }

    [Fact]
    public async Task AStaticallyImportedCompletedTaskIsAwaited()
    {
        var source = InApp(
            """
            using static System.Threading.Tasks.Task;
            public class Hook : IProcessTaskEnd
            {
                public Task End(string taskId, Instance instance) => CompletedTask;
            }
            """
        );
        var result = await ConvertHooks(TestApp.Empty().WithFile("App/" + HookPath, source));
        Assert.Contains("await CompletedTask;", result.Text(HookPath));
        result.Compiles(Target.Value);
    }

    [Fact]
    public async Task StreamReadsUseTheMutatorAndListsNeedManualAssembly()
    {
        var result = await Run(
            """
            var id = new InstanceIdentifier(instance);
            var element = instance.Data.First();
            Stream stream = await data.GetBinaryDataStream(id.InstanceOwnerPartyId, id.InstanceGuid, Guid.Parse(element.Id));
            var list = await data.GetBinaryDataList(id.InstanceOwnerPartyId, id.InstanceGuid);
            """
        );
        Assert.Contains(
            "new MemoryStream((await dataMutator.GetBinaryData(element)).ToArray())",
            result.Text(HookPath)
        );
        Assert.Contains(
            result.Todos,
            t =>
                t.Contains("Replace IDataClient.GetBinaryDataList by building the list from dataMutator.Instance.Data.")
        );
        result.Compiles(Target.Value);
    }
}
