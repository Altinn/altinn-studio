using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using static Studioctl.Tests.Upgrade.Hooks.StorageExamples;

namespace Studioctl.Tests.Upgrade.Hooks;

public sealed class StorageCallRewriterTests
{
    public static TheoryData<string, string, string> Rewrites =>
        new()
        {
            {
                "UpdateDataValue",
                """
                    public class ProcessTaskEnd(IInstanceClient instanceClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            await instanceClient.UpdateDataValue(instance, "Fagsystem", "hego");
                        }
                    }
                    """,
                $$"""
                    public class ProcessTaskEnd : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            {{IInstanceDataMutator}} dataMutator = context.InstanceDataMutator;
                            (dataMutator.Instance.DataValues ??= new())["Fagsystem"] = "hego";
                            return {{HandlerResult}}.Success();
                        }
                    }
                    """
            },
            {
                "UpdateDataValues with a literal dictionary",
                """
                    public class ProcessTaskEnd(IInstanceClient instanceClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            await instanceClient.UpdateDataValues(
                                instance,
                                new Dictionary<string, string?>() { { "instantiatedVersion", "1.2" }, { "env", "prod" } }
                            );
                        }
                    }
                    """,
                $$"""
                    public class ProcessTaskEnd : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            {{IInstanceDataMutator}} dataMutator = context.InstanceDataMutator;
                            (dataMutator.Instance.DataValues ??= new())["instantiatedVersion"] = "1.2";
                            (dataMutator.Instance.DataValues ??= new())["env"] = "prod";
                            return {{HandlerResult}}.Success();
                        }
                    }
                    """
            },
            {
                "UpdateDataValues of instance.DataValues after edits, in a helper",
                """
                    public class ProcessTaskEnd(IInstanceClient instanceClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            await OppdaterDataValues(instance);
                        }

                        private async Task OppdaterDataValues(Instance instance)
                        {
                            var currentVersion = "1.0";
                            instance.DataValues ??= [];
                            instance.DataValues["validatedVersion"] = currentVersion;
                            instance.DataValues["env"] = "prod";

                            await instanceClient.UpdateDataValues(instance, instance.DataValues);
                        }
                    }
                    """,
                $$"""
                    public class ProcessTaskEnd : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            {{IInstanceDataMutator}} dataMutator = context.InstanceDataMutator;
                            await OppdaterDataValues(dataMutator);
                            return {{HandlerResult}}.Success();
                        }

                        private async Task OppdaterDataValues({{IInstanceDataMutator}} dataMutator)
                        {
                            var currentVersion = "1.0";
                            (dataMutator.Instance.DataValues ??= new())["validatedVersion"] = currentVersion;
                            (dataMutator.Instance.DataValues ??= new())["env"] = "prod";
                        }
                    }
                    """
            },
            {
                "UpdateDataValues of instance.DataValues after Add and Remove",
                """
                    public class ProcessTaskEnd(IInstanceClient instanceClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            instance.DataValues ??= new();
                            instance.DataValues.Add("submitted", "true");
                            instance.DataValues.Remove("draft");
                            await instanceClient.UpdateDataValues(instance, instance.DataValues);
                        }
                    }
                    """,
                $$"""
                    public class ProcessTaskEnd : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            {{IInstanceDataMutator}} dataMutator = context.InstanceDataMutator;
                            (dataMutator.Instance.DataValues ??= new())["submitted"] = "true";
                            dataMutator.Instance.DataValues?.Remove("draft");
                            return {{HandlerResult}}.Success();
                        }
                    }
                    """
            },
            {
                "UpdateDataValues by party id and guid, with a DataValues literal",
                """
                    public class ProcessTaskEnd(IInstanceClient client) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            var id = new InstanceIdentifier(instance);
                            await client.UpdateDataValues(id.InstanceOwnerPartyId, id.InstanceGuid, new DataValues() { Values = new Dictionary<string, string?> { { "status", "sendt" } } });
                        }
                    }
                    """,
                $$"""
                    public class ProcessTaskEnd : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            {{IInstanceDataMutator}} dataMutator = context.InstanceDataMutator;
                            Instance instance = dataMutator.Instance;
                            var id = new InstanceIdentifier(instance);
                            (dataMutator.Instance.DataValues ??= new())["status"] = "sendt";
                            return {{HandlerResult}}.Success();
                        }
                    }
                    """
            },
            {
                "UpdateDataValues with a dictionary variable",
                """
                    public class ProcessTaskEnd(IInstanceClient instanceClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            var dataValues = new Dictionary<string, string?>();
                            foreach (var element in instance.Data)
                            {
                                dataValues[element.DataType] = element.Id;
                            }

                            await instanceClient.UpdateDataValues(instance, dataValues);
                        }
                    }
                    """,
                $$"""
                    public class ProcessTaskEnd : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            {{IInstanceDataMutator}} dataMutator = context.InstanceDataMutator;
                            Instance instance = dataMutator.Instance;
                            var dataValues = new Dictionary<string, string?>();
                            foreach (var element in instance.Data)
                            {
                                dataValues[element.DataType] = element.Id;
                            }

                            foreach (var (key, value) in dataValues) { (dataMutator.Instance.DataValues ??= new())[key] = value; }
                            return {{HandlerResult}}.Success();
                        }
                    }
                    """
            },
            {
                "UpdatePresentationTexts with a local used once",
                """
                    public class ProcessTaskEnd(IInstanceClient instanceClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            var instanceIdentifier = new InstanceIdentifier(instance);
                            PresentationTexts presentationTexts = new PresentationTexts()
                            {
                                Texts = new Dictionary<string, string?>() { { "CaseNumber", "123" } }
                            };

                            await instanceClient.UpdatePresentationTexts(instanceIdentifier.InstanceOwnerPartyId, instanceIdentifier.InstanceGuid, presentationTexts);
                        }
                    }
                    """,
                $$"""
                    public class ProcessTaskEnd : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            {{IInstanceDataMutator}} dataMutator = context.InstanceDataMutator;
                            Instance instance = dataMutator.Instance;
                            var instanceIdentifier = new InstanceIdentifier(instance);

                            (dataMutator.Instance.PresentationTexts ??= new())["CaseNumber"] = "123";
                            return {{HandlerResult}}.Success();
                        }
                    }
                    """
            },
            {
                "GetBinaryData into a stream, and GetDataBytes as an argument",
                """
                    public class ProcessTaskEnd(IDataClient dataClient, ILogger<ProcessTaskEnd> logger) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            var element = instance.Data.First(d => d.DataType == "xml");
                            var instanceId = new InstanceIdentifier(instance);
                            await using var stream = await dataClient.GetBinaryData(instanceId.InstanceOwnerPartyId, instanceId.InstanceGuid, Guid.Parse(element.Id));
                            logger.LogInformation("{Length} {Bytes}", stream.Length, Count(await dataClient.GetDataBytes(instanceId.InstanceOwnerPartyId, instanceId.InstanceGuid, Guid.Parse(element.Id))));
                        }

                        private static int Count(byte[] bytes) => bytes.Length;
                    }
                    """,
                $$"""
                    public class ProcessTaskEnd(ILogger<ProcessTaskEnd> logger) : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            {{IInstanceDataMutator}} dataMutator = context.InstanceDataMutator;
                            Instance instance = dataMutator.Instance;
                            var element = instance.Data.First(d => d.DataType == "xml");
                            var instanceId = new InstanceIdentifier(instance);
                            await using var stream = new {{MemoryStreamType}}((await dataMutator.GetBinaryData(element)).ToArray());
                            logger.LogInformation("{Length} {Bytes}", stream.Length, Count((await dataMutator.GetBinaryData(element)).ToArray()));
                            return {{HandlerResult}}.Success();
                        }

                        private static int Count(byte[] bytes) => bytes.Length;
                    }
                    """
            },
            {
                "unlock, write, lock: the write alone (C-ML1)",
                """
                    public class AllocatedCaseNumber { public string? CaseNumber { get; set; } }

                    public class ProcessTaskEnd(IDataClient dataClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            var modelData = instance.Data.Single(x => x.DataType == "AllocatedCaseNumber");
                            InstanceIdentifier instanceIdentifier = new(instance);
                            var modelDataId = Guid.Parse(modelData.Id);
                            var model = new AllocatedCaseNumber { CaseNumber = "1" };
                            await dataClient.UnlockDataElement(instanceIdentifier, modelDataId);
                            await dataClient.UpdateData(model, instanceIdentifier.InstanceGuid, typeof(AllocatedCaseNumber), instance.Org, instance.AppId, instanceIdentifier.InstanceOwnerPartyId, modelDataId);
                            await dataClient.LockDataElement(instanceIdentifier, modelDataId);
                        }
                    }
                    """,
                $$"""
                    public class AllocatedCaseNumber { public string? CaseNumber { get; set; } }

                    public class ProcessTaskEnd : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            {{IInstanceDataMutator}} dataMutator = context.InstanceDataMutator;
                            Instance instance = dataMutator.Instance;
                            var modelData = instance.Data.Single(x => x.DataType == "AllocatedCaseNumber");
                            InstanceIdentifier instanceIdentifier = new(instance);
                            var modelDataId = Guid.Parse(modelData.Id);
                            var model = new AllocatedCaseNumber { CaseNumber = "1" };
                            await dataMutator.ReplaceFormData(new {{DataElementIdentifier}}(modelDataId), model);
                            return {{HandlerResult}}.Success();
                        }
                    }
                    """
            },
            {
                "InsertBinaryData of another stream: copied into bytes first",
                """
                    public class ProcessTaskEnd(IDataClient dataClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            Stream content = File.OpenRead("betaling.xml");
                            await dataClient.InsertBinaryData(instance.Id, "betaling", "application/xml", "betaling.xml", content, "Task_1");
                        }
                    }
                    """,
                $$"""
                    public class ProcessTaskEnd : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            {{IInstanceDataMutator}} dataMutator = context.InstanceDataMutator;
                            Stream content = File.OpenRead("betaling.xml");
                            using var contentBuffer = new {{MemoryStreamType}}();
                            await content.CopyToAsync(contentBuffer);
                            dataMutator.AddBinaryDataElement("betaling", "application/xml", "betaling.xml", contentBuffer.ToArray(), "Task_1");
                            return {{HandlerResult}}.Success();
                        }
                    }
                    """
            },
            {
                "InsertFormData of a model the method creates",
                """
                    public class Model { public string? A { get; set; } }

                    public class ProcessTaskStart(IDataClient dataClient) : IProcessTaskStart
                    {
                        public async Task Start(string taskId, Instance instance, Dictionary<string, string>? prefill)
                        {
                            var model = new Model { A = "a" };
                            await dataClient.InsertFormData(instance, "model", model);
                        }
                    }
                    """,
                $$"""
                    public class Model { public string? A { get; set; } }

                    public class ProcessTaskStart : {{IOnTaskStartingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskStartingContext}} context)
                        {
                            {{IInstanceDataMutator}} dataMutator = context.InstanceDataMutator;
                            var model = new Model { A = "a" };
                            dataMutator.AddFormDataElement("model", model);
                            return {{HandlerResult}}.Success();
                        }
                    }
                    """
            },
            {
                "GetInstance re-reads: the mutator's instance",
                """
                    public class ProcessEnd(IInstanceClient instanceClient, ILogger<ProcessEnd> logger) : IProcessEnd
                    {
                        public async Task End(Instance instance, List<InstanceEvent>? events)
                        {
                            instance = await instanceClient.GetInstance(instance);
                            var updatedInstance = instanceClient.GetInstance(instance).Result;
                            logger.LogInformation("{Count}", updatedInstance.Data.Count);
                        }
                    }
                    """,
                $$"""
                    public class ProcessEnd(ILogger<ProcessEnd> logger) : {{IOnProcessEndedHandler}}
                    {
                        public async Task<{{HandlerResult}}> Execute({{OnProcessEndedContext}} context)
                        {
                            {{IInstanceDataMutator}} dataMutator = context.InstanceDataMutator;
                            var updatedInstance = dataMutator.Instance;
                            logger.LogInformation("{Count}", updatedInstance.Data.Count);
                            return {{HandlerResult}}.Success();
                        }
                    }
                    """
            },
            {
                "the request language becomes the mutator's (C-LANG)",
                """
                    public class ProcessTaskEnd(IInstanceClient instanceClient, Microsoft.AspNetCore.Http.IHttpContextAccessor httpContextAccessor) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            var language = httpContextAccessor.HttpContext?.Request.Query["language"].FirstOrDefault() ?? "nb";
                            await instanceClient.UpdateDataValue(instance, "language", language);
                        }
                    }
                    """,
                $$"""
                    public class ProcessTaskEnd(Microsoft.AspNetCore.Http.IHttpContextAccessor httpContextAccessor) : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            {{IInstanceDataMutator}} dataMutator = context.InstanceDataMutator;
                            var language = dataMutator.Language ?? "nb";
                            (dataMutator.Instance.DataValues ??= new())["language"] = language;
                            return {{HandlerResult}}.Success();
                        }
                    }
                    """
            },
            {
                "the service owner's authentication, a cancellation token and ConfigureAwait go",
                """
                    public class ProcessTaskEnd(IDataClient dataClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            var identifier = new InstanceIdentifier(instance);
                            var element = instance.Data.First();
                            await dataClient.DeleteData(identifier.InstanceOwnerPartyId, identifier.InstanceGuid, Guid.Parse(element.Id), false, StorageAuthenticationMethod.ServiceOwner(), CancellationToken.None).ConfigureAwait(false);
                        }
                    }
                    """,
                $$"""
                    public class ProcessTaskEnd : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            {{IInstanceDataMutator}} dataMutator = context.InstanceDataMutator;
                            Instance instance = dataMutator.Instance;
                            var identifier = new InstanceIdentifier(instance);
                            var element = instance.Data.First();
                            dataMutator.RemoveDataElement(element);
                            return {{HandlerResult}}.Success();
                        }
                    }
                    """
            },
            {
                "a not-awaited data value write becomes the same statement",
                """
                    public class ProcessTaskEnd(IInstanceClient instanceClient) : IProcessTaskEnd
                    {
                        public Task End(string taskId, Instance instance)
                        {
                            instanceClient.UpdateDataValues(instance, new Dictionary<string, string?> { { "a", "b" } });
                            return Task.CompletedTask;
                        }
                    }
                    """,
                $$"""
                    public class ProcessTaskEnd : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            {{IInstanceDataMutator}} dataMutator = context.InstanceDataMutator;
                            (dataMutator.Instance.DataValues ??= new())["a"] = "b";
                            return Task.FromResult<{{HandlerResult}}>({{HandlerResult}}.Success());
                        }
                    }
                    """
            },
            {
                "DeleteBinaryData",
                """
                    public class ProcessTaskEnd(IDataClient dataClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            var id = new InstanceIdentifier(instance);
                            await dataClient.DeleteBinaryData(instance.Org, instance.AppId, id.InstanceOwnerPartyId, id.InstanceGuid, Guid.Parse(instance.Data[0].Id));
                        }
                    }
                    """,
                $$"""
                    public class ProcessTaskEnd : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            {{IInstanceDataMutator}} dataMutator = context.InstanceDataMutator;
                            Instance instance = dataMutator.Instance;
                            var id = new InstanceIdentifier(instance);
                            dataMutator.RemoveDataElement(instance.Data[0]);
                            return {{HandlerResult}}.Success();
                        }
                    }
                    """
            },
            {
                "the request language read with ToString becomes the mutator's (C-LANG)",
                """
                    public class ProcessTaskEnd(IInstanceClient instanceClient, Microsoft.AspNetCore.Http.IHttpContextAccessor httpContextAccessor) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            var language = httpContextAccessor.HttpContext?.Request.Query["language"].ToString();
                            await instanceClient.UpdateDataValue(instance, "language", language);
                        }
                    }
                    """,
                $$"""
                    public class ProcessTaskEnd(Microsoft.AspNetCore.Http.IHttpContextAccessor httpContextAccessor) : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            {{IInstanceDataMutator}} dataMutator = context.InstanceDataMutator;
                            var language = dataMutator.Language;
                            (dataMutator.Instance.DataValues ??= new())["language"] = language;
                            return {{HandlerResult}}.Success();
                        }
                    }
                    """
            },
            {
                "a fire-and-forget form write in a synchronous helper",
                """
                    public class ProcessTaskEnd(IDataClient dataClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            Save(instance, new object(), instance.Data[0]);
                            await Task.CompletedTask;
                        }

                        private void Save(Instance instance, object model, DataElement el)
                        {
                            dataClient.UpdateFormData(instance, model, el);
                        }
                    }
                    """,
                $$"""
                    public class ProcessTaskEnd : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            {{IInstanceDataMutator}} dataMutator = context.InstanceDataMutator;
                            Instance instance = dataMutator.Instance;
                            Save(dataMutator, new object(), instance.Data[0]);
                            await Task.CompletedTask;
                            return {{HandlerResult}}.Success();
                        }

                        private void Save({{IInstanceDataMutator}} dataMutator, object model, DataElement el)
                        {
                            dataMutator.ReplaceFormData(el, model).GetAwaiter().GetResult();
                        }
                    }
                    """
            },
        };

    [Theory]
    [MemberData(nameof(Rewrites))]
    public async Task TheCall_BecomesTheMutatorMemberThatDoesWhatV8Did(string label, string before, string after)
    {
        var app = TestApp.Empty();
        _ = label;
        app = app.WithFile("App/" + HookPath, InApp(before));

        var result = await ConvertHooks(app);

        Assert.Equal(InHandlerFile(after), result.Text(HookPath));
        Assert.Empty(result.Todos);
        result.Compiles(Target.Value);
    }

    [Theory]
    [MemberData(nameof(Rewrites))]
    public async Task RunningAgain_FindsNothing(string label, string before, string after)
    {
        var app = TestApp.Empty();
        _ = (label, after);
        app = app.WithFile("App/" + HookPath, InApp(before));
        var result = await ConvertHooks(app);
        var ported = result.Text(HookPath);

        var second = await UpgradeRun.Of(
            result.Run.Result.WithAnalysis(V8Code.Analysis, Target.Value),
            new Altinn.Studio.Cli.Upgrade.V8ToV9.ProcessHooks()
        );

        Assert.DoesNotContain(
            second.Findings,
            f => f.Kind is Altinn.Studio.Cli.Upgrade.FindingKind.Warning or Altinn.Studio.Cli.Upgrade.FindingKind.Manual
        );
        Assert.Equal(ported, second.Text("App/" + HookPath));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("element.Filename")]
    [InlineData("\"renamed.pdf\"")]
    public async Task UpdateBinaryData_LeavesTheWriteAndReportsFilenameAndContentTypeRequirements(string filename)
    {
        var app = TestApp.Empty();
        var write =
            $"await client.UpdateBinaryData(new InstanceIdentifier(instance), \"application/pdf\", {filename}, Guid.Parse(element.Id), new MemoryStream(bytes));";
        var source = $$"""
            public class Hook(IDataClient client) : IProcessTaskEnd
            {
                public async Task End(string taskId, Instance instance)
                {
                    var element = instance.Data.First();
                    var bytes = new byte[] { 1 };
                    {{write}}
                }
            }
            """;
        app = app.WithFile("App/" + HookPath, InApp(source));

        var result = await ConvertHooks(app);

        Assert.Contains(write, result.Text(HookPath), StringComparison.Ordinal);
        Assert.Contains(
            At(
                source,
                write,
                "TODO",
                "IDataClient.UpdateBinaryData still writes to Storage directly in Hook.End, which v9 refuses while the process is transitioning: use UpdateBinaryDataElement only when the filename and content type stay the same. Renaming an element is not yet supported and will be added to the instance data mutator."
            ),
            result.Messages
        );
        result.Compiles(Target.Value);
    }

    public static TheoryData<string, string, string, string> Todos =>
        new()
        {
            {
                "Update after changing the tags, which the mutator cannot save (C-MM1)",
                """
                    public class ProcessTaskEnd(IDataClient dataClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            var dataElement = instance.Data.First();
                            dataElement.Tags.Add("hoved");
                            await dataClient.Update(instance, dataElement);
                        }
                    }
                    """,
                "await dataClient.Update(instance, dataElement);",
                "IDataClient.Update still writes to Storage directly in ProcessTaskEnd.End, which v9 refuses while the process is transitioning: updating data element metadata or tags is not yet supported and will be added to the instance data mutator."
            },
            {
                "InsertBinaryData whose element gets metadata and Update (C-WA3)",
                """
                    public class ProcessTaskEnd(IDataClient data) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            var dataElement = instance.Data.First();
                            var stream = new MemoryStream(new byte[] { 1 });
                            var signedPdfDataElement = await data.InsertBinaryData(instance.Id, "pdf", "application/pdf", "pdf.pdf", stream);
                            signedPdfDataElement.Metadata = [new KeyValueEntry { Key = "xml", Value = dataElement.Id }];
                            signedPdfDataElement.Locked = true;
                            signedPdfDataElement.Refs = [Guid.Parse(dataElement.Id)];
                            await data.Update(instance, signedPdfDataElement);
                        }
                    }
                    """,
                "await data.InsertBinaryData(instance.Id, \"pdf\", \"application/pdf\", \"pdf.pdf\", stream)",
                "IDataClient.InsertBinaryData still writes to Storage directly in ProcessTaskEnd.End, which v9 refuses while the process is transitioning: AddBinaryDataElement accepts metadata when creating the element. Setting Refs is not yet supported and will be added to the instance data mutator."
            },
            {
                "UpdateSubstatus, which the mutator has no member for",
                """
                    public class ProcessTaskEnd(IInstanceClient instanceClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            var id = new InstanceIdentifier(instance);
                            await instanceClient.UpdateSubstatus(id.InstanceOwnerPartyId, id.InstanceGuid, new Substatus { Label = "mottatt", Description = "Mottatt" });
                        }
                    }
                    """,
                "await instanceClient.UpdateSubstatus(id.InstanceOwnerPartyId, id.InstanceGuid, new Substatus { Label = \"mottatt\", Description = \"Mottatt\" });",
                "IInstanceClient.UpdateSubstatus still writes to Storage directly in ProcessTaskEnd.End, which v9 refuses while the process is transitioning: setting the instance substatus is not yet supported and will be added to the instance data mutator."
            },
            {
                "AddCompleteConfirmation, which the mutator has no member for",
                """
                    public class SigningTaskEnd(IInstanceClient instanceClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            var iId = new InstanceIdentifier(instance);
                            await instanceClient.AddCompleteConfirmation(iId.InstanceOwnerPartyId, iId.InstanceGuid);
                        }
                    }
                    """,
                "await instanceClient.AddCompleteConfirmation(iId.InstanceOwnerPartyId, iId.InstanceGuid);",
                "IInstanceClient.AddCompleteConfirmation still writes to Storage directly in SigningTaskEnd.End, which v9 refuses while the process is transitioning: if confirmation belongs at process end, set onProcessEnd.confirm to true and grant the service owner complete at the end event."
            },
            {
                "a write to another instance (C-XO)",
                """
                    public class Hook(IInstanceClient instanceClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            var copy = await instanceClient.CreateInstance("org", "app", new Instance());
                            await instanceClient.UpdateDataValue(copy, "k", "v");
                        }
                    }
                    """,
                "var copy = await instanceClient.CreateInstance(\"org\", \"app\", new Instance());",
                "IInstanceClient.CreateInstance writes to another instance (a new instance) from a process hook. The mutator covers only this instance, and the step may run more than once: make the call idempotent or move it out of the transition."
            },
            {
                "GenerateAndStorePdf (C-XPDF)",
                """
                    public class Hook(Altinn.App.Core.Internal.Pdf.IPdfService pdfService) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            await pdfService.GenerateAndStorePdf(instance, taskId, CancellationToken.None);
                        }
                    }
                    """,
                "await pdfService.GenerateAndStorePdf(instance, taskId, CancellationToken.None);",
                "IPdfService.GenerateAndStorePdf is removed in v9. Use a PDF service task in process.bpmn, or call IPdfService.GeneratePdf and add the bytes with dataMutator.AddBinaryDataElement. Use those bytes instead of reading the PDF back. The PDF renders stored data. Changes staged in this step, including masking, are invisible to the renderer. Verify redaction before rendering."
            },
            {
                "the id of an added element (C-WA4)",
                """
                    public class Hook(IDataClient dataClient, ILogger<Hook> logger) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            var added = await dataClient.InsertBinaryData(instance.Id, "kart", "image/png", "kart.png", new MemoryStream(new byte[] { 1 }));
                            logger.LogInformation("{Id}", added.Id);
                        }
                    }
                    """,
                "var added = await dataClient.InsertBinaryData(",
                "uses the id of the \"kart\" element added here, at line 22; the mutator gets that id from Storage only when the step is saved. Store the reference after the step (for example in the next task's start hook) or keep this code outside the process transition."
            },
            {
                "an added form whose object changes later (C-WA1)",
                """
                    public class Model { public string? A { get; set; } }

                    public class Hook(IDataClient dataClient) : IProcessTaskStart
                    {
                        public async Task Start(string taskId, Instance instance, Dictionary<string, string>? prefill)
                        {
                            var model = new Model();
                            await dataClient.InsertFormData(instance, "model", model);
                            model.A = "later";
                        }
                    }
                    """,
                "await dataClient.InsertFormData(instance, \"model\", model);",
                "v8 stored model as it was at this call; the mutator saves it as it is when the step ends, and model changes after this line. Add a copy if later changes must not reach \"model\"."
            },
            {
                "an unlock without a write after it (C-ML2)",
                """
                    public class Hook(IDataClient dataClient) : IProcessTaskStart
                    {
                        public async Task Start(string taskId, Instance instance, Dictionary<string, string>? prefill)
                        {
                            foreach (var element in instance.Data.Where(d => d.DataType == "skjema"))
                            {
                                await dataClient.UnlockDataElement(new InstanceIdentifier(instance), Guid.Parse(element.Id));
                            }
                        }
                    }
                    """,
                "await dataClient.UnlockDataElement(new InstanceIdentifier(instance), Guid.Parse(element.Id));",
                "unlocks Guid.Parse(element.Id) so that a later task can change it. Bind the data type to that task with taskIds in applicationmetadata.json instead."
            },
            {
                "a re-read of the instance after an add (C-RI2)",
                """
                    public class Hook(IDataClient dataClient, IInstanceClient instanceClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            await dataClient.InsertBinaryData(instance.Id, "pdf", "application/pdf", "a.pdf", new MemoryStream(new byte[] { 1 }));
                            instance = await instanceClient.GetInstance(instance);
                        }
                    }
                    """,
                "instance = await instanceClient.GetInstance(instance);",
                "IInstanceClient.GetInstance re-reads the instance to find an element added before it; the element exists only after the step is saved. Use what the hook added instead of reading it back."
            },
            {
                "a delete with a delay",
                """
                    public class Hook(IDataClient dataClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            var id = new InstanceIdentifier(instance);
                            await dataClient.DeleteData(id.InstanceOwnerPartyId, id.InstanceGuid, Guid.Parse(instance.Data[0].Id), true);
                        }
                    }
                    """,
                "await dataClient.DeleteData(id.InstanceOwnerPartyId, id.InstanceGuid, Guid.Parse(instance.Data[0].Id), true);",
                "IDataClient.DeleteData still writes to Storage directly in Hook.End, which v9 refuses while the process is transitioning: delayed deletion is not yet supported and will be added to the instance data mutator."
            },
            {
                "another authentication method",
                """
                    public class Hook(IInstanceClient instanceClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            await instanceClient.UpdateDataValue(instance, "k", "v", StorageAuthenticationMethod.CurrentUser());
                        }
                    }
                    """,
                "await instanceClient.UpdateDataValue(instance, \"k\", \"v\", StorageAuthenticationMethod.CurrentUser());",
                "IInstanceClient.UpdateDataValue still writes to Storage directly in Hook.End, independently of the step: use dataMutator.Instance.DataValues so the values are saved with the step. The engine saves as the app."
            },
            {
                "a write that may target a form an entry added before it",
                """
                    public class Model { public string? A { get; set; } }

                    public class DataClientWrapper(IDataClient dataClient)
                    {
                        public async Task CreateDataModel(Instance instance, string dataType, object model) =>
                            await dataClient.InsertFormData(instance, dataType, model);

                        public async Task UpdateDataModel(Instance instance, string dataType, object model)
                        {
                            var element = instance.Data.First(d => d.DataType == dataType);
                            await dataClient.UpdateFormData(instance, model, element);
                        }
                    }

                    public class Hook(DataClientWrapper wrapper) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            var model = new Model();
                            await wrapper.CreateDataModel(instance, "vedlegg", model);
                            model.A = "a";
                            await wrapper.UpdateDataModel(instance, "vedlegg", model);
                        }
                    }
                    """,
                "await dataClient.UpdateFormData(instance, model, element);",
                "DataClientWrapper.UpdateDataModel writes dataType right after Hook.End added it; in v9 an added element is saved as it is at the end of the step, and ReplaceFormData cannot target it. Give the add path its own code that changes the object it passes to AddFormDataElement."
            },
            {
                "a read with an authentication method the code passes on",
                """
                    public class Hook(IDataClient dataClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            await Read(instance, StorageAuthenticationMethod.ServiceOwner());
                        }

                        private async Task Read(Instance instance, StorageAuthenticationMethod method)
                        {
                            var model = await dataClient.GetFormData(instance, instance.Data[0], method);
                            Console.WriteLine(model);
                        }
                    }
                    """,
                "var model = await dataClient.GetFormData(instance, instance.Data[0], method);",
                "IDataClient.GetFormData uses method to reach Storage; the engine saves as the app; set dataMutator.OverrideAuthenticationMethod(dataType, …) if this data type needs another token."
            },
            {
                "a re-read of the instance after a method the caller called before added an element (C-RI2)",
                """
                    public class Hook(IDataClient dataClient, IInstanceClient instanceClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            await AddAttachment(instance);
                            await Reload(instance);
                        }

                        private async Task AddAttachment(Instance instance)
                        {
                            await dataClient.InsertBinaryData(instance.Id, "vedlegg", "application/pdf", "a.pdf", new MemoryStream(new byte[] { 1 }));
                        }

                        private async Task Reload(Instance instance)
                        {
                            var reloaded = await instanceClient.GetInstance(instance);
                            instance.Data = reloaded.Data;
                        }
                    }
                    """,
                "var reloaded = await instanceClient.GetInstance(instance);",
                "IInstanceClient.GetInstance re-reads the instance to find an element added before it; the element exists only after the step is saved. Use what the hook added instead of reading it back."
            },
            {
                "a write back with another token stays, so its read is a copy",
                """
                    public class Model { public string? A { get; set; } }

                    public class Hook(IDataClient dataClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            var element = instance.Data[0];
                            var model = (Model)await dataClient.GetFormData(instance, element);
                            model.A = "a";
                            await dataClient.UpdateFormData(instance, model, element, StorageAuthenticationMethod.CurrentUser());
                        }
                    }
                    """,
                "await dataClient.UpdateFormData(instance, model, element, StorageAuthenticationMethod.CurrentUser());",
                "IDataClient.UpdateFormData still writes to Storage directly in Hook.End, which v9 refuses while the process is transitioning: use dataMutator.ReplaceFormData. The engine saves as the app. Use dataMutator.OverrideAuthenticationMethod(dataType, …) only if this data type needs another token."
            },
        };

    [Theory]
    [InlineData("main", false)]
    [InlineData("restricted", true)]
    public async Task LookupParameter_OnlyWarnsAboutTheAddedFormIfTheCallerMightWriteIt(string target, bool writesAdded)
    {
        var app = TestApp.Empty();
        var source = $$"""
            public class Hook(IDataClient client) : IProcessTaskEnd
            {
                public async Task End(string taskId, Instance instance)
                {
                    await client.InsertFormData(instance, "restricted", new object());
                    await Update(instance, "{{target}}", new object());
                }

                private async Task Update(Instance instance, string dataType, object model)
                {
                    var element = instance.Data.First(d => d.DataType == dataType);
                    await client.UpdateFormData(instance, model, element);
                }
            }
            """;
        app = app.WithFile("App/" + HookPath, InApp(source));

        var result = await ConvertHooks(app);

        Assert.Equal(
            writesAdded,
            result.Todos.Any(todo => todo.Contains("right after Hook.End added it", StringComparison.Ordinal))
        );
    }

    [Theory]
    [MemberData(nameof(Todos))]
    public async Task WhatTheRewriteCannotMove_IsATodo(string label, string source, string anchor, string text)
    {
        var app = TestApp.Empty();
        _ = label;
        app = app.WithFile("App/" + HookPath, InApp(source));

        var result = await ConvertHooks(app);

        Assert.Contains(At(source, anchor, "TODO", text), result.Messages);
    }

    [Fact]
    public async Task ServiceOwnerField_ReportsDirectReceiptWritesAndUnsupportedTags()
    {
        var app = TestApp.Empty();
        var source = """
            public class Hook(IDataClient client) : IProcessTaskEnd
            {
                private static readonly StorageAuthenticationMethod ServiceOwner = StorageAuthenticationMethod.ServiceOwner();

                public async Task End(string taskId, Instance instance)
                {
                    var added = await client.InsertBinaryData(instance.Id, "pdf", "application/pdf", "receipt.pdf", new MemoryStream(), taskId, ServiceOwner);
                    added.Tags = ["receipt"];
                    await client.Update(instance, added, ServiceOwner);
                    var id = new InstanceIdentifier(instance);
                    await client.DeleteData(id.InstanceOwnerPartyId, id.InstanceGuid, Guid.Parse(instance.Data[0].Id), false, ServiceOwner);
                }
            }
            """;
        app = app.WithFile("App/" + HookPath, InApp(source));

        var result = await ConvertHooks(app);

        Assert.Collection(
            result.Todos,
            message =>
                Assert.Contains("InsertBinaryData still writes to Storage directly", message, StringComparison.Ordinal),
            message =>
                Assert.Contains(
                    "updating data element metadata or tags is not yet supported and will be added to the instance data mutator",
                    message,
                    StringComparison.Ordinal
                ),
            message => Assert.Contains("DeleteData still writes to Storage directly", message, StringComparison.Ordinal)
        );
    }

    [Theory]
    [InlineData("logger.LogError(e, \"failed\");", true)]
    [InlineData("throw;", false)]
    public async Task MovedWriteInAHelper_WarnsOnlyWhenTheCallerSwallowsTheFailure(string onFailure, bool warns)
    {
        var app = TestApp.Empty();
        var source = $$"""
            public class Hook(IDataClient client, ILogger<Hook> logger) : IProcessTaskEnd
            {
                public async Task End(string taskId, Instance instance)
                {
                    try
                    {
                        await Cleanup(instance);
                        await Cleanup(instance);
                    }
                    catch (Exception e)
                    {
                        {{onFailure}}
                    }
                }

                private async Task Cleanup(Instance instance) => await Delete(instance);

                private async Task Delete(Instance instance)
                {
                    var id = new InstanceIdentifier(instance);
                    var element = instance.Data[0];
                    await client.DeleteData(id.InstanceOwnerPartyId, id.InstanceGuid, Guid.Parse(element.Id), false);
                }
            }
            """;
        app = app.WithFile("App/" + HookPath, InApp(source));

        var result = await ConvertHooks(app);

        var warnings = result.Messages.Where(message =>
            message.Text.Contains("no longer catches Storage failures", StringComparison.Ordinal)
        );
        if (warns)
        {
            Assert.Equal(
                At(
                    source,
                    "await client.DeleteData",
                    "WARN",
                    "the catch in Hook.End no longer catches Storage failures from IDataClient.DeleteData. The mutator saves after the hook returns, and a failed save fails the step. Consider removing the try/catch if it only handled Storage failures."
                ),
                Assert.Single(warnings)
            );
        }
        else
        {
            Assert.Empty(warnings);
        }
        result.Compiles(Target.Value);
    }

    public static TheoryData<string, string, string, string> Warnings =>
        new()
        {
            {
                "a catch that swallows the failure of a moved write (P-TRYCATCH)",
                """
                    public class Hook(IInstanceClient instanceClient, ILogger<Hook> logger) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            try
                            {
                                await instanceClient.UpdateDataValue(instance, "k", "v");
                            }
                            catch (Exception e)
                            {
                                logger.LogError(e, "failed");
                            }
                        }
                    }
                    """,
                "await instanceClient.UpdateDataValue(instance, \"k\", \"v\");",
                "the catch around IInstanceClient.UpdateDataValue no longer catches Storage failures. The mutator saves after the hook returns, and a failed save fails the step. Consider removing the try/catch if it only handled Storage failures."
            },
            {
                "read status has no member",
                """
                    public class Hook(IInstanceClient instanceClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            var id = new InstanceIdentifier(instance);
                            await instanceClient.UpdateReadStatus(id.InstanceOwnerPartyId, id.InstanceGuid, "read");
                        }
                    }
                    """,
                "await instanceClient.UpdateReadStatus(id.InstanceOwnerPartyId, id.InstanceGuid, \"read\");",
                "IInstanceClient.UpdateReadStatus works during the transition. Updating read status is not yet supported and will be added to the instance data mutator."
            },
            {
                "a write of the form added in the same method is dropped (C-WF3)",
                """
                    public class Model { public string? A { get; set; } }

                    public class Hook(IDataClient dataClient) : IProcessTaskStart
                    {
                        public async Task Start(string taskId, Instance instance, Dictionary<string, string>? prefill)
                        {
                            var model = new Model();
                            var added = await dataClient.InsertFormData(instance, "model", model);
                            await dataClient.UpdateFormData(instance, model, added);
                        }
                    }
                    """,
                "await dataClient.UpdateFormData(instance, model, added);",
                "removed IDataClient.UpdateFormData of the form added at line 24: the mutator saves the added object as it is when the step ends."
            },
            {
                "a read of an instance the upgrade cannot place",
                """
                    public static class Holder
                    {
                        public static Guid Guid;
                    }

                    public class Hook(IDataClient dataClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            var party = int.Parse(instance.InstanceOwner.PartyId);
                            await dataClient.GetBinaryData(party, Holder.Guid, Guid.Parse(instance.Data[0].Id));
                        }
                    }
                    """,
                "await dataClient.GetBinaryData(party, Holder.Guid, Guid.Parse(instance.Data[0].Id));",
                "IDataClient.GetBinaryData reads Storage directly in Hook.End; if Holder.Guid is this instance, read through dataMutator."
            },
            {
                "a Locked = true on an added element goes (C-WA3)",
                """
                    public class Hook(IDataClient data) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            var signedPdfDataElement = await data.InsertBinaryData(instance.Id, "pdf", "application/pdf", "pdf.pdf", new MemoryStream(new byte[] { 1 }));
                            signedPdfDataElement.Locked = true;
                            await data.Update(instance, signedPdfDataElement);
                        }
                    }
                    """,
                "signedPdfDataElement.Locked = true;",
                "dropped Locked = true on the new \"pdf\" element: v9 no longer locks a task's data when the task ends; the data type's taskIds decide where its data can change."
            },
            {
                "data values set by editing instance.DataValues (C-ID1)",
                """
                    public class Hook(IInstanceClient instanceClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            instance.DataValues ??= [];
                            instance.DataValues["env"] = "prod";
                            await instanceClient.UpdateDataValues(instance, instance.DataValues);
                        }
                    }
                    """,
                "await instanceClient.UpdateDataValues(instance, instance.DataValues);",
                "IInstanceClient.UpdateDataValues now sets each value on dataMutator.Instance.DataValues, and the step saves the keys that changed."
            },
        };

    [Theory]
    [MemberData(nameof(Warnings))]
    public async Task WhatTheRewriteCannotMove_IsAWarning(string label, string source, string anchor, string text)
    {
        var app = TestApp.Empty();
        _ = label;
        app = app.WithFile("App/" + HookPath, InApp(source));

        var result = await ConvertHooks(app);

        Assert.Contains(At(source, anchor, "WARN", text), result.Messages);
    }

    public static TheoryData<string, string, string> CallsLeftAsTheyAre =>
        new()
        {
            {
                "an add whose element id the code uses",
                """
                    public class ProcessTaskEnd(IDataClient dataClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            var ids = new List<string>();
                            await AddDocument(instance, File.OpenRead("dokument.pdf"), ids);
                        }

                        private async Task AddDocument(Instance instance, Stream stream, List<string> ids)
                        {
                            var element = await dataClient.InsertBinaryData(instance.Id, "vedlegg", "application/pdf", "dokument.pdf", stream);
                            ids.Add(element.Id);
                        }
                    }
                    """,
                $$"""
                    public class ProcessTaskEnd(IDataClient dataClient) : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            Instance instance = context.InstanceDataMutator.Instance;
                            var ids = new List<string>();
                            await AddDocument(instance, File.OpenRead("dokument.pdf"), ids);
                            return {{HandlerResult}}.Success();
                        }

                        private async Task AddDocument(Instance instance, Stream stream, List<string> ids)
                        {
                            var element = await dataClient.InsertBinaryData(instance.Id, "vedlegg", "application/pdf", "dokument.pdf", stream);
                            ids.Add(element.Id);
                        }
                    }
                    """
            },
            {
                "new content whose returned element the code uses",
                """
                    public class ProcessTaskEnd(IDataClient dataClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            await Replace(instance, File.OpenRead("dokument.pdf"));
                        }

                        private async Task Replace(Instance instance, Stream stream)
                        {
                            var updated = await dataClient.UpdateBinaryData(new InstanceIdentifier(instance), "application/pdf", "dokument.pdf", Guid.Parse(instance.Data[0].Id), stream);
                            Console.WriteLine(updated.Filename);
                        }
                    }
                    """,
                $$"""
                    public class ProcessTaskEnd(IDataClient dataClient) : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            Instance instance = context.InstanceDataMutator.Instance;
                            await Replace(instance, File.OpenRead("dokument.pdf"));
                            return {{HandlerResult}}.Success();
                        }

                        private async Task Replace(Instance instance, Stream stream)
                        {
                            var updated = await dataClient.UpdateBinaryData(new InstanceIdentifier(instance), "application/pdf", "dokument.pdf", Guid.Parse(instance.Data[0].Id), stream);
                            Console.WriteLine(updated.Filename);
                        }
                    }
                    """
            },
            {
                "a form write whose returned element the code passes on",
                """
                    public class ProcessTaskEnd(IDataClient dataClient) : IProcessTaskEnd
                    {
                        public async Task End(string taskId, Instance instance)
                        {
                            await Save(instance, new object());
                        }

                        private async Task Save(Instance instance, object model)
                        {
                            Console.WriteLine((await dataClient.UpdateFormData(instance, model, instance.Data[0])).Id);
                        }
                    }
                    """,
                $$"""
                    public class ProcessTaskEnd(IDataClient dataClient) : {{IOnTaskEndingHandler}}
                    {
                        public bool ShouldRunForTask(string taskId) => true;

                        public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                        {
                            Instance instance = context.InstanceDataMutator.Instance;
                            await Save(instance, new object());
                            return {{HandlerResult}}.Success();
                        }

                        private async Task Save(Instance instance, object model)
                        {
                            Console.WriteLine((await dataClient.UpdateFormData(instance, model, instance.Data[0])).Id);
                        }
                    }
                    """
            },
        };

    /// <summary>A stream copy would drain the stream the call still sends, and a mutator parameter would go unused.</summary>
    [Theory]
    [MemberData(nameof(CallsLeftAsTheyAre))]
    public async Task AWriteLeftAsItIs_KeepsItsStream_AndItsHelperGetsNoMutator(
        string label,
        string before,
        string after
    )
    {
        var app = TestApp.Empty();
        _ = label;
        app = app.WithFile("App/" + HookPath, InApp(before));

        var result = await ConvertHooks(app);

        Assert.Equal(InHandlerFile(after), result.Text(HookPath));
        Assert.Single(result.Todos);
    }

    [Fact]
    public async Task AHandEditOfInstanceDataAfterADelete_Goes()
    {
        var app = TestApp.Empty();
        var source = """
            public class SkjulteVedleggProcessor(IDataClient dataClient) : IProcessTaskEnd
            {
                public async Task End(string taskId, Instance instance)
                {
                    var partyId = int.Parse(instance.InstanceOwner.PartyId);
                    var instanceGuid = Guid.Parse(instance.Id.Split('/')[1]);
                    foreach (DataElement vedlegg in instance.Data.Where(d => d.DataType == "vedlegg").ToList())
                    {
                        await dataClient.DeleteData(partyId, instanceGuid, Guid.Parse(vedlegg.Id), false);
                        instance.Data.Remove(vedlegg);
                    }
                }
            }
            """;
        app = app.WithFile("App/" + HookPath, InApp(source));

        var result = await ConvertHooks(app);

        Assert.Equal(
            InHandlerFile(
                $$"""
                public class SkjulteVedleggProcessor : {{IOnTaskEndingHandler}}
                {
                    public bool ShouldRunForTask(string taskId) => true;

                    public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                    {
                        {{IInstanceDataMutator}} dataMutator = context.InstanceDataMutator;
                        Instance instance = dataMutator.Instance;
                        var partyId = int.Parse(instance.InstanceOwner.PartyId);
                        var instanceGuid = Guid.Parse(instance.Id.Split('/')[1]);
                        foreach (DataElement vedlegg in instance.Data.Where(d => d.DataType == "vedlegg").ToList())
                        {
                            dataMutator.RemoveDataElement(vedlegg);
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
                "instance.Data.Remove(vedlegg);",
                "WARN",
                "removed instance.Data.Remove(vedlegg);: dataMutator.RemoveDataElement removes the element."
            ),
            result.Messages
        );
        result.Compiles(Target.Value);
    }

    [Fact]
    public async Task ADataValueDataFieldsDerivesFromTheSameField_IsDropped()
    {
        var app = TestApp.Empty();
        var source = """
            public class Model { public string? WebSakSokeOrd { get; set; } }

            public class ProcessEndHandler(IDataClient dataClient, IInstanceClient instanceClient) : IProcessEnd
            {
                public async Task End(Instance instance, List<InstanceEvent>? events)
                {
                    var dataModel = (Model)await dataClient.GetFormData(instance, instance.Data.First());
                    await instanceClient.UpdateDataValue(instance, "WebSakSokeOrd", dataModel.WebSakSokeOrd);
                }
            }
            """;
        app = app.WithFile("App/" + HookPath, InApp(source));
        app = app.WithFile(
            "App/" + MetadataPath,
            """
            {
              "id": "krt/krt-1027a-1",
              "dataTypes": [
                {
                  "id": "model",
                  "appLogic": {
                    "classRef": "App.Logic.Model"
                  }
                }
              ],
              "dataFields": [
                {
                  "id": "WebSakSokeOrd",
                  "path": "WebSakSokeOrd",
                  "dataTypeId": "model"
                }
              ]
            }
            """
        );

        var result = await ConvertHooks(app);

        Assert.Equal(
            InHandlerFile(
                $$"""
                public class Model { public string? WebSakSokeOrd { get; set; } }

                public class ProcessEndHandler : {{IOnProcessEndedHandler}}
                {
                    public async Task<{{HandlerResult}}> Execute({{OnProcessEndedContext}} context)
                    {
                        {{IInstanceDataMutator}} dataMutator = context.InstanceDataMutator;
                        Instance instance = dataMutator.Instance;
                        var dataModel = (Model)await dataMutator.GetFormData(instance.Data.First());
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
                "await instanceClient.UpdateDataValue(instance, \"WebSakSokeOrd\", dataModel.WebSakSokeOrd);",
                "WARN",
                "dropped WebSakSokeOrd: dataFields in applicationmetadata.json derives it from WebSakSokeOrd already."
            ),
            result.Messages
        );
        result.Compiles(Target.Value);
    }

    [Fact]
    public async Task ADataValueDataFieldsDerivesFromAnotherField_IsATodo()
    {
        var app = TestApp.Empty();
        var source = """
            public class Hook(IInstanceClient instanceClient) : IProcessTaskEnd
            {
                public async Task End(string taskId, Instance instance)
                {
                    await instanceClient.UpdateDataValue(instance, "sum", "42");
                }
            }
            """;
        app = app.WithFile("App/" + HookPath, InApp(source));
        app = app.WithFile(
            "App/" + MetadataPath,
            """
            {
              "id": "ttd/app",
              "dataTypes": [
                {
                  "id": "model"
                }
              ],
              "dataFields": [
                {
                  "id": "sum",
                  "path": "Total",
                  "dataTypeId": "model"
                }
              ]
            }
            """
        );

        var result = await ConvertHooks(app);

        Assert.Contains(
            At(
                source,
                "await instanceClient.UpdateDataValue(instance, \"sum\", \"42\");",
                "TODO",
                "IInstanceClient.UpdateDataValue still writes to Storage directly in Hook.End, independently of the step: it sets data value sum, which dataFields derives from Total; v9 does not allow both. Remove one."
            ),
            result.Messages
        );
    }

    [Fact]
    public async Task KeysKnownOnlyAtRunTime_WithDataFieldsInTheApp_AreWarnedAbout()
    {
        var app = TestApp.Empty();
        var source = """
            public class Hook(IInstanceClient instanceClient) : IProcessTaskEnd
            {
                public async Task End(string taskId, Instance instance)
                {
                    var values = instance.Data.ToDictionary(d => d.DataType, d => (string?)d.Id);
                    await instanceClient.UpdateDataValues(instance, values);
                }
            }
            """;
        app = app.WithFile("App/" + HookPath, InApp(source));
        app = app.WithFile(
            "App/" + MetadataPath,
            """
            {
              "id": "ttd/app",
              "dataTypes": [
                {
                  "id": "model"
                }
              ],
              "dataFields": [
                {
                  "id": "sum",
                  "path": "Total",
                  "dataTypeId": "model"
                }
              ]
            }
            """
        );

        var result = await ConvertHooks(app);

        Assert.Equal(
            InHandlerFile(
                $$"""
                public class Hook : {{IOnTaskEndingHandler}}
                {
                    public bool ShouldRunForTask(string taskId) => true;

                    public async Task<{{HandlerResult}}> Execute({{OnTaskEndingContext}} context)
                    {
                        {{IInstanceDataMutator}} dataMutator = context.InstanceDataMutator;
                        Instance instance = dataMutator.Instance;
                        var values = instance.Data.ToDictionary(d => d.DataType, d => (string?)d.Id);
                        foreach (var (key, value) in values) { (dataMutator.Instance.DataValues ??= new())[key] = value; }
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
                "await instanceClient.UpdateDataValues(instance, values);",
                "WARN",
                "the keys set here are known only at run time; the save fails the step when one of them is a key that dataFields in applicationmetadata.json derives (sum)."
            ),
            result.Messages
        );
        result.Compiles(Target.Value);
    }

    [Fact]
    public async Task ReplaceFormData_CompilesInAHelperWithoutTheFeaturesUsing()
    {
        var app = TestApp.Empty();
        app = app.WithFile(
            "App/" + HookPath,
            InApp(
                """
                public class Hook(Service service) : IProcessTaskEnd
                {
                    public async Task End(string taskId, Instance instance)
                    {
                        await service.Save(instance, new object());
                    }
                }
                """
            )
        );
        const string helper = "logic/Service.cs";
        app = app.WithFile(
            "App/" + helper,
            """
            using System.Threading.Tasks;
            using Altinn.App.Core.Internal.Data;
            using Altinn.Platform.Storage.Interface.Models;

            namespace App.Logic;

            public class Service(IDataClient client)
            {
                public async Task Save(Instance instance, object model)
                {
                    await client.UpdateFormData(instance, model, instance.Data[0]);
                }
            }
            """
        );

        var result = await ConvertHooks(app);

        Assert.Empty(result.Todos);
        // The upgrade makes Altinn.App.Core.Features a global using, so the name alone means the mutator.
        Assert.Contains("IInstanceDataMutator dataMutator", result.Text(helper), StringComparison.Ordinal);
        Assert.Contains("dataMutator.ReplaceFormData(", result.Text(helper), StringComparison.Ordinal);
        Assert.DoesNotContain("global::", result.Text(helper), StringComparison.Ordinal);
        result.Compiles(Target.Value);
    }

    [Fact]
    public async Task ReplaceFormData_DropsAnUnusedResultAndEvaluatesTheElementOnce()
    {
        var app = TestApp.Empty();
        app = app.WithFile(
            "App/" + HookPath,
            InApp(
                """
                public class Hook(IDataClient client) : IProcessTaskEnd
                {
                    public async Task End(string taskId, Instance instance)
                    {
                        int index = 0;
                        var model = new object();
                        var dataElement = await client.UpdateFormData(instance, model, instance.Data[index++]);
                    }
                }
                """
            )
        );

        var result = await ConvertHooks(app);

        var code = result.Text(HookPath);
        Assert.Contains("dataMutator.ReplaceFormData(instance.Data[index++], model);", code, StringComparison.Ordinal);
        Assert.DoesNotContain("GetDataElement", code, StringComparison.Ordinal);
        result.Compiles(Target.Value);
    }

    [Theory]
    [InlineData("var @event = await $call; Console.WriteLine(@event.Id);")]
    [InlineData("var saved = await $call; Console.WriteLine(saved.Filename);")]
    [InlineData("var other = new Hook(client); other.element = await $call;")]
    [InlineData(
        "int index = 0; var hooks = new[] { this }; hooks[index++].element = await client.UpdateFormData(instance, model, instance.Data[index]);"
    )]
    [InlineData("Action save = () => { $call; }; save();")]
    [InlineData("void Save() { $call; } Save();")]
    [InlineData("var saved = await $call; Func<string> id = () => saved.Id;")]
    [InlineData("var other = new Hook(client); other.element = await $call;", true)]
    [InlineData("Action save = () => { $call; }; save();", true)]
    public async Task ReplaceFormData_LeavesResultUsesAndNestedWritesForManualReview(string body, bool tracked = false)
    {
        var app = TestApp.Empty();
        const string call = "client.UpdateFormData(instance, model, element)";
        var write = body.Replace("$call", call, StringComparison.Ordinal);
        var model = tracked ? "await client.GetFormData<object>(instance, element)" : "new object()";
        app = app.WithFile(
            "App/" + HookPath,
            InApp(
                $$"""
                public class Hook(IDataClient client) : IProcessTaskEnd
                {
                    private DataElement element;

                    public async Task End(string taskId, Instance instance)
                    {
                        element = instance.Data[0];
                        var model = {{model}};
                        {{write}}
                        await Task.CompletedTask;
                    }
                }
                """
            )
        );

        var result = await ConvertHooks(app);

        Assert.Contains(write, result.Text(HookPath), StringComparison.Ordinal);
        Assert.Contains("ReplaceFormData", Assert.Single(result.Todos), StringComparison.Ordinal);
        result.Compiles(Target.Value);
    }

    [Theory]
    [InlineData("Action save = () => { client.UpdateFormData(instance, model, added); }; save();")]
    [InlineData("var saved = await client.UpdateFormData(instance, model, added); Console.WriteLine(saved.Id);")]
    [InlineData("await client.UpdateFormData(instance, new object(), added);")]
    public async Task ReplaceFormData_KeepsTheInsertWhenTheWriteNeedsItsDataElement(string write)
    {
        var app = TestApp.Empty();
        const string insert = "var added = await client.InsertFormData(instance, \"model\", model);";
        app = app.WithFile(
            "App/" + HookPath,
            InApp(
                $$"""
                public class Hook(IDataClient client) : IProcessTaskEnd
                {
                    public async Task End(string taskId, Instance instance)
                    {
                        var model = new object();
                        {{insert}}
                        {{write}}
                    }
                }
                """
            )
        );

        var result = await ConvertHooks(app);

        Assert.Contains(insert, result.Text(HookPath), StringComparison.Ordinal);
        Assert.Contains(write, result.Text(HookPath), StringComparison.Ordinal);
        Assert.Contains("ReplaceFormData", Assert.Single(result.Todos), StringComparison.Ordinal);
        result.Compiles(Target.Value);
    }

    [Fact]
    public async Task DeleteData_LeavesRemoveAllWithAnUnrelatedPredicateForReview()
    {
        var app = TestApp.Empty();
        const string source = """
            public class Hook(IDataClient client) : IProcessTaskEnd
            {
                public async Task End(string taskId, Instance instance)
                {
                    var id = new InstanceIdentifier(instance);
                    var element = instance.Data.First(d => d.DataType == "attachment");
                    await client.DeleteData(id.InstanceOwnerPartyId, id.InstanceGuid, Guid.Parse(element.Id), false);
                    instance.Data.RemoveAll(d => d.DataType == "internal");
                    Console.WriteLine(instance.Data.Count);
                }
            }
            """;
        app = app.WithFile("App/" + HookPath, InApp(source));

        var result = await ConvertHooks(app);

        Assert.Contains(
            "instance.Data.RemoveAll(d => d.DataType == \"internal\");",
            result.Text(HookPath),
            StringComparison.Ordinal
        );
        Assert.Contains(result.Todos, text => text.Contains("RemoveAll", StringComparison.Ordinal));
        result.Compiles(Target.Value);
    }

    [Fact]
    public async Task UpdateDataValues_EvaluatesTheWholeDictionaryBeforeChangingTheInstance()
    {
        var app = TestApp.Empty();
        app = app.WithFile(
            "App/" + HookPath,
            InApp(
                """
                public class Hook(IInstanceClient client) : IProcessTaskEnd
                {
                    public async Task End(string taskId, Instance instance)
                    {
                        await client.UpdateDataValues(instance, new() { ["a"] = "new", ["b"] = instance.DataValues!["a"] });
                    }
                }
                """
            )
        );

        var result = await ConvertHooks(app);

        var code = result.Text(HookPath);
        Assert.Contains(
            "string? value = instance.DataValues![\"a\"];\n        (dataMutator.Instance.DataValues ??= new())[\"a\"] = \"new\";",
            code,
            StringComparison.Ordinal
        );
        Assert.Contains("(dataMutator.Instance.DataValues ??= new())[\"b\"] = value;", code, StringComparison.Ordinal);
        result.Compiles(Target.Value);
    }

    [Fact]
    public async Task UpdateDataValues_PreservesWhenALocalDictionaryReadsTheInstance()
    {
        var app = TestApp.Empty();
        app = app.WithFile(
            "App/" + HookPath,
            InApp(
                """
                public class Hook(IInstanceClient client) : IProcessTaskEnd
                {
                    public async Task End(string taskId, Instance instance)
                    {
                        var changes = new Dictionary<string, string?> { ["previous"] = instance.DataValues!["status"] };
                        instance.DataValues["status"] = "submitted";
                        await client.UpdateDataValues(instance, changes);
                    }
                }
                """
            )
        );

        var result = await ConvertHooks(app);

        var code = result.Text(HookPath);
        Assert.Contains(
            "var changes = new Dictionary<string, string?> { [\"previous\"] = instance.DataValues![\"status\"] };",
            code,
            StringComparison.Ordinal
        );
        Assert.Contains("foreach (var (key, value) in changes)", code, StringComparison.Ordinal);
        result.Compiles(Target.Value);
    }

    [Fact]
    public async Task UpdateDataValues_ReportsLaterChangesThatTheStepWillAlsoSave()
    {
        var app = TestApp.Empty();
        app = app.WithFile(
            "App/" + HookPath,
            InApp(
                """
                public class Hook(IInstanceClient client) : IProcessTaskEnd
                {
                    public async Task End(string taskId, Instance instance)
                    {
                        instance.DataValues ??= new();
                        instance.DataValues["status"] = "submitted";
                        await client.UpdateDataValues(instance, instance.DataValues);
                        instance.DataValues["status"] = "local";
                    }
                }
                """
            )
        );

        var result = await ConvertHooks(app);

        Assert.Contains(
            result.Todos,
            text => text.Contains("v9 also saves this later change", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task AStagedValueKeepsAReadAndAThreadedHelperInItsArguments()
    {
        const string source = """
            public class Hook(IDataClient data, IInstanceClient client) : IProcessTaskEnd
            {
                public async Task End(string taskId, Instance instance)
                {
                    await client.UpdateDataValue(instance, "first", (await data.GetFormData(instance, instance.Data[0])).ToString());
                    await client.UpdateDataValue(instance, "second", await Read(instance));
                }

                private async Task<string?> Read(Instance instance) =>
                    (await data.GetFormData(instance, instance.Data[1])).ToString();
            }
            """;
        var result = await ConvertHooks(TestApp.Empty().WithFile("App/" + HookPath, InApp(source)));
        Assert.Contains("await dataMutator.GetFormData(instance.Data[0])", result.Text(HookPath));
        Assert.Contains("await Read(dataMutator)", result.Text(HookPath));
        result.Compiles(Target.Value);
    }
}
