using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Altinn.App.Api.Tests.Data;
using Altinn.App.Api.Tests.Data.apps.tdd.contributer_restriction.models;
using Altinn.App.Api.Tests.Mocks;
using Altinn.App.Core.Features;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Models;
using App.IntegrationTests.Mocks.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit.Abstractions;

namespace Altinn.App.Api.Tests.Controllers;

/// <summary>
/// A service task can save while its page loads. The save replaces data that the page's request is about to read at
/// the version the instance listed, which Storage refuses, and the request reads everything again. So bootstrap saves
/// what the read hooks changed only after all its reads.
/// </summary>
public class InstanceReadConflictTests : ApiTestBase
{
    private const string Org = "tdd";
    private const string App = "contributer-restriction";
    private const int InstanceOwnerPartyId = 500600;
    private static readonly Guid _instanceGuid = new("7b1d3c52-90e4-4f0b-8a6d-2c5e1f7a9d34");
    private static readonly Guid _dataGuid = new("7b1d3c52-90e4-4f0b-8a6d-2c5e1f7a9d35");
    private static readonly Guid _attachmentGuid = new("7b1d3c52-90e4-4f0b-8a6d-2c5e1f7a9d36");
    private static readonly string _instanceUrl = $"/{Org}/{App}/instances/{InstanceOwnerPartyId}/{_instanceGuid}";

    private readonly ApiTestStorageMetadata _storageMetadata = new();

    public InstanceReadConflictTests(ITestOutputHelper outputHelper)
        : base(outputHelper)
    {
        OverrideServicesForAllTests = services => services.Replace(ServiceDescriptor.Singleton(_storageMetadata));
        TestData.PrepareInstance(Org, App, InstanceOwnerPartyId, _instanceGuid);
    }

    [Fact]
    public async Task BootstrapForm_DataSavedAfterInstanceWasRead_ReturnsForm()
    {
        using HttpClient client = GetRootedUserClient(Org, App, userId: 1337, InstanceOwnerPartyId);
        SaveBeforeNextReadOf(_dataGuid);

        using HttpResponseMessage response = await client.GetAsync($"{_instanceUrl}/bootstrap-form/Task_1");

        string body = await response.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument form = JsonDocument.Parse(body);
        JsonElement dataModel = Assert.Single(form.RootElement.GetProperty("dataModels").EnumerateObject()).Value;
        Assert.Equal(_dataGuid.ToString(), dataModel.GetProperty("dataElementId").GetString());
        Assert.Equal(2, _storageMetadata.ContentReadCount);
    }

    [Fact]
    public async Task BootstrapForm_DataSavedBeforeValidatorReadsIt_ReturnsIssuesFromSecondRead()
    {
        var validator = new AttachmentValidator(onFirstRun: () => SaveBeforeNextReadOf(_attachmentGuid));
        OverrideServicesForThisTest = services => services.AddSingleton<IValidator>(validator);
        using HttpClient client = GetRootedUserClient(Org, App, userId: 1337, InstanceOwnerPartyId);

        using HttpResponseMessage response = await client.GetAsync($"{_instanceUrl}/bootstrap-form/Task_1");

        string body = await response.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument form = JsonDocument.Parse(body);
        JsonElement issue = Assert.Single(form.RootElement.GetProperty("validationIssues").EnumerateArray());
        Assert.Equal("run 2", issue.GetProperty("code").GetString());
    }

    [Fact]
    public async Task BootstrapForm_DataSavedBeforeValidatorReadsIt_SavesReadHookChangesOnce()
    {
        var validator = new AttachmentValidator(onFirstRun: () => SaveBeforeNextReadOf(_attachmentGuid));
        int runs = 0;
        var readHook = new ReadHook((instance, _) => instance.DataValues = new() { ["opened"] = $"run {++runs}" });
        OverrideServicesForThisTest = services =>
        {
            services.AddSingleton<IValidator>(validator);
            services.AddSingleton<IDataProcessor>(readHook);
        };
        using HttpClient client = GetRootedUserClient(Org, App, userId: 1337, InstanceOwnerPartyId);

        using HttpResponseMessage response = await client.GetAsync($"{_instanceUrl}/bootstrap-form/Task_1");

        OutputHelper.WriteLine(await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, readHook.Runs);
        Assert.Equal(1, _storageMetadata.AggregateMutationRequestCount);
    }

    [Fact]
    public async Task BootstrapForm_ElementOnlyValidatorsRead_StaysAsStored()
    {
        // Saved by an earlier version of the app, with a field the model has since dropped
        const string storedXml =
            "<Skjema><melding><name>Ada</name><reference>123</reference><toggle>true</toggle></melding></Skjema>";
        string blobPath = await AddDraft(storedXml);
        using HttpClient client = GetRootedUserClient(Org, App, userId: 1337, InstanceOwnerPartyId);

        using HttpResponseMessage response = await client.GetAsync($"{_instanceUrl}/bootstrap-form/Task_1");

        OutputHelper.WriteLine(await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, _storageMetadata.ContentReadCount);
        Assert.Equal(storedXml, await File.ReadAllTextAsync(blobPath));
    }

    [Fact]
    public async Task BootstrapForm_ReadHookSetsEmptyXmlText_ValidatesDataAsStored()
    {
        var readHook = new ReadHook(
            (_, data) => ((Skjema)data).Melding!.TagWithAttribute = new TagWithAttribute { value = "" }
        );
        OverrideServicesForThisTest = services => services.AddSingleton<IDataProcessor>(readHook);
        using HttpClient client = GetRootedUserClient(Org, App, userId: 1337, InstanceOwnerPartyId);

        using HttpResponseMessage response = await client.GetAsync($"{_instanceUrl}/bootstrap-form/Task_1");

        string body = await response.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument form = JsonDocument.Parse(body);
        JsonElement dataModel = form.RootElement.GetProperty("dataModels").GetProperty("default");
        JsonElement message = dataModel.GetProperty("initialData").GetProperty("melding");
        Assert.Equal(JsonValueKind.Null, message.GetProperty("tag-with-attribute").ValueKind);
        Assert.DoesNotContain(
            dataModel.GetProperty("initialValidationIssues").EnumerateArray(),
            issue => issue.GetProperty("source").GetString() == "DataAnnotations"
        );
    }

    [Fact]
    public async Task BootstrapForm_ValidatorOverridesAuthentication_SavesReadHookChangesAsTheUser()
    {
        var readHook = new ReadHook((_, data) => ((Skjema)data).Melding!.Name = "Ada");
        var validator = new InstanceValidator(dataAccessor =>
            dataAccessor.OverrideAuthenticationMethod(
                dataAccessor.GetDataType("default"),
                StorageAuthenticationMethod.ServiceOwner()
            )
        );
        OverrideServicesForThisTest = services =>
        {
            services.AddSingleton<IDataProcessor>(readHook);
            services.AddSingleton<IValidator>(validator);
        };
        using HttpClient client = GetRootedUserClient(Org, App, userId: 1337, InstanceOwnerPartyId);

        using HttpResponseMessage response = await client.GetAsync($"{_instanceUrl}/bootstrap-form/Task_1");

        OutputHelper.WriteLine(await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(validator.Ran);
        ApiTestStorageMetadata.SentMutation save = Assert.Single(_storageMetadata.SentMutations);
        Assert.IsType<AuthenticationMethod.UserToken>(save.AuthenticationMethod?.Request);
    }

    [Fact]
    public async Task BootstrapForm_ReadHookChangesDerivedText_ValidatorsSeeTheNewText()
    {
        var readHook = new ReadHook((_, data) => ((Skjema)data).Melding!.Name = "Ada");
        string? textSeenByValidator = null;
        var validator = new InstanceValidator(dataAccessor =>
            textSeenByValidator = dataAccessor.Instance.PresentationTexts?.GetValueOrDefault("Navn")
        );
        OverrideServicesForThisTest = services =>
        {
            services.AddSingleton<IDataProcessor>(readHook);
            services.AddSingleton<IValidator>(validator);
        };
        using HttpClient client = GetRootedUserClient(Org, App, userId: 1337, InstanceOwnerPartyId);

        using HttpResponseMessage response = await client.GetAsync($"{_instanceUrl}/bootstrap-form/Task_1");

        OutputHelper.WriteLine(await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(validator.Ran);
        Assert.Equal("Ada", textSeenByValidator);
        ApiTestStorageMetadata.SentMutation save = Assert.Single(_storageMetadata.SentMutations);
        Assert.Equal("Ada", save.Request.PresentationTexts["Navn"]);
    }

    [Fact]
    public async Task BootstrapForm_ValidatorsReadDataThatFeedsATextAsWell_SavesOnlyReadHookChanges()
    {
        var readHook = new ReadHook((_, data) => ((Skjema)data).Melding!.Name = "Ada");
        OverrideServicesForThisTest = services =>
        {
            services.AddSingleton<IDataProcessor>(readHook);
            services.AddSingleton(
                AppFilesMutationHook.ApplicationMetadata(appMetadata =>
                    appMetadata.PresentationFields!.Add(
                        new DataField
                        {
                            Id = "Utkast",
                            DataTypeId = "userInteractionUnspecified",
                            Path = "melding.name",
                        }
                    )
                )
            );
        };
        await AddDraft("<Skjema><melding><name>Grace</name></melding></Skjema>");
        using HttpClient client = GetRootedUserClient(Org, App, userId: 1337, InstanceOwnerPartyId);

        using HttpResponseMessage response = await client.GetAsync($"{_instanceUrl}/bootstrap-form/Task_1");

        OutputHelper.WriteLine(await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, _storageMetadata.ContentReadCount);
        ApiTestStorageMetadata.SentMutation save = Assert.Single(_storageMetadata.SentMutations);
        Assert.Equal(["Navn"], save.Request.PresentationTexts.Keys);
    }

    [Fact]
    public async Task BootstrapForm_ValidatorChangesRefs_SavesTheRefsAsStored()
    {
        var storedRef = Guid.NewGuid();
        string elementPath = TestData.GetDataElementPath(Org, App, InstanceOwnerPartyId, _instanceGuid, _dataGuid);
        var element = JsonSerializer.Deserialize<DataElement>(
            await File.ReadAllTextAsync(elementPath),
            JsonSerializerOptions.Web
        )!;
        element.Refs = [storedRef];
        await File.WriteAllTextAsync(elementPath, JsonSerializer.Serialize(element, JsonSerializerOptions.Web));
        var readHook = new ReadHook((_, data) => ((Skjema)data).Melding!.Name = "Ada");
        var validator = new InstanceValidator(dataAccessor =>
            dataAccessor.Instance.Data.Single(d => d.Id == _dataGuid.ToString()).Refs!.Add(Guid.NewGuid())
        );
        OverrideServicesForThisTest = services =>
        {
            services.AddSingleton<IDataProcessor>(readHook);
            services.AddSingleton<IValidator>(validator);
        };
        using HttpClient client = GetRootedUserClient(Org, App, userId: 1337, InstanceOwnerPartyId);

        using HttpResponseMessage response = await client.GetAsync($"{_instanceUrl}/bootstrap-form/Task_1");

        OutputHelper.WriteLine(await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(validator.Ran);
        ApiTestStorageMetadata.SentMutation save = Assert.Single(_storageMetadata.SentMutations);
        Assert.Equal([storedRef], Assert.Single(save.Request.UpdateDataElements).Refs!);
    }

    [Fact]
    public async Task BootstrapForm_ValidatorAbandonsChanges_SavesNothing()
    {
        var readHook = new ReadHook((_, data) => ((Skjema)data).Melding!.Name = "Ada");
        var validator = new InstanceValidator(dataAccessor =>
            ((IInstanceDataMutator)dataAccessor).AbandonAllChanges([
                new ValidationIssue { Code = "abandoned", Severity = ValidationIssueSeverity.Error },
            ])
        );
        OverrideServicesForThisTest = services =>
        {
            services.AddSingleton<IDataProcessor>(readHook);
            services.AddSingleton<IValidator>(validator);
        };
        using HttpClient client = GetRootedUserClient(Org, App, userId: 1337, InstanceOwnerPartyId);

        using HttpResponseMessage response = await client.GetAsync($"{_instanceUrl}/bootstrap-form/Task_1");

        OutputHelper.WriteLine(await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(validator.Ran);
        Assert.Empty(_storageMetadata.SentMutations);
    }

    [Fact]
    public async Task Validate_DataSavedAfterInstanceWasRead_ReturnsIssues()
    {
        using HttpClient client = GetRootedUserClient(Org, App, userId: 1337, InstanceOwnerPartyId);
        SaveBeforeNextReadOf(_dataGuid);

        using HttpResponseMessage response = await client.GetAsync($"{_instanceUrl}/validate");

        OutputHelper.WriteLine(await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(await response.Content.ReadFromJsonAsync<List<JsonElement>>());
        Assert.Equal(2, _storageMetadata.ContentReadCount);
    }

    /// <summary>A data model of a type no layout uses, which only the validators of all data elements read.</summary>
    private async Task<string> AddDraft(string xml)
    {
        var draftGuid = Guid.NewGuid();
        var draft = new DataElement
        {
            Id = draftGuid.ToString(),
            InstanceGuid = _instanceGuid.ToString(),
            DataType = "userInteractionUnspecified",
            ContentType = "application/xml",
        };
        string blobPath = TestData.GetDataBlobPath(Org, App, InstanceOwnerPartyId, _instanceGuid, draftGuid);
        await File.WriteAllTextAsync(
            TestData.GetDataElementPath(Org, App, InstanceOwnerPartyId, _instanceGuid, draftGuid),
            JsonSerializer.Serialize(draft, JsonSerializerOptions.Web)
        );
        await File.WriteAllTextAsync(blobPath, xml);
        return blobPath;
    }

    private void SaveBeforeNextReadOf(Guid dataElementId) =>
        _storageMetadata.BumpDataElementBeforeNextContentRead(
            new InstanceIdentifier(InstanceOwnerPartyId, _instanceGuid),
            dataElementId
        );

    private sealed class ReadHook(Action<Instance, object> onRead) : IDataProcessor
    {
        public int Runs { get; private set; }

        public Task ProcessDataRead(Instance instance, Guid? dataId, object data, string? language)
        {
            Runs++;
            onRead(instance, data);
            return Task.CompletedTask;
        }

        public Task ProcessDataWrite(
            Instance instance,
            Guid? dataId,
            object data,
            object? previousData,
            string? language
        ) => Task.CompletedTask;
    }

    private sealed class InstanceValidator(Action<IInstanceDataAccessor> onValidate) : IValidator
    {
        public bool Ran { get; private set; }

        public string TaskId => "Task_1";

        public string ValidationSource => nameof(InstanceValidator);

        public bool NoIncrementalValidation => false;

        public Task<bool> HasRelevantChanges(
            IInstanceDataAccessor dataAccessor,
            string taskId,
            DataElementChanges changes
        ) => Task.FromResult(true);

        public Task<List<ValidationIssue>> Validate(IInstanceDataAccessor dataAccessor, string taskId, string? language)
        {
            Ran = true;
            onValidate(dataAccessor);
            return Task.FromResult<List<ValidationIssue>>([]);
        }
    }

    private sealed class AttachmentValidator(Action onFirstRun) : IValidator
    {
        private int _runs;

        public string TaskId => "Task_1";

        public string ValidationSource => nameof(AttachmentValidator);

        public bool NoIncrementalValidation => false;

        public Task<bool> HasRelevantChanges(
            IInstanceDataAccessor dataAccessor,
            string taskId,
            DataElementChanges changes
        ) => Task.FromResult(true);

        public async Task<List<ValidationIssue>> Validate(
            IInstanceDataAccessor dataAccessor,
            string taskId,
            string? language
        )
        {
            if (++_runs == 1)
            {
                onFirstRun();
            }

            await dataAccessor.GetBinaryData(new DataElementIdentifier(_attachmentGuid));
            return [new ValidationIssue { Code = $"run {_runs}", Severity = ValidationIssueSeverity.Error }];
        }
    }
}
