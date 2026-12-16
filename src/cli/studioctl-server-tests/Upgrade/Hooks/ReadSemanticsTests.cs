using Altinn.Studio.Common.AppTesting;
using static Studioctl.Tests.Upgrade.Hooks.StorageExamples;

namespace Studioctl.Tests.Upgrade.Hooks;

public sealed class ReadSemanticsTests
{
    public static TheoryData<string, bool, string, string> Rewrites =>
        new()
        {
            {
                "a read that only reads values, live",
                false,
                """
                    public class Model { public Inner? Skjemainnhold { get; set; } }
                    public class Inner { public string? regnskapsaar { get; set; } }

                    public class ProcessTaskEnd(IDataClient dataClient, IInstanceClient instanceClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            var element = instance.Data.Find(e => e.DataType == "Hovedskjema")!;
                            var formData = await dataClient.GetFormData<Model>(instance, element);
                            var regnskapsaar = formData?.Skjemainnhold?.regnskapsaar;
                            if (regnskapsaar is null) return;
                            await instanceClient.UpdateDataValue(instance, "regnskapsaar", regnskapsaar);
                        }
                    }
                    """,
                $$"""
                    public class Model { public Inner? Skjemainnhold { get; set; } }
                    public class Inner { public string? regnskapsaar { get; set; } }

                    public class ProcessTaskEnd : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            {{IInstanceDataMutator}} dataMutator = context.InstanceDataMutator;
                            Instance instance = dataMutator.Instance;
                            var element = instance.Data.Find(e => e.DataType == "Hovedskjema")!;
                            var formData = await dataMutator.GetFormData<Model>(element);
                            var regnskapsaar = formData?.Skjemainnhold?.regnskapsaar;
                            if (regnskapsaar is null) return {{HandlerResult}}.Success();
                            (dataMutator.Instance.DataValues ??= new())["regnskapsaar"] = regnskapsaar;
                            return {{HandlerResult}}.Success();
                        }
                    }
                    """
            },
            {
                "a read that is changed and written with the obsolete overloads: the write stays",
                false,
                """
                    public class Form { public string? Name { get; set; } }

                    public class ProcessTaskEnd(IDataClient iData) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            var instanceOwnerPartyId = int.Parse(instance.InstanceOwner.PartyId);
                            var dataElement = instance.Data.Find(d => d.DataType == "datamodel")!;
                            var form = await GetForm(instanceOwnerPartyId, dataElement);
                            form.Name = "x";
                            await iData.UpdateData(form, new Guid(dataElement.InstanceGuid), typeof(Form), instance.Org, instance.AppId, instanceOwnerPartyId, Guid.Parse(dataElement.Id));
                        }

                        private async Task<Form> GetForm(int partyId, DataElement dataElement) =>
                            (Form)await iData.GetFormData(new Guid(dataElement.InstanceGuid), typeof(Form), "org", "app", partyId, Guid.Parse(dataElement.Id));
                    }
                    """,
                $$"""
                    public class Form { public string? Name { get; set; } }

                    public class ProcessTaskEnd : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            {{IInstanceDataMutator}} dataMutator = context.InstanceDataMutator;
                            Instance instance = dataMutator.Instance;
                            var instanceOwnerPartyId = int.Parse(instance.InstanceOwner.PartyId);
                            var dataElement = instance.Data.Find(d => d.DataType == "datamodel")!;
                            var form = await GetForm(dataMutator, instanceOwnerPartyId, dataElement);
                            form.Name = "x";
                            await {{IInstanceDataMutatorExtensions}}.ReplaceFormData(dataMutator, dataElement, form);
                            return {{HandlerResult}}.Success();
                        }

                        private async Task<Form> GetForm({{IInstanceDataMutator}} dataMutator, int partyId, DataElement dataElement) =>
                            (Form)await dataMutator.GetFormData(dataElement);
                    }
                    """
            },
            {
                "read, change and write back, with a return before the change (W4)",
                false,
                """
                    public class model { public string? A { get; set; } }

                    public static class ArkivMetadataPopulator
                    {
                        public static void Populate(model m, Instance instance) => m.A = instance.Id;
                    }

                    public class ArkivMetadataPopulationOnTaskEnd(IDataClient dataClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            var dataElement = instance.Data.First(d => d.DataType == "model");
                            var data = await dataClient.GetFormData(instance, dataElement);
                            if (data is not model model)
                                return;
                            ArkivMetadataPopulator.Populate(model, instance);
                            await dataClient.UpdateFormData(instance, data, dataElement);
                        }
                    }
                    """,
                $$"""
                    public class model { public string? A { get; set; } }

                    public static class ArkivMetadataPopulator
                    {
                        public static void Populate(model m, Instance instance) => m.A = instance.Id;
                    }

                    public class ArkivMetadataPopulationOnTaskEnd : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            {{IInstanceDataMutator}} dataMutator = context.InstanceDataMutator;
                            Instance instance = dataMutator.Instance;
                            var dataElement = instance.Data.First(d => d.DataType == "model");
                            var data = await dataMutator.GetFormData(dataElement);
                            if (data is not model model)
                                return {{HandlerResult}}.Success();
                            ArkivMetadataPopulator.Populate(model, instance);
                            return {{HandlerResult}}.Success();
                        }
                    }
                    """
            },
            {
                "read, change and write back, then a value read",
                false,
                """
                    public class Model { public string? Sak { get; set; } }

                    public class ProcessEndHandler(IDataClient dataClient, ILogger<ProcessEndHandler> logger) : IProcessEnd
                    {
                        public async Task End(Instance instance, List<InstanceEvent>? events)
                        {
                            var dataElement = instance.Data.First(d => d.DataType == "model");
                            var dataModel = (Model)await dataClient.GetFormData(instance, dataElement);
                            dataModel.Sak = "123";
                            await dataClient.UpdateFormData(instance, dataModel, dataElement);
                            logger.LogInformation("Saved {Sak}", dataModel.Sak);
                        }
                    }
                    """,
                $$"""
                    public class Model { public string? Sak { get; set; } }

                    public class ProcessEndHandler(ILogger<ProcessEndHandler> logger) : {{IOnProcessEndedHandler}}
                    {
                        public async Task<{{HandlerResult}}> Execute({{OnProcessEndedContext}} context)
                        {
                            {{IInstanceDataMutator}} dataMutator = context.InstanceDataMutator;
                            Instance instance = dataMutator.Instance;
                            var dataElement = instance.Data.First(d => d.DataType == "model");
                            var dataModel = (Model)await dataMutator.GetFormData(dataElement);
                            dataModel.Sak = "123";
                            logger.LogInformation("Saved {Sak}", dataModel.Sak);
                            return {{HandlerResult}}.Success();
                        }
                    }
                    """
            },
            {
                "a change outside the block of the write: the write stays",
                false,
                """
                    public class Model { public string? A { get; set; } public string? B { get; set; } }

                    public class ProcessTaskEnd(IDataClient dataClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            var dataElement = instance.Data.First(d => d.DataType == "model");
                            var dataModel = (Model)await dataClient.GetFormData(instance, dataElement);
                            dataModel.A = "a";
                            if (taskId == "Task_1")
                            {
                                dataModel.B = "b";
                                await dataClient.UpdateFormData(instance, dataModel, dataElement);
                            }
                        }
                    }
                    """,
                $$"""
                    public class Model { public string? A { get; set; } public string? B { get; set; } }

                    public class ProcessTaskEnd : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            string taskId = context.TaskId;
                            {{IInstanceDataMutator}} dataMutator = context.InstanceDataMutator;
                            Instance instance = dataMutator.Instance;
                            var dataElement = instance.Data.First(d => d.DataType == "model");
                            var dataModel = (Model)await dataMutator.GetFormData(dataElement);
                            dataModel.A = "a";
                            if (taskId == "Task_1")
                            {
                                dataModel.B = "b";
                                await {{IInstanceDataMutatorExtensions}}.ReplaceFormData(dataMutator, dataElement, dataModel);
                            }
                            return {{HandlerResult}}.Success();
                        }
                    }
                    """
            },
            {
                "a return between the change and the write",
                true,
                """
                    public class Form { public string? A { get; set; } }

                    public class ProcessTaskEnd(IDataClient dataClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            var dataElement = instance.Data.First(d => d.DataType == "form");
                            var form = (Form)await dataClient.GetFormData(instance, dataElement);
                            form.A = "a";
                            if (taskId != "Task_1")
                                return;
                            await dataClient.UpdateFormData(instance, form, dataElement);
                        }
                    }
                    """,
                $$"""
                    public class Form { public string? A { get; set; } }

                    public class ProcessTaskEnd : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            string taskId = context.TaskId;
                            {{IInstanceDataMutator}} dataMutator = context.InstanceDataMutator;
                            Instance instance = dataMutator.Instance;
                            var dataElement = instance.Data.First(d => d.DataType == "form");
                            var form = (Form)await dataMutator.GetFormData(dataElement);
                            form.A = "a";
                            if (taskId != "Task_1")
                                return {{HandlerResult}}.Success();
                            await {{IInstanceDataMutatorExtensions}}.ReplaceFormData(dataMutator, dataElement, form);
                            return {{HandlerResult}}.Success();
                        }
                    }
                    """
            },
            {
                "a write back in a try whose catch goes on without it: the write stays",
                false,
                """
                    public class Skjema { public string? A { get; set; } }

                    public class ProcessTaskEnd(IDataClient dataClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            var el = instance.Data[0];
                            var data = await dataClient.GetFormData(instance, el);
                            if (data is not Skjema s)
                                return;
                            try
                            {
                                s.A = "x";
                                Validate(s);
                                await dataClient.UpdateFormData(instance, s, el);
                            }
                            catch (InvalidOperationException)
                            {
                            }
                        }

                        private static void Validate(Skjema s)
                        {
                            if (s.A == "x") throw new InvalidOperationException();
                        }
                    }
                    """,
                $$"""
                    public class Skjema { public string? A { get; set; } }

                    public class ProcessTaskEnd : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            {{IInstanceDataMutator}} dataMutator = context.InstanceDataMutator;
                            Instance instance = dataMutator.Instance;
                            var el = instance.Data[0];
                            var data = await dataMutator.GetFormData(el);
                            if (data is not Skjema s)
                                return {{HandlerResult}}.Success();
                            try
                            {
                                s.A = "x";
                                Validate(s);
                                await {{IInstanceDataMutatorExtensions}}.ReplaceFormData(dataMutator, el, s);
                            }
                            catch (InvalidOperationException)
                            {
                            }
                            return {{HandlerResult}}.Success();
                        }

                        private static void Validate(Skjema s)
                        {
                            if (s.A == "x") throw new InvalidOperationException();
                        }
                    }
                    """
            },
        };

    [Theory]
    [MemberData(nameof(Rewrites))]
    public async Task TheRead_ReadsTheModelTheTransitionSaves(
        string label,
        bool skipsWrite,
        string before,
        string after
    )
    {
        var app = TestApp.Empty();
        _ = label;
        app = app.WithFile("App/" + HookPath, InApp(before));

        var result = await ConvertHooks(app);

        Assert.Equal(InHandlerFile(after), result.Text(HookPath));
        Assert.Equal(
            skipsWrite,
            result.Todos.Any(todo => todo.Contains("This return skips the write of form.", StringComparison.Ordinal))
        );
        Assert.Equal(skipsWrite ? 1 : 0, result.Todos.Count());
        result.Compiles(Target.Value);
    }

    [Fact]
    public async Task AChangeTheCodeMayNotWrite_IsReportedAtTheRead()
    {
        var app = TestApp.Empty();
        var source = """
            public class Model { public string? A { get; set; } }

            public class ProcessTaskEnd(IDataClient dataClient) : IProcessTaskEnd
            {
                public async Task End(string taskId, Instance instance)
                {
                    var dataElement = instance.Data.First(d => d.DataType == "model");
                    var dataModel = (Model)await dataClient.GetFormData(instance, dataElement);
                    dataModel.A = "a";
                    if (taskId == "Task_1")
                    {
                        await dataClient.UpdateFormData(instance, dataModel, dataElement);
                    }
                }
            }
            """;
        app = app.WithFile("App/" + HookPath, InApp(source));

        var result = await ConvertHooks(app);

        Assert.Contains(
            At(
                source,
                "var dataModel = (Model)await dataClient.GetFormData(instance, dataElement);",
                "WARN",
                "IDataClient.GetFormData now reads the form with dataMutator.GetFormData, which returns the model the transition saves: a change to it is saved also where the code does not write it. v8 saved only what the code wrote."
            ),
            result.Messages
        );
        Assert.Empty(result.Todos);
        result.Compiles(Target.Value);
    }

    [Fact]
    public async Task AChangePassedToAHelper_DoesNotClaimTheModelWasNeverWritten()
    {
        var app = TestApp.Empty();
        var source = """
            public class Model { public string? Name { get; set; } }

            public class Hook(IDataClient client) : IProcessTaskEnd
            {
                public async Task End(string taskId, Instance instance)
                {
                    var model = await client.GetFormData<Model>(instance, instance.Data[0]);
                    model.Name ??= "unknown";
                    await Save(instance, model);
                }

                private async Task Save(Instance instance, Model data) =>
                    await client.UpdateFormData(instance, data, instance.Data[0]);
            }
            """;
        app = app.WithFile("App/" + HookPath, InApp(source));

        var result = await ConvertHooks(app);

        Assert.Contains(
            At(
                source,
                "var model = await client.GetFormData",
                "TODO",
                "IDataClient.GetFormData now reads the form with dataMutator.GetFormData. v9 saves changes to this model even if the helper did not write them in v8. Check which changes should be saved."
            ),
            result.Messages
        );
        result.Compiles(Target.Value);
    }

    [Fact]
    public async Task AChangeTheCodeNeverWrites_GetsATodo()
    {
        var app = TestApp.Empty();
        var source = """
            public class Skjema { public int? AntallAnsatte { get; set; } public bool? HarHattAnsatte { get; set; } }

            public class ProcessTaskEnd(IDataClient dataClient) : IProcessTaskEnd
            {
                public async Task End(string taskId, Instance instance)
                {
                    var element = instance.Data.Find(d => d.DataType == "skjema")!;
                    var skjemaData = await dataClient.GetFormData(instance, element);
                    if (skjemaData is Skjema skjema && skjema.AntallAnsatte > 0)
                    {
                        skjema.HarHattAnsatte = null;
                    }
                }
            }
            """;
        app = app.WithFile("App/" + HookPath, InApp(source));

        var result = await ConvertHooks(app);

        Assert.Contains(
            "var skjemaData = await dataMutator.GetFormData(element);",
            result.Text(HookPath),
            StringComparison.Ordinal
        );
        Assert.Contains(
            At(
                source,
                "var skjemaData = await dataClient.GetFormData(instance, element);",
                "TODO",
                "IDataClient.GetFormData now reads the form with dataMutator.GetFormData, which returns the model the transition saves. The code changes it and never writes it: v8 dropped those changes, v9 saves them. Remove the changes if they should stay unsaved."
            ),
            result.Messages
        );
        result.Compiles(Target.Value);
    }

    [Fact]
    public async Task AValueReadOfAnElementThatAnotherReadChanges_GetsATodo()
    {
        var app = TestApp.Empty();
        var source = """
            public class Skjema { public string? A { get; set; } }

            public class ProcessTaskEnd(IDataClient dataClient, IInstanceClient instanceClient) : IProcessTaskEnd
            {
                public async Task End(string taskId, Instance instance)
                {
                    var el = instance.Data[0];
                    var before = (Skjema)await dataClient.GetFormData(instance, el);
                    var data = await dataClient.GetFormData(instance, el);
                    if (data is not Skjema s)
                        return;
                    s.A = "changed";
                    await dataClient.UpdateFormData(instance, s, el);
                    await instanceClient.UpdateDataValue(instance, "old", before.A);
                }
            }
            """;
        app = app.WithFile("App/" + HookPath, InApp(source));

        var result = await ConvertHooks(app);

        Assert.Contains(
            "var before = (Skjema)await dataMutator.GetFormData(el);",
            result.Text(HookPath),
            StringComparison.Ordinal
        );
        Assert.Contains(
            At(
                source,
                "var before = (Skjema)await dataClient.GetFormData(instance, el);",
                "TODO",
                "IDataClient.GetFormData now reads the form with dataMutator.GetFormData, which returns the same object as the other read of this element in this method, so it sees the changes made through that one. v8 read the form as it was stored; read the values this code needs before the form is changed."
            ),
            result.Messages
        );
        result.Compiles(Target.Value);
    }

    [Fact]
    public async Task AReadChangedAndWrittenBackInANestedBlock_LosesTheWriteBack()
    {
        var app = TestApp.Empty();
        var source = """
            public class Skjema { public string? Status { get; set; } }

            public class ProcessEndTask(IDataClient dataClient) : IProcessEnd
            {
                public async Task End(Instance instance, List<InstanceEvent>? events)
                {
                    var dataElement = instance.Data.First(d => d.DataType == "skjema");
                    var skjema = (Skjema)await dataClient.GetFormData(instance, dataElement);
                    if (skjema.Status is null)
                    {
                        skjema.Status = "ferdig";
                        await dataClient.UpdateFormData(instance, skjema, dataElement);
                    }
                }
            }
            """;
        app = app.WithFile("App/" + HookPath, InApp(source));

        var result = await ConvertHooks(app);

        Assert.Equal(
            InHandlerFile(
                $$"""
                public class Skjema { public string? Status { get; set; } }

                public class ProcessEndTask : {{IOnProcessEndedHandler}}
                {
                    public async Task<{{HandlerResult}}> Execute({{OnProcessEndedContext}} context)
                    {
                        {{IInstanceDataMutator}} dataMutator = context.InstanceDataMutator;
                        Instance instance = dataMutator.Instance;
                        var dataElement = instance.Data.First(d => d.DataType == "skjema");
                        var skjema = (Skjema)await dataMutator.GetFormData(dataElement);
                        if (skjema.Status is null)
                        {
                            skjema.Status = "ferdig";
                        }
                        return {{HandlerResult}}.Success();
                    }
                }
                """
            ),
            result.Text(HookPath)
        );
        Assert.Contains(
            At(
                source,
                "var skjema = (Skjema)await dataClient.GetFormData(instance, dataElement);",
                "WARN",
                "IDataClient.GetFormData now reads the form with dataMutator.GetFormData, and the write back at line 28 was removed: the transition saves the changed form."
            ),
            result.Messages
        );
        Assert.DoesNotContain(
            result.Messages,
            message => message.Text.Contains("now replaces the form", StringComparison.Ordinal)
        );
        result.Compiles(Target.Value);
    }
}
