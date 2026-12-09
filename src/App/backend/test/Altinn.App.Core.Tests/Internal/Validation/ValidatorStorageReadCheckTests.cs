using System.Collections.Concurrent;
using System.Text.Json;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.Validation;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Validation;
using Altinn.App.Tests.Common.Fixtures;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moq;

namespace Altinn.App.Core.Tests.Internal.Validation;

public sealed class ValidatorStorageReadCheckTests
{
    private const string TaskId = "Task_1";
    private const string DataTypeId = "attachment";
    private const int PartyId = 500600;

    private static readonly Dictionary<
        string,
        (string Call, Func<IServiceProvider, StoredInstance, Task> Read)
    > _reads = new()
    {
        ["GetBinaryData"] = (
            "IDataClient.GetBinaryData",
            async (sp, stored) =>
            {
                await using Stream stream = await DataClient(sp)
                    .GetBinaryData(PartyId, stored.InstanceGuid, stored.DataGuid);
            }
        ),
        ["GetBinaryDataStream"] = (
            "IDataClient.GetBinaryDataStream",
            async (sp, stored) =>
            {
                await using Stream stream = await DataClient(sp)
                    .GetBinaryDataStream(PartyId, stored.InstanceGuid, stored.DataGuid);
            }
        ),
        ["GetDataBytes"] = (
            "IDataClient.GetDataBytes",
            (sp, stored) => DataClient(sp).GetDataBytes(PartyId, stored.InstanceGuid, stored.DataGuid)
        ),
        ["GetFormData"] = (
            "IDataClient.GetFormData",
            (sp, stored) => DataClient(sp).GetFormData(stored.Instance, stored.Instance.Data[0])
        ),
#pragma warning disable CS0618 // Type or member is obsolete
        ["GetFormData by ids"] = (
            "IDataClient.GetFormData",
            (sp, stored) =>
                DataClient(sp)
                    .GetFormData(
                        stored.InstanceGuid,
                        typeof(object),
                        MockedServiceCollection.Org,
                        MockedServiceCollection.App,
                        PartyId,
                        stored.DataGuid
                    )
        ),
#pragma warning restore CS0618
        ["GetBinaryDataList"] = (
            "IDataClient.GetBinaryDataList",
            (sp, stored) => DataClient(sp).GetBinaryDataList(PartyId, stored.InstanceGuid)
        ),
        ["GetInstance by ids"] = (
            "IInstanceClient.GetInstance",
            (sp, stored) =>
                InstanceClient(sp)
                    .GetInstance(MockedServiceCollection.App, MockedServiceCollection.Org, PartyId, stored.InstanceGuid)
        ),
        ["GetInstance"] = (
            "IInstanceClient.GetInstance",
            (sp, stored) => InstanceClient(sp).GetInstance(stored.Instance)
        ),
    };

    public static TheoryData<string> Reads => [.. _reads.Keys];

    [Theory]
    [MemberData(nameof(Reads))]
    public async Task Development_ValidatorThatReadsTheInstanceItValidates_Throws(string read)
    {
        var fixture = new Fixture(Environments.Development);
        fixture.AddValidator("TheValidator", (sp, _) => _reads[read].Read(sp, fixture.Validated));
        await using WrappedServiceProvider provider = fixture.Build();

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await GetValidationService(provider)
                .ValidateInstanceAtTask(
                    await fixture.CreateAccessor(provider, fixture.Validated),
                    TaskId,
                    null,
                    null,
                    null
                )
        );

        Assert.Contains("TheValidator", exception.Message, StringComparison.Ordinal);
        Assert.Contains(_reads[read].Call, exception.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(IInstanceDataAccessor), exception.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Services.Storage.RequestsResponses);
    }

    [Fact]
    public async Task Development_ValidatorThatReadsTheInstanceItValidatesInAnIncrementalRun_Throws()
    {
        var fixture = new Fixture(Environments.Development);
        fixture.AddValidator("TheValidator", (sp, _) => _reads["GetDataBytes"].Read(sp, fixture.Validated));
        await using WrappedServiceProvider provider = fixture.Build();

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await GetValidationService(provider)
                .ValidateIncrementalFormData(
                    await fixture.CreateAccessor(provider, fixture.Validated),
                    TaskId,
                    new DataElementChanges([]),
                    null,
                    null
                )
        );

        Assert.Contains("TheValidator", exception.Message, StringComparison.Ordinal);
    }

    // ITaskValidator and IDataElementValidator get the instance but no IInstanceDataAccessor, so the content of the
    // instance's data elements is only in Storage for them. The way out is to implement IValidator instead, as the docs
    // say, but the message tells them to read through "the IInstanceDataAccessor the validator receives".
    [Theory]
    [InlineData(nameof(ITaskValidator))]
    [InlineData(nameof(IDataElementValidator))]
    public async Task Development_ValidatorWithoutAnAccessorThatReadsTheInstanceItValidates_IsToldToImplementIValidator(
        string validatorKind
    )
    {
        var fixture = new Fixture(Environments.Development);
        fixture
            .Services.Mock<IDataElementAccessChecker>()
            .Setup(checker => checker.CanRead(It.IsAny<Instance>(), It.IsAny<DataType>()))
            .ReturnsAsync(true);
        if (validatorKind == nameof(ITaskValidator))
        {
            fixture.Services.Services.AddSingleton<ITaskValidator>(sp => new ReadingTaskValidator(() =>
                _reads["GetDataBytes"].Read(sp, fixture.Validated)
            ));
        }
        else
        {
            fixture.Services.Services.AddSingleton<IDataElementValidator>(sp => new ReadingDataElementValidator(() =>
                _reads["GetDataBytes"].Read(sp, fixture.Validated)
            ));
        }
        await using WrappedServiceProvider provider = fixture.Build();

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await GetValidationService(provider)
                .ValidateInstanceAtTask(
                    await fixture.CreateAccessor(provider, fixture.Validated),
                    TaskId,
                    null,
                    null,
                    null
                )
        );

        Assert.Contains("TheReader", exception.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(IValidator), exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Production_ValidatorThatReadsTheInstanceItValidates_WarnsOncePerValidatorAndCountsEveryRead()
    {
        var fixture = new Fixture(Environments.Production);
        fixture.AddValidator(
            "First",
            async (sp, _) =>
            {
                await _reads["GetDataBytes"].Read(sp, fixture.Validated);
                await _reads["GetInstance"].Read(sp, fixture.Validated);
            }
        );
        fixture.AddValidator("Second", (sp, _) => _reads["GetDataBytes"].Read(sp, fixture.Validated));
        await using WrappedServiceProvider provider = fixture.Build();

        for (int run = 0; run < 2; run++)
        {
            List<ValidationIssueWithSource> issues = await GetValidationService(provider)
                .ValidateInstanceAtTask(
                    await fixture.CreateAccessor(provider, fixture.Validated),
                    TaskId,
                    null,
                    null,
                    null
                );
            Assert.Empty(issues);
        }

        Assert.Equal(6, fixture.Services.Storage.RequestsResponses.Count(r => r.RequestMethod == HttpMethod.Get));
        double counted = provider
            .GetRequiredService<TelemetrySink>()
            .CapturedMetrics.Single(metric => metric.Key.Name == Telemetry.Validation.MetricNameValidatorStorageReads)
            .Value.Sum(measurement => measurement.Value);
        Assert.Equal(6, counted);
        string?[] warnedValidators = provider
            .Logs.Where(log =>
                log.LogLevel == LogLevel.Warning && log.CategoryName == typeof(ValidatorStorageReadCheck).FullName
            )
            .Select(log => log.Attributes?.Single(attribute => attribute.Key == "ValidatorSource").Value as string)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(new string?[] { "First", "Second" }, warnedValidators);
    }

    [Fact]
    public async Task Development_ReadsThroughTheAccessor_AreNotChecked()
    {
        var fixture = new Fixture(Environments.Development);
        fixture.AddValidator(
            "TheValidator",
            async (_, accessor) =>
            {
                ReadOnlyMemory<byte> data = await accessor.GetBinaryData(accessor.Instance.Data[0]);
                Assert.Equal("content"u8.ToArray(), data.ToArray());
            }
        );
        await using WrappedServiceProvider provider = fixture.Build();

        await GetValidationService(provider)
            .ValidateInstanceAtTask(
                await fixture.CreateAccessor(provider, fixture.Validated),
                TaskId,
                null,
                null,
                null
            );

        // The accessor read the element from Storage through the data client during the run.
        Assert.Single(
            fixture.Services.Storage.RequestsResponses,
            r =>
                r.RequestMethod == HttpMethod.Get
                && r.RequestUrl?.AbsolutePath.EndsWith($"/data/{fixture.Validated.DataGuid}", StringComparison.Ordinal)
                    == true
        );
    }

    [Fact]
    public async Task Development_ValidatorThatReadsAnotherInstance_IsNotChecked()
    {
        var fixture = new Fixture(Environments.Development);
        fixture.AddValidator(
            "TheValidator",
            async (sp, _) =>
            {
                await _reads["GetBinaryData"].Read(sp, fixture.Other);
                await _reads["GetDataBytes"].Read(sp, fixture.Other);
                await _reads["GetInstance"].Read(sp, fixture.Other);
            }
        );
        await using WrappedServiceProvider provider = fixture.Build();

        await GetValidationService(provider)
            .ValidateInstanceAtTask(
                await fixture.CreateAccessor(provider, fixture.Validated),
                TaskId,
                null,
                null,
                null
            );

        Assert.Equal(3, fixture.Services.Storage.RequestsResponses.Count);
    }

    [Fact]
    public async Task Development_ReadsOutsideAValidationRun_AreNotChecked()
    {
        var fixture = new Fixture(Environments.Development);
        fixture.AddValidator("TheValidator", (_, accessor) => accessor.GetBinaryData(accessor.Instance.Data[0]));
        await using WrappedServiceProvider provider = fixture.Build();

        await _reads["GetDataBytes"].Read(provider, fixture.Validated);
        await GetValidationService(provider)
            .ValidateInstanceAtTask(
                await fixture.CreateAccessor(provider, fixture.Validated),
                TaskId,
                null,
                null,
                null
            );
        await _reads["GetDataBytes"].Read(provider, fixture.Validated);
        await _reads["GetInstance"].Read(provider, fixture.Validated);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Development_WorkAValidatorLeftRunning_IsNotCheckedOnceItsRunEnds(bool validatorThrows)
    {
        var fixture = new Fixture(Environments.Development);
        ExecutionContext? validatorContext = null;
        fixture.AddValidator(
            "TheValidator",
            async (sp, _) =>
            {
                validatorContext = ExecutionContext.Capture();
                Assert.NotNull(validatorContext);
                // While the run is on, the captured context carries it.
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    RunIn(validatorContext, () => _reads["GetDataBytes"].Read(sp, fixture.Validated))
                );
                if (validatorThrows)
                {
                    throw new FormatException("The validator failed.");
                }
            }
        );
        await using WrappedServiceProvider provider = fixture.Build();
        IInstanceDataAccessor accessor = await fixture.CreateAccessor(provider, fixture.Validated);

        if (validatorThrows)
        {
            await Assert.ThrowsAsync<FormatException>(() =>
                GetValidationService(provider).ValidateInstanceAtTask(accessor, TaskId, null, null, null)
            );
        }
        else
        {
            await GetValidationService(provider).ValidateInstanceAtTask(accessor, TaskId, null, null, null);
        }

        Assert.NotNull(validatorContext);
        await RunIn(validatorContext, () => _reads["GetDataBytes"].Read(provider, fixture.Validated));
    }

    [Fact]
    public async Task Development_ConcurrentRunsForDifferentInstances_CheckOnlyTheirOwnInstance()
    {
        var fixture = new Fixture(Environments.Development);
        int entered = 0;
        TaskCompletionSource bothEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ConcurrentDictionary<string, Exception?> ownReads = new();
        fixture.AddValidator(
            "TheValidator",
            async (sp, accessor) =>
            {
                bool validatesFirst = accessor.Instance.Id == fixture.Validated.Instance.Id;
                StoredInstance own = validatesFirst ? fixture.Validated : fixture.Other;
                StoredInstance other = validatesFirst ? fixture.Other : fixture.Validated;
                if (Interlocked.Increment(ref entered) == 2)
                {
                    bothEntered.SetResult();
                }
                await bothEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));

                await _reads["GetDataBytes"].Read(sp, other);
                ownReads[own.Instance.Id] = await Record.ExceptionAsync(() => _reads["GetDataBytes"].Read(sp, own));
            }
        );
        await using WrappedServiceProvider provider = fixture.Build();
        IInstanceDataAccessor first = await fixture.CreateAccessor(provider, fixture.Validated);
        IInstanceDataAccessor second = await fixture.CreateAccessor(provider, fixture.Other);

        await Task.WhenAll(
            GetValidationService(provider).ValidateInstanceAtTask(first, TaskId, null, null, null),
            GetValidationService(provider).ValidateInstanceAtTask(second, TaskId, null, null, null)
        );

        Assert.IsType<InvalidOperationException>(ownReads[fixture.Validated.Instance.Id]);
        Assert.IsType<InvalidOperationException>(ownReads[fixture.Other.Instance.Id]);
    }

    private static IDataClient DataClient(IServiceProvider sp) => sp.GetRequiredService<IDataClient>();

    private static IInstanceClient InstanceClient(IServiceProvider sp) => sp.GetRequiredService<IInstanceClient>();

    private static IValidationService GetValidationService(IServiceProvider sp) =>
        sp.GetRequiredService<IValidationService>();

    private static Task RunIn(ExecutionContext context, Func<Task> action)
    {
        Task task = Task.CompletedTask;
        ExecutionContext.Run(context, _ => task = action(), null);
        return task;
    }

    private sealed record StoredInstance(Instance Instance, Guid InstanceGuid, Guid DataGuid);

    private sealed class ReadingValidator(string source, Func<IInstanceDataAccessor, Task> validate) : IValidator
    {
        public string TaskId => "*";

        public string ValidationSource => source;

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
            await validate(dataAccessor);
            return [];
        }
    }

    private sealed class ReadingTaskValidator(Func<Task> read) : ITaskValidator
    {
        public string TaskId => "*";

        public string ValidationSource => "TheReader";

        public async Task<List<ValidationIssue>> ValidateTask(Instance instance, string taskId, string? language)
        {
            await read();
            return [];
        }
    }

    private sealed class ReadingDataElementValidator(Func<Task> read) : IDataElementValidator
    {
        public string DataType => DataTypeId;

        public string ValidationSource => "TheReader";

        public async Task<List<ValidationIssue>> ValidateDataElement(
            Instance instance,
            DataElement dataElement,
            DataType dataType,
            string? language
        )
        {
            await read();
            return [];
        }
    }

    private sealed class Fixture
    {
        public MockedServiceCollection Services { get; } = new();

        public StoredInstance Validated { get; }

        public StoredInstance Other { get; }

        public Fixture(string environmentName)
        {
            Services.AddDataType(
                new DataType
                {
                    Id = DataTypeId,
                    AllowedContentTypes = ["application/octet-stream"],
                    TaskIds = [TaskId],
                }
            );
            Services.Mock<IHostEnvironment>().SetupGet(h => h.EnvironmentName).Returns(environmentName);
            Services.Mock<IDataElementAccessChecker>();
            Services.Services.AddTelemetrySink();
            Validated = AddInstance();
            Other = AddInstance();
        }

        public void AddValidator(string source, Func<IServiceProvider, IInstanceDataAccessor, Task> validate) =>
            Services.Services.AddSingleton<IValidator>(sp => new ReadingValidator(
                source,
                accessor => validate(sp, accessor)
            ));

        public WrappedServiceProvider Build() => Services.BuildServiceProvider();

        public async Task<IInstanceDataAccessor> CreateAccessor(IServiceProvider sp, StoredInstance stored)
        {
            Instance copy =
                JsonSerializer.Deserialize<Instance>(JsonSerializer.SerializeToUtf8Bytes(stored.Instance))
                ?? throw new InvalidOperationException("The instance did not copy.");
            return await sp.GetRequiredService<InstanceDataUnitOfWorkInitializer>()
                .Init(copy, StorageVersionMetadata.Empty, TaskId, language: null);
        }

        private StoredInstance AddInstance()
        {
            Guid instanceGuid = Guid.NewGuid();
            Guid dataGuid = Guid.NewGuid();
            Instance instance = new()
            {
                Id = $"{PartyId}/{instanceGuid}",
                AppId = $"{MockedServiceCollection.Org}/{MockedServiceCollection.App}",
                InstanceOwner = new InstanceOwner { PartyId = PartyId.ToString() },
                Data =
                [
                    new DataElement
                    {
                        Id = dataGuid.ToString(),
                        InstanceGuid = instanceGuid.ToString(),
                        DataType = DataTypeId,
                        ContentType = "application/octet-stream",
                    },
                ],
                Process = new ProcessState { CurrentTask = new ProcessElementInfo { ElementId = TaskId } },
            };
            Services.Storage.AddInstance(instance);
            Services.Storage.AddDataRaw(dataGuid, "content"u8.ToArray());
            return new StoredInstance(instance, instanceGuid, dataGuid);
        }
    }
}
