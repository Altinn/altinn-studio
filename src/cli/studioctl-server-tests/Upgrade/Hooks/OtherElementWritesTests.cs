using Altinn.Studio.Common.AppTesting;
using static Studioctl.Tests.Upgrade.Hooks.StorageExamples;

namespace Studioctl.Tests.Upgrade.Hooks;

public sealed class OtherElementWritesTests
{
    private const string Helpers = """
            private async Task<T> GetDataModel<T>(string dataModelName, Instance instance) where T : class
            {
                var dataElement = instance.Data.First(de => de.DataType == dataModelName);
                var formData = await dataClient.GetFormData(instance, dataElement);
                return formData as T ?? throw new NullReferenceException();
            }

            private async Task UpdateDataModel<T>(T dataModel, string dataModelName, Instance instance)
            {
                var dataElement = instance.Data.First(de => de.DataType == dataModelName);
                await dataClient.UpdateFormData(instance, dataModel, dataElement);
            }
        """;

    /// <summary>A task end hook with <paramref name="body"/> and <paramref name="members"/>.</summary>
    private static string Hook(string body, string members = "") =>
        $$"""
            public class Model { public string? Shadow { get; set; } }

            public class ProcessTaskEnd(IDataClient dataClient) : IProcessTaskEnd
            {
                public async Task End(string taskId, Instance instance)
                {
                    var main = instance.Data.First(d => d.DataType == "datamodel");
                    var copy = instance.Data.First(d => d.DataType == "copy");
            {{body}}
                }
            {{members}}
            }
            """;

    [Theory]
    [InlineData("schema.Shadow = taskId; if (schema.Shadow != \"0\") return;", true)]
    [InlineData("if (taskId != \"0\") return; schema.Shadow = taskId;", false)]
    [InlineData("schema.Shadow = taskId; await Save(instance, schema); if (taskId != \"0\") return;", false)]
    [InlineData("if (taskId == \"0\") { schema.Shadow = taskId; } else return;", false)]
    [InlineData("Action a = () => { schema.Shadow = taskId; if (schema.Shadow != \"0\") return; };", false)]
    public async Task AReturnThatSkipsTheWriteAfterAChange_GetsATodoEvenWhenHelpersReadAndWrite(
        string guard,
        bool skips
    )
    {
        var app = TestApp.Empty();
        var source = Hook(
            $$"""
                    var schema = await Fetch(instance, "datamodel");
                    if (taskId == "Task_1")
                    {
                        {{guard}}
                        schema.Shadow = "done";
                    }
                    await Save(instance, schema);
            """,
            """
                private async Task<Model> Fetch(Instance instance, string dataType)
                {
                    var element = instance.Data.First(d => d.DataType.Equals(dataType));
                    var data = await dataClient.GetFormData(instance, element);
                    return (Model)data;
                }

                private async Task Save(Instance instance, Model data)
                {
                    var element = instance.Data.First(d => d.DataType.Equals("datamodel"));
                    var id = new InstanceIdentifier(instance);
                    await dataClient.UpdateData(data, id.InstanceGuid, typeof(Model), instance.Org, instance.AppId, id.InstanceOwnerPartyId, new Guid(element.Id));
                }
            """
        );
        app = app.WithFile("App/" + HookPath, InApp(source));

        var result = await ConvertHooks(app);

        var expected = At(
            source,
            guard,
            "TODO",
            "This return skips the write of schema. v9 saves changes made to schema before the return. To keep the v8 behavior, change a copy and save it only on the original write path."
        );
        Assert.Equal(skips, result.Messages.Contains(expected));
        result.Compiles(Target.Value);
    }

    public static TheoryData<string, string, string> Reported =>
        new()
        {
            {
                "read and written through helpers that take the data type",
                Hook(
                    """
                            var schema = await GetDataModel<Model>("datamodel", instance);
                            schema.Shadow = null;
                            await UpdateDataModel(schema, "copy", instance);
                    """,
                    Helpers
                ),
                "await UpdateDataModel(schema, \"copy\", instance);"
            },
            {
                "read and written in the method itself",
                Hook(
                    """
                            var schema = (Model)await dataClient.GetFormData(instance, main);
                            schema.Shadow = null;
                            await dataClient.UpdateFormData(instance, schema, copy);
                    """
                ),
                "await dataClient.UpdateFormData(instance, schema, copy);"
            },
            {
                "written back to its own element before the change",
                Hook(
                    """
                            var schema = (Model)await dataClient.GetFormData(instance, main);
                            await dataClient.UpdateFormData(instance, schema, main);
                            schema.Shadow = null;
                            await dataClient.UpdateFormData(instance, schema, copy);
                    """
                ),
                "await dataClient.UpdateFormData(instance, schema, copy);"
            },
        };

    [Theory]
    [MemberData(nameof(Reported))]
    public async Task AFormChangedAndWrittenToAnotherDataTypeOnly_GetsATodoAtTheWrite(
        string label,
        string source,
        string write
    )
    {
        var app = TestApp.Empty();
        _ = label;
        app = app.WithFile("App/" + HookPath, InApp(source));

        var result = await ConvertHooks(app);

        Assert.Contains(
            At(
                source,
                write,
                "TODO",
                "schema is read from datamodel, changed and written to copy. v8 saved the changes in copy only; v9 saves them in datamodel too, since dataMutator.GetFormData returns the model the transition saves. To keep datamodel as it was, change a copy of schema."
            ),
            result.Messages
        );
        result.Compiles(Target.Value);
    }

    public static TheoryData<string, string> NotReported =>
        new()
        {
            {
                "written back to its own element after the change",
                Hook(
                    """
                            var schema = (Model)await dataClient.GetFormData(instance, main);
                            schema.Shadow = null;
                            await dataClient.UpdateFormData(instance, schema, copy);
                            await dataClient.UpdateFormData(instance, schema, main);
                    """
                )
            },
            {
                "not changed before the write",
                Hook(
                    """
                            var schema = (Model)await dataClient.GetFormData(instance, main);
                            await dataClient.UpdateFormData(instance, schema, copy);
                    """
                )
            },
            {
                "written to the data type it was read from",
                Hook(
                    """
                            var schema = await GetDataModel<Model>("datamodel", instance);
                            schema.Shadow = null;
                            await UpdateDataModel(schema, "datamodel", instance);
                    """,
                    Helpers
                )
            },
            {
                "the local holds another object at the write",
                Hook(
                    """
                            var schema = (Model)await dataClient.GetFormData(instance, main);
                            schema = new Model();
                            schema.Shadow = "x";
                            await dataClient.UpdateFormData(instance, schema, copy);
                    """
                )
            },
            {
                "read through a helper that returns another object than it read",
                Hook(
                    """
                            var schema = await GetDataModel("datamodel", instance);
                            schema.Shadow = null;
                            await dataClient.UpdateFormData(instance, schema, copy);
                    """,
                    """
                        private async Task<Model> GetDataModel(string dataModelName, Instance instance)
                        {
                            var dataElement = instance.Data.First(de => de.DataType == dataModelName);
                            var formData = (Model)await dataClient.GetFormData(instance, dataElement);
                            return new Model { Shadow = formData.Shadow };
                        }
                    """
                )
            },
        };

    [Theory]
    [MemberData(nameof(NotReported))]
    public async Task AFormWrittenToAnotherDataType_GetsNoTodo_WhenV9SavesWhatV8Saved(string label, string source)
    {
        var app = TestApp.Empty();
        _ = label;
        app = app.WithFile("App/" + HookPath, InApp(source));

        var result = await ConvertHooks(app);

        Assert.DoesNotContain(
            result.Messages,
            message => message.Text.Contains("changed and written to", StringComparison.Ordinal)
        );
        result.Compiles(Target.Value);
    }

    [Fact]
    public async Task AFormWriteThatStays_SaysThatLaterChangesAreSaved()
    {
        var app = TestApp.Empty();
        var source = Hook(
            """
                    var schema = new Model();
                    await dataClient.UpdateFormData(instance, schema, main);
            """
        );
        app = app.WithFile("App/" + HookPath, InApp(source));

        var result = await ConvertHooks(app);

        Assert.Contains(
            At(
                source,
                "await dataClient.UpdateFormData(instance, schema, main);",
                "WARN",
                "IDataClient.UpdateFormData now makes schema the element's form with dataMutator.ReplaceFormData. v8 saved schema as it was here; v9 saves it as it is when the step ends, so later changes to it are saved too."
            ),
            result.Messages
        );
        result.Compiles(Target.Value);
    }
}
