using System.Text.Json;
using System.Text.Json.Serialization;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.Validation;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Validation;
using Altinn.App.Tests.Common.Fixtures;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Altinn.App.Core.Tests.Internal.Data;

/// <summary>
/// A transition prepares the unit of work's changes in Storage, and its validators read a view with the form data as
/// the user has it.
/// </summary>
public sealed class InstanceDataUnitOfWorkPrepareTests
{
    private const string TaskId = "Task_1";
    private static readonly Guid _preparedMutationId = Guid.Parse("6d2b8f0e-7c1a-4b8e-9e1f-2a3b4c5d6e7f");
    private static readonly Dictionary<Guid, ReadOnlyMemory<byte>> _nothingChangedBeforeACleanup = [];

    public sealed class GroupModel
    {
        [JsonPropertyName("group")]
        public List<GroupRow>? Group { get; set; }
    }

    public sealed class GroupRow
    {
        [JsonPropertyName("hideRow")]
        public bool HideRow { get; set; }

        [JsonPropertyName("value")]
        public string? Value { get; set; }
    }

    /// <summary>
    /// Flags each row whose value is "invalid", by its index in the data it reads.
    /// </summary>
    private sealed class InvalidRowValidator : IValidator
    {
        public string TaskId => InstanceDataUnitOfWorkPrepareTests.TaskId;

        public bool NoIncrementalValidation => true;

        public Task<bool> HasRelevantChanges(
            IInstanceDataAccessor dataAccessor,
            string taskId,
            DataElementChanges changes
        ) => throw new NotSupportedException();

        public async Task<List<ValidationIssue>> Validate(
            IInstanceDataAccessor dataAccessor,
            string taskId,
            string? language
        )
        {
            DataElement dataElement = dataAccessor.Instance.Data.Single();
            var model = (GroupModel)await dataAccessor.GetFormData(dataElement);
            return
            [
                .. (model.Group ?? [])
                    .Select((row, index) => (row, index))
                    .Where(entry => entry.row.Value == "invalid")
                    .Select(entry => new ValidationIssue
                    {
                        Code = "invalid",
                        Severity = ValidationIssueSeverity.Error,
                        DataElementId = dataElement.Id,
                        Field = $"group[{entry.index}].value",
                    }),
            ];
        }
    }

    private sealed class Setup : IAsyncDisposable
    {
        public required MockedServiceCollection Services { get; init; }
        public required WrappedServiceProvider Provider { get; init; }
        public required InstanceDataUnitOfWork Data { get; init; }

        public ValueTask DisposeAsync() => Provider.DisposeAsync();

        public static async Task<Setup> Create(GroupModel model)
        {
            var services = new MockedServiceCollection();
            services.AppSettings.RemoveHiddenData = true;
            DataType dataType = services.AddDataType<GroupModel>(taskId: TaskId);
            services.AddLayoutSet(
                dataType,
                """
                {
                    "data": {
                        "layout": [
                            {
                                "id": "group",
                                "type": "RepeatingGroup",
                                "dataModelBindings": { "group": "group" },
                                "maxCount": 5,
                                "children": ["value"],
                                "hiddenRow": ["dataModel", "group.hideRow"]
                            },
                            {
                                "id": "value",
                                "type": "Input",
                                "dataModelBindings": { "simpleBinding": "group.value" }
                            }
                        ]
                    }
                }
                """
            );
            services
                .Mock<IAppResources>()
                .Setup(r => r.GetLayoutSettingsForFolder(TaskId))
                .Returns(new LayoutSettings());
            services
                .Mock<IDataElementAccessChecker>()
                .Setup(c => c.CanRead(It.IsAny<Instance>(), It.IsAny<DataType>()))
                .ReturnsAsync(true);
            services.Services.AddTransient<ILayoutEvaluatorStateInitializer, LayoutEvaluatorStateInitializer>();
            services.Services.AddTransient<TaskFormDataFinalizer>();
            services.Services.AddSingleton<IValidator, InvalidRowValidator>();
            services.Services.AddSingleton(Mock.Of<Microsoft.Extensions.Hosting.IHostEnvironment>());
            services.AddDataType(
                new DataType
                {
                    Id = "attachment",
                    AllowedContentTypes = ["application/pdf"],
                    TaskIds = [TaskId],
                }
            );

            var instanceGuid = Guid.NewGuid();
            var dataElement = new DataElement
            {
                Id = Guid.NewGuid().ToString(),
                InstanceGuid = instanceGuid.ToString(),
                DataType = dataType.Id,
                ContentType = "application/xml",
            };
            var instance = new Instance
            {
                Id = $"123456/{instanceGuid}",
                AppId = $"{MockedServiceCollection.Org}/{MockedServiceCollection.App}",
                InstanceOwner = new InstanceOwner { PartyId = "123456" },
                Data = [dataElement],
                Process = new ProcessState { CurrentTask = new ProcessElementInfo { ElementId = TaskId } },
            };
            services.Storage.AddInstance(instance);

            Instance? wouldBe = null;
            services
                .Mock<IInstanceMutationClient>()
                .Setup(c =>
                    c.PrepareInstanceMutation(
                        123456,
                        instanceGuid,
                        It.IsAny<StorageInstanceMutationPrepareRequest>(),
                        It.IsAny<IReadOnlyDictionary<string, StorageInstanceMutationContent>>(),
                        It.IsAny<StorageAuthenticationMethod>(),
                        It.IsAny<StorageWritePreconditions>(),
                        It.IsAny<CancellationToken>()
                    )
                )
                .ReturnsAsync(
                    (
                        int _,
                        Guid _,
                        StorageInstanceMutationPrepareRequest prepare,
                        IReadOnlyDictionary<string, StorageInstanceMutationContent> _,
                        StorageAuthenticationMethod _,
                        StorageWritePreconditions _,
                        CancellationToken _
                    ) =>
                    {
                        Instance instanceAfter =
                            JsonSerializer.Deserialize<Instance>(JsonSerializer.SerializeToUtf8Bytes(wouldBe))
                            ?? throw new InvalidOperationException("Nothing to prepare from.");
                        List<Guid> created = [.. prepare.CreateDataElements.Select(_ => Guid.NewGuid())];
                        instanceAfter.Data.AddRange(
                            prepare.CreateDataElements.Zip(
                                created,
                                (create, id) => new DataElement { Id = id.ToString(), DataType = create.DataType }
                            )
                        );
                        return new PreparedInstanceMutation(
                            _preparedMutationId,
                            instanceAfter,
                            created,
                            SignDocument: null
                        );
                    }
                );

            WrappedServiceProvider provider = services.BuildServiceProvider();
            services.Storage.AddDataRaw(
                Guid.Parse(dataElement.Id),
                provider
                    .GetRequiredService<Altinn.App.Core.Helpers.Serialization.ModelSerializationService>()
                    .SerializeToStorage(model, dataType, dataElement)
                    .data.ToArray()
            );
            InstanceDataUnitOfWork data = await provider
                .GetRequiredService<InstanceDataUnitOfWorkInitializer>()
                .Init(
                    JsonSerializer.Deserialize<Instance>(JsonSerializer.SerializeToUtf8Bytes(instance))
                        ?? throw new InvalidOperationException("The instance could not be copied."),
                    new StorageVersionMetadata(InstanceVersion: 4, ProcessStateVersion: 2),
                    TaskId,
                    language: null
                );
            wouldBe = JsonSerializer.Deserialize<Instance>(JsonSerializer.SerializeToUtf8Bytes(instance));
            return new Setup
            {
                Services = services,
                Provider = provider,
                Data = data,
            };
        }
    }

    /// <summary>
    /// Task end deletes hidden rows, so an issue path into the final data would point at another row in the user's
    /// copy. The validators read the user's copy, and the prepare carries the final data.
    /// </summary>
    [Fact]
    public async Task UserView_AfterACleanupDeletesAHiddenRow_LetsIssuesPointAtTheRowTheUserSees()
    {
        await using Setup setup = await Setup.Create(
            new GroupModel
            {
                Group = [new GroupRow { HideRow = true, Value = "hidden" }, new GroupRow { Value = "invalid" }],
            }
        );
        InstanceDataUnitOfWork data = setup.Data;
        IServiceProvider provider = setup.Provider;

        Dictionary<Guid, ReadOnlyMemory<byte>> userFormData = data.GetChangedFormData();
        await provider.GetRequiredService<TaskFormDataFinalizer>().Finalize(data, TaskId);
        (PreparedInstanceMutation? prepared, InstanceDataUnitOfWork userView) = await data.Prepare(
            userFormData,
            sign: null,
            CancellationToken.None
        );
        List<ValidationIssueWithSource> issues = await provider
            .GetRequiredService<IValidationService>()
            .ValidateInstanceAtTask(userView, TaskId, ignoredValidators: null, onlyIncrementalValidators: null, null);

        Assert.Equal(_preparedMutationId, prepared?.Id);
        Assert.Equal("group[1].value", Assert.Single(issues, issue => issue.Code == "invalid").Field);
        // The unit of work holds the data as the prepare writes it.
        var final = (GroupModel)await data.GetFormData(data.Instance.Data.Single());
        Assert.Equal("invalid", Assert.Single(final.Group ?? []).Value);
    }

    /// <summary>
    /// What the request changed before the cleanup is what the user has, so the view shows it rather than what Storage
    /// had.
    /// </summary>
    [Fact]
    public async Task UserView_ShowsWhatTheRequestChangedBeforeTheCleanup()
    {
        await using Setup setup = await Setup.Create(
            new GroupModel { Group = [new GroupRow { HideRow = true, Value = "hidden" }] }
        );
        InstanceDataUnitOfWork data = setup.Data;
        IServiceProvider provider = setup.Provider;
        var model = (GroupModel)await data.GetFormData(data.Instance.Data.Single());
        model.Group?.Add(new GroupRow { Value = "invalid" });

        Dictionary<Guid, ReadOnlyMemory<byte>> userFormData = data.GetChangedFormData();
        await provider.GetRequiredService<TaskFormDataFinalizer>().Finalize(data, TaskId);
        (_, InstanceDataUnitOfWork userView) = await data.Prepare(userFormData, sign: null, CancellationToken.None);
        List<ValidationIssueWithSource> issues = await provider
            .GetRequiredService<IValidationService>()
            .ValidateInstanceAtTask(userView, TaskId, ignoredValidators: null, onlyIncrementalValidators: null, null);

        Assert.Equal("group[1].value", Assert.Single(issues, issue => issue.Code == "invalid").Field);
    }

    /// <summary>
    /// A prepared sign hashed the form data as task end leaves it, so the signature hash check reads it as committed,
    /// while the other validators read it as the user has it. The sign document is served from memory.
    /// </summary>
    [Fact]
    public async Task UserView_OfAPreparedSign_ServesTheCommittedContentAndTheSignDocument()
    {
        await using Setup setup = await Setup.Create(
            new GroupModel
            {
                Group = [new GroupRow { HideRow = true, Value = "hidden" }, new GroupRow { Value = "shown" }],
            }
        );
        InstanceDataUnitOfWork data = setup.Data;
        DataElement formElement = data.Instance.Data.Single();
        ReadOnlyMemory<byte> usersContent = await data.GetBinaryData(formElement);
        var signDocument = new SignDocument { Id = Guid.NewGuid().ToString(), InstanceGuid = data.Instance.Id };
        setup
            .Services.Mock<IInstanceMutationClient>()
            .Setup(c =>
                c.PrepareInstanceMutation(
                    It.IsAny<int>(),
                    It.IsAny<Guid>(),
                    It.IsAny<StorageInstanceMutationPrepareRequest>(),
                    It.IsAny<IReadOnlyDictionary<string, StorageInstanceMutationContent>>(),
                    It.IsAny<StorageAuthenticationMethod>(),
                    It.IsAny<StorageWritePreconditions>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(() =>
            {
                Instance wouldBe =
                    JsonSerializer.Deserialize<Instance>(JsonSerializer.SerializeToUtf8Bytes(data.Instance))
                    ?? throw new InvalidOperationException("The instance could not be copied.");
                wouldBe.Data.Add(new DataElement { Id = signDocument.Id, DataType = "signatures" });
                return new PreparedInstanceMutation(_preparedMutationId, wouldBe, [], signDocument);
            });

        Dictionary<Guid, ReadOnlyMemory<byte>> userFormData = data.GetChangedFormData();
        await setup.Provider.GetRequiredService<TaskFormDataFinalizer>().Finalize(data, TaskId);
        (_, InstanceDataUnitOfWork userView) = await data.Prepare(
            userFormData,
            new SignRequest { DataElementSignatures = [] },
            CancellationToken.None
        );

        IInvocation prepare = Assert.Single(setup.Services.Mock<IInstanceMutationClient>().Invocations);
        var body = (StorageInstanceMutationPrepareRequest)prepare.Arguments[2];
        var content = (IReadOnlyDictionary<string, StorageInstanceMutationContent>)prepare.Arguments[3];
        ReadOnlyMemory<byte> written = content[Assert.Single(body.UpdateDataElements).ContentPartName].Bytes;
        Assert.NotNull(body.Sign);
        Assert.True((await userView.GetBinaryData(formElement)).Span.SequenceEqual(usersContent.Span));
        Assert.True(
            (await ((IInstanceDataAccessor)userView).GetCommittedBinaryData(formElement)).Span.SequenceEqual(
                written.Span
            )
        );
        Assert.Equal(
            signDocument.Id,
            JsonSerializer
                .Deserialize<SignDocument>(
                    (await userView.GetBinaryData(new DataElementIdentifier(signDocument.Id))).Span,
                    JsonSerializerOptions.Web
                )
                ?.Id
        );
    }

    /// <summary>
    /// Storage takes a sign only with the signer's own token, so changes that need the service owner's cannot go with
    /// it.
    /// </summary>
    [Fact]
    public async Task Prepare_ASignWithChangesThatNeedTheServiceOwnersToken_Throws()
    {
        await using Setup setup = await Setup.Create(new GroupModel { Group = [new GroupRow { Value = "a" }] });
        InstanceDataUnitOfWork data = setup.Data;
        data.OverrideAuthenticationMethod(
            setup.Services.AppMetadata.DataTypes.Single(dataType => dataType.Id == "attachment"),
            StorageAuthenticationMethod.ServiceOwner()
        );
        data.AddBinaryDataElement("attachment", "application/pdf", "a.pdf", "%PDF"u8.ToArray());

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            data.Prepare(
                _nothingChangedBeforeACleanup,
                new SignRequest { DataElementSignatures = [] },
                CancellationToken.None
            )
        );
        Assert.Contains("signer's own token", exception.Message, StringComparison.Ordinal);
        Assert.Empty(setup.Services.Mock<IInstanceMutationClient>().Invocations);
    }

    [Fact]
    public async Task Prepare_WithNothingChanged_PreparesNothing()
    {
        await using Setup setup = await Setup.Create(new GroupModel { Group = [new GroupRow { Value = "a" }] });

        (PreparedInstanceMutation? prepared, InstanceDataUnitOfWork userView) = await setup.Data.Prepare(
            _nothingChangedBeforeACleanup,
            sign: null,
            CancellationToken.None
        );

        Assert.Null(prepared);
        Assert.Same(setup.Data, userView);
        setup
            .Services.Mock<IInstanceMutationClient>()
            .Verify(
                c =>
                    c.PrepareInstanceMutation(
                        It.IsAny<int>(),
                        It.IsAny<Guid>(),
                        It.IsAny<StorageInstanceMutationPrepareRequest>(),
                        It.IsAny<IReadOnlyDictionary<string, StorageInstanceMutationContent>>(),
                        It.IsAny<StorageAuthenticationMethod>(),
                        It.IsAny<StorageWritePreconditions>(),
                        It.IsAny<CancellationToken>()
                    ),
                Times.Never()
            );
    }

    /// <summary>
    /// The prepare goes at the versions the unit of work read with the user's token, and what it writes is served from
    /// memory afterwards, since Storage shows it to nobody until the commit.
    /// </summary>
    [Fact]
    public async Task Prepare_SendsTheChangesAtTheVersionsRead_AndServesTheWrittenContentFromMemory()
    {
        await using Setup setup = await Setup.Create(new GroupModel { Group = [new GroupRow { Value = "a" }] });
        InstanceDataUnitOfWork data = setup.Data;
        DataElement dataElement = data.Instance.Data.Single();
        var model = (GroupModel)await data.GetFormData(dataElement);
        model.Group?.Add(new GroupRow { Value = "b" });

        (PreparedInstanceMutation? prepared, _) = await data.Prepare(
            _nothingChangedBeforeACleanup,
            sign: null,
            CancellationToken.None
        );

        Assert.NotNull(prepared);
        IInvocation prepare = Assert.Single(setup.Services.Mock<IInstanceMutationClient>().Invocations);
        Assert.Equal(StorageAuthenticationMethod.CurrentUser(), prepare.Arguments[4]);
        Assert.Equal(new StorageWritePreconditions(ProcessStateVersion: 2, InstanceVersion: 4), prepare.Arguments[5]);
        var body = (StorageInstanceMutationPrepareRequest)prepare.Arguments[2];
        StorageInstanceMutationUpdateDataElement update = Assert.Single(body.UpdateDataElements);
        var content = (IReadOnlyDictionary<string, StorageInstanceMutationContent>)prepare.Arguments[3];
        ReadOnlyMemory<byte> served = await data.GetBinaryData(dataElement);
        Assert.True(served.Span.SequenceEqual(content[update.ContentPartName].Bytes.Span));
        // The commit expects the versions the prepare was made at.
        Assert.Equal(new StorageVersionMetadata(InstanceVersion: 4, ProcessStateVersion: 2), data.StorageVersions);
        Assert.Empty(data.GetDataElementChanges(initializeAltinnRowId: false).AllChanges);
    }

    /// <summary>
    /// Changes to a data type the app writes as the service owner are prepared as the service owner, as a save would
    /// write them.
    /// </summary>
    [Fact]
    public async Task Prepare_WithTheTokenASaveWouldUse()
    {
        await using Setup setup = await Setup.Create(new GroupModel { Group = [new GroupRow { Value = "a" }] });
        InstanceDataUnitOfWork data = setup.Data;
        data.OverrideAuthenticationMethod(
            setup.Services.AppMetadata.DataTypes.Single(dataType => dataType.Id == "attachment"),
            StorageAuthenticationMethod.ServiceOwner()
        );
        data.AddBinaryDataElement("attachment", "application/pdf", "a.pdf", "%PDF"u8.ToArray());

        await data.Prepare(_nothingChangedBeforeACleanup, sign: null, CancellationToken.None);

        IInvocation prepare = Assert.Single(setup.Services.Mock<IInstanceMutationClient>().Invocations);
        Assert.Equal(StorageAuthenticationMethod.ServiceOwner(), prepare.Arguments[4]);
    }

    /// <summary>
    /// An action can write to Storage through the clients too. The unit of work takes on what Storage has now, keeps
    /// its own changes, and reads again what changed.
    /// </summary>
    [Fact]
    public async Task AdoptStorageState_KeepsTheChangesAndReadsAgainWhatChangedInStorage()
    {
        await using Setup setup = await Setup.Create(new GroupModel { Group = [new GroupRow { Value = "a" }] });
        InstanceDataUnitOfWork data = setup.Data;
        DataElement dataElement = data.Instance.Data.Single();
        await data.GetFormData(dataElement);
        data.Instance.DataValues = new Dictionary<string, string> { ["fromTheAction"] = "1" };
        data.AddBinaryDataElement("attachment", "application/pdf", "a.pdf", "%PDF"u8.ToArray());

        // Storage now has other content for the form, and another instance version.
        byte[] written = setup
            .Provider.GetRequiredService<Altinn.App.Core.Helpers.Serialization.ModelSerializationService>()
            .SerializeToStorage(
                new GroupModel { Group = [new GroupRow { Value = "written directly" }] },
                setup.Services.AppMetadata.DataTypes.Single(dataType => dataType.Id == dataElement.DataType),
                dataElement
            )
            .data.ToArray();
        string directBlobVersion = Altinn.App.Tests.Common.Mocks.StorageClientInterceptor.CreateBlobVersionId(2);
        setup.Services.Storage.AddDataRaw(Guid.Parse(dataElement.Id), written, directBlobVersion);
        Instance current =
            JsonSerializer.Deserialize<Instance>(JsonSerializer.SerializeToUtf8Bytes(data.Instance))
            ?? throw new InvalidOperationException("The instance could not be copied.");
        current.DataValues = null;
        current.Data.Single().BlobVersionId = directBlobVersion;
        var versions = new StorageVersionMetadata(InstanceVersion: 5, ProcessStateVersion: 2);

        data.AdoptStorageState(new InstanceWithStorageMetadata(current, versions));

        Assert.Equal(versions, data.StorageVersions);
        var reread = (GroupModel)await data.GetFormData(data.Instance.Data.Single());
        Assert.Equal("written directly", Assert.Single(reread.Group ?? []).Value);
        Assert.Equal("1", data.Instance.DataValues?["fromTheAction"]);
        Assert.Single(
            data.GetDataElementChanges(initializeAltinnRowId: false).AllChanges,
            change => change.Type == ChangeType.Created
        );
    }

    [Fact]
    public async Task AdoptStorageState_WhenAnElementChangedBothThroughTheUnitOfWorkAndInStorage_Throws()
    {
        await using Setup setup = await Setup.Create(new GroupModel { Group = [new GroupRow { Value = "a" }] });
        InstanceDataUnitOfWork data = setup.Data;
        DataElement dataElement = data.Instance.Data.Single();
        var model = (GroupModel)await data.GetFormData(dataElement);
        model.Group?.Add(new GroupRow { Value = "b" });
        Instance current =
            JsonSerializer.Deserialize<Instance>(JsonSerializer.SerializeToUtf8Bytes(data.Instance))
            ?? throw new InvalidOperationException("The instance could not be copied.");
        current.Data.Single().BlobVersionId = "direct";

        Assert.Throws<InvalidOperationException>(() =>
            data.AdoptStorageState(
                new InstanceWithStorageMetadata(
                    current,
                    new StorageVersionMetadata(InstanceVersion: 5, ProcessStateVersion: 2)
                )
            )
        );
    }
}
