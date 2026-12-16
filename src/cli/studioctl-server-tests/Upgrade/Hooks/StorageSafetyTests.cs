using Altinn.Studio.Common.AppTesting;
using static Studioctl.Tests.Upgrade.Hooks.StorageExamples;

namespace Studioctl.Tests.Upgrade.Hooks;

public sealed class StorageSafetyTests
{
    [Fact]
    public async Task AConditionalWriteAfterEditingCollectionItemsStillReplacesTheForm()
    {
        var result = await Run(
            """
            var key = new InstanceIdentifier(instance);
            var id = Guid.Parse(instance.Data.First().Id);
            var draft = await data.GetFormData(key.InstanceGuid, typeof(Draft), instance.Org, instance.AppId, key.InstanceOwnerPartyId, id) as Draft;
            if (draft != null)
            {
                bool changed = false;
                foreach (var item in draft.Items)
                {
                    item.Count++;
                    changed = true;
                }
                if (changed)
                {
                    await data.UpdateData(draft, key.InstanceGuid, typeof(Draft), instance.Org, instance.AppId, key.InstanceOwnerPartyId, id);
                }
            }
            """,
            "public class Draft { public List<Form> Items { get; } = new(); }"
        );
        Assert.Contains("ReplaceFormData(dataMutator, new DataElementIdentifier(id), draft)", result.Text(HookPath));
        Assert.Contains(
            result.Warnings,
            w =>
                w.EndsWith(
                    "IDataClient.UpdateData now makes draft the element's form with dataMutator.ReplaceFormData. v8 saved draft as it was here; v9 saves it as it is when the step ends, so later changes to it are saved too.",
                    StringComparison.Ordinal
                )
        );
        result.Compiles(Target.Value);
    }

    [Fact]
    public async Task ADeleteUsingATryParseResultKeepsTheHandEdit()
    {
        var result = await Run(
            """
            var key = new InstanceIdentifier(instance);
            foreach (var item in instance.Data.ToList())
            {
                if (!Guid.TryParse(item.Id, out var id)) continue;
                await data.DeleteData(key.InstanceOwnerPartyId, key.InstanceGuid, id, false);
                instance.Data.Remove(item);
            }
            """
        );
        Assert.Contains("RemoveDataElement(", result.Text(HookPath));
        Assert.Contains("instance.Data.Remove(item);", result.Text(HookPath));
        Assert.Contains(
            result.Warnings,
            w =>
                w.EndsWith(
                    "this changes instance.Data by hand; the mutator's Instance is the engine's view, and the change is not saved.",
                    StringComparison.Ordinal
                )
        );
        result.Compiles(Target.Value);
    }

    [Fact]
    public async Task AnUnusedClientAssignedInsideAConstructorBlockIsRemoved()
    {
        const string source = """
            public class Hook : IProcessTaskEnd
            {
                private readonly IInstanceClient _client;
                public Hook(IInstanceClient client)
                {
                    {
                        _client = client;
                    }
                }

                public async Task End(string taskId, Instance instance)
                {
                    await Save(instance);
                }

                private async Task Save(Instance instance)
                {
                    await _client.UpdateDataValue(instance, "status", "done");
                }
            }
            """;
        var result = await ConvertHooks(TestApp.Empty().WithFile("App/" + HookPath, InApp(source)));
        Assert.DoesNotContain("IInstanceClient", result.Text(HookPath));
        Assert.DoesNotContain("_client", result.Text(HookPath));
        Assert.Contains(
            At(source, "private readonly", "WARN", "removed the IInstanceClient that Hook no longer uses."),
            result.Messages
        );
        result.Compiles(Target.Value);
    }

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
    [InlineData("var model = await data.GetFormData<Form>(instance, element); Reset(out model);")]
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
            static void Reset(out Form form) => form = new();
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

    [Fact]
    public async Task AnUpdateAfterReadingTaskResultIsNotProvenRedundant()
    {
        var result = await Run(
            """
            var element = data.LockDataElement(new InstanceIdentifier(instance), new Guid(instance.Data.First().Id)).Result;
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
    [InlineData(
        "await data.UpdateFormData(instance, new Form(), instance.Data.First(d => d.DataType == \"a\" || d.DataType == taskId));"
    )]
    [InlineData(
        "await Save(instance, instance.Data.First(d => d.DataType == \"a\")); await Save(instance, instance.Data.First());"
    )]
    public async Task AnIncompleteLookupCannotRuleOutTheAddedForm(string calls)
    {
        var result = await Run(
            $$"""
            var added = new Form();
            await data.InsertFormData(instance, "b", added);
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
        Assert.Contains(result.Warnings, t => t.Contains("UpdateDataValues now sets each value"));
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

    [Theory]
    [InlineData("form.Total = taskId;", "if (instance.Data.Count == 0) return null;")]
    [InlineData("form.Count++;", "")]
    [InlineData("--form.Count;", "")]
    public async Task AChangedFormFromAHelperMayBeSavedOnAnEarlyReturn(string change, string guard)
    {
        var result = await Run(
            $$"""
            var form = await Read(instance);
            if (form == null) return;
            {{change}}
            if (taskId == "skip") return;
            await data.UpdateFormData(instance, form, instance.Data.First(d => d.DataType == "b"));
            """,
            $$"""
            async Task<Form?> Read(Instance instance)
            {
                {{guard}}
                var model = await data.GetFormData<Form>(instance, instance.Data.First(d => d.DataType == "a"));
                return model;
            }
            """
        );
        Assert.Contains(result.Todos, t => t.Contains("This return skips the write of form"));
        Assert.Contains(result.Todos, t => t.Contains("read from a, changed and written to b"));
    }

    [Fact]
    public async Task ARefusedHelperWriteDoesNotHideTheMovedOne()
    {
        var result = await Run(
            """
            var form = await data.GetFormData<Form>(instance, instance.Data.First(d => d.DataType == "a"));
            form.Total = taskId;
            await Save(instance, form);
            """,
            """
            async Task Save(Instance instance, Form form)
            {
                await data.UpdateFormData(instance, form, instance.Data.First(d => d.DataType == "b"));
                await data.UpdateFormData(instance, form, instance.Data.First(d => d.DataType == "c"), StorageAuthenticationMethod.CurrentUser());
            }
            """
        );
        Assert.Contains(result.Todos, t => t.Contains("read from a, changed and written to b"));
    }

    [Fact]
    public async Task ADirectValueReadCanSeeAnEarlierMutation()
    {
        var result = await Run(
            """
            var element = instance.Data.First();
            var form = await data.GetFormData<Form>(instance, element);
            form.Count++;
            Console.WriteLine((await data.GetFormData<Form>(instance, element)).Count);
            """
        );
        Assert.Contains(result.Todos, t => t.Contains("same object as the other read"));
    }

    [Fact]
    public async Task ADeleteInALoopCanAffectFilteringAndLaterReads()
    {
        var result = await Run(
            """
            var id = new InstanceIdentifier(instance);
            foreach (var element in instance.Data.ToList())
            {
                await data.DeleteData(id.InstanceOwnerPartyId, id.InstanceGuid, Guid.Parse(element.Id), false);
            }
            instance.Data.RemoveAll(e => e.DataType == "a");
            Console.WriteLine(instance.Data.Count);
            """
        );
        Assert.Contains(result.Todos, t => t.Contains("Check this RemoveAll predicate"));
        Assert.Contains(result.Warnings, t => t.Contains("stays in instance.Data until the step is saved"));
    }

    [Fact]
    public async Task ARepeatedLookupIsNotProofOfRemovingTheSameElement()
    {
        var result = await Run(
            """
            var id = new InstanceIdentifier(instance);
            await data.DeleteData(id.InstanceOwnerPartyId, id.InstanceGuid, Guid.Parse(instance.Data.First().Id), false);
            instance.Data.Remove(instance.Data.First());
            instance.Data.Remove(instance.Data.Last());
            """
        );
        Assert.Contains("instance.Data.Remove(instance.Data.First())", result.Text(HookPath));
        Assert.DoesNotContain(result.Todos, t => t.Contains("Remove("));
        Assert.Contains(result.Warnings, t => t.Contains("stays in instance.Data"));
    }
}
