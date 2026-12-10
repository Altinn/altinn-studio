using System.Net;
using System.Text.Json;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Notifications;
using Altinn.App.Core.Features.Notifications.Future;
using Altinn.App.Core.Features.Notifications.SecretProvider;
using Altinn.App.Core.Internal.AltinnCdn;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Profile;
using Altinn.App.Core.Internal.Registers;
using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Internal.WorkflowEngine.Models;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using static Altinn.App.Core.Internal.WorkflowEngine.Commands.AwaitNotificationDelivery;

namespace Altinn.App.Core.Tests.Internal.WorkflowEngine.Commands;

public class AwaitNotificationDeliveryTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 2, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid _shipmentId = Guid.Parse("0f7a2d4e-3b1c-4c8e-9a5d-6e2f1b3c4d5e");

    private readonly Mock<INotificationShipmentClient> _shipmentClient = new();
    private readonly Mock<ILogger<AwaitNotificationDelivery>> _logger = new();
    private readonly FakeTimeProvider _time = new(_now);

    private AwaitNotificationDelivery CreateCommand(INotificationService? notificationService = null) =>
        new(_shipmentClient.Object, notificationService ?? BuiltInNotificationService(), _logger.Object, _time);

    private static NotificationService BuiltInNotificationService() =>
        new(
            Mock.Of<INotificationOrderClient>(),
            Mock.Of<INotificationConditionTokenGenerator>(),
            Mock.Of<IProfileClient>(),
            Mock.Of<IAltinnCdnClient>(),
            Mock.Of<IAppMetadata>(),
            Mock.Of<IAltinnPartyClient>(),
            Options.Create(new GeneralSettings()),
            NullLogger<NotificationService>.Instance
        );

    private void VerifyLogged(LogLevel level, Times times) =>
        _logger.Verify(
            x =>
                x.Log(
                    level,
                    It.IsAny<EventId>(),
                    It.IsAny<It.IsAnyType>(),
                    It.IsAny<Exception?>(),
                    It.IsAny<Func<It.IsAnyType, Exception?, string>>()
                ),
            times
        );

    private void ReadingTheShipmentThrows(Exception exception) =>
        _shipmentClient.Setup(x => x.GetShipment(_shipmentId, It.IsAny<CancellationToken>())).ThrowsAsync(exception);

    private static WorkflowEngineCommandContext CreateContext(
        DateTimeOffset? requestedSendTime,
        int deferCount = 0,
        bool isFinalWaitCheck = false,
        CancellationToken cancellationToken = default,
        DateTimeOffset? executionDeadline = null
    )
    {
        var mutator = new Mock<IInstanceDataMutator>();
        mutator.Setup(x => x.Instance).Returns(new Instance { Id = "1337/" + Guid.NewGuid() });

        var carry = new WorkflowCallbackStateCarry();
        if (requestedSendTime is { } sendTime)
        {
            carry.RecordNotificationShipment(_shipmentId, sendTime);
        }

        return new WorkflowEngineCommandContext
        {
            StateCarry = carry,
            AppId = new AppIdentifier("ttd", "test-app"),
            InstanceId = new InstanceIdentifier(1337, Guid.NewGuid()),
            InstanceDataMutator = mutator.Object,
            CancellationToken = cancellationToken,
            Actor = new Actor { UserId = 1337 },
            Payload = new AppCallbackPayload
            {
                CommandKey = Key,
                State = "{}",
                WorkflowId = Guid.Empty,
                StepId = Guid.NewGuid(),
                ExecutionReferenceTime = _now,
                DeferCount = deferCount,
                IsFinalWaitCheck = isFinalWaitCheck,
                ExecutionDeadline = executionDeadline,
            },
        };
    }

    /// <summary>
    /// Answers at once, like a real client, unless the read was cancelled before it started.
    /// </summary>
    private void ShipmentIs(string status, params (string Type, string Status)[] recipients) =>
        _shipmentClient
            .Setup(x => x.GetShipment(_shipmentId, It.IsAny<CancellationToken>()))
            .Returns<Guid, CancellationToken>(
                (_, cancellationToken) =>
                    cancellationToken.IsCancellationRequested
                        ? Task.FromCanceled<NotificationShipmentStatus>(cancellationToken)
                        : Task.FromResult(Shipment(status, recipients))
            );

    private static NotificationShipmentStatus Shipment(
        string status,
        params (string Type, string Status)[] recipients
    ) =>
        new()
        {
            ShipmentId = _shipmentId,
            Status = status,
            Recipients = recipients
                .Select(r => new NotificationShipmentRecipient
                {
                    Type = r.Type,
                    Destination = "kept-out-of-messages@example.no",
                    Status = r.Status,
                })
                .ToList(),
        };

    [Fact]
    public async Task Execute_WithoutRecordedShipmentFromAReplacedService_SucceedsQuietly()
    {
        var result = await CreateCommand(Mock.Of<INotificationService>())
            .Execute(CreateContext(requestedSendTime: null));

        Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        _shipmentClient.VerifyNoOtherCalls();
        VerifyLogged(LogLevel.Warning, Times.Never());
    }

    [Fact]
    public async Task Execute_WithoutRecordedShipmentFromTheBuiltInService_SucceedsWithAWarning()
    {
        var result = await CreateCommand().Execute(CreateContext(requestedSendTime: null));

        Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        _shipmentClient.VerifyNoOtherCalls();
        VerifyLogged(LogLevel.Warning, Times.Once());
    }

    [Fact]
    public async Task Execute_BeforeTheSendTime_DefersUntilItWithoutReadingTheShipment()
    {
        var result = await CreateCommand().Execute(CreateContext(_now.AddMinutes(5)));

        var deferred = Assert.IsType<DeferredWorkflowEngineCommandResult>(result);
        Assert.Equal(TimeSpan.FromMinutes(6), deferred.Delay);
        _shipmentClient.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Execute_SendTimeTooFarAhead_SucceedsWithoutChecking()
    {
        var result = await CreateCommand().Execute(CreateContext(_now + MaxWaitForSendTime + TimeSpan.FromMinutes(1)));

        Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        _shipmentClient.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Execute_Delivered_Succeeds()
    {
        ShipmentIs("Order_Completed", ("Email", "Email_Delivered"));

        var result = await CreateCommand().Execute(CreateContext(_now.AddMinutes(-5)));

        Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
    }

    [Fact]
    public async Task Execute_NotFinal_DefersWithTheStatusAsReason()
    {
        ShipmentIs("Order_Processing", ("SMS", "SMS_Accepted"));

        var result = await CreateCommand().Execute(CreateContext(_now.AddMinutes(-5)));

        var deferred = Assert.IsType<DeferredWorkflowEngineCommandResult>(result);
        Assert.Contains("SMS: SMS_Accepted", deferred.Reason);
    }

    [Fact]
    public async Task Execute_NotFinalOnTheFinalCheck_FailsPermanentlyNamingTheLastStatus()
    {
        ShipmentIs("Order_Processing", ("SMS", "SMS_Accepted"));

        var result = await CreateCommand()
            .Execute(CreateContext(_now.AddDays(-3), deferCount: 30, isFinalWaitCheck: true));

        var failed = Assert.IsType<FailedWorkflowEngineCommandResult>(result);
        Assert.True(failed.NonRetryable);
        Assert.Contains("SMS: SMS_Accepted", failed.ErrorMessage);
        Assert.Contains(_shipmentId.ToString(), failed.ErrorMessage);
    }

    [Fact]
    public async Task Execute_Failed_FailsPermanentlyWithEachChannelButNoDestination()
    {
        ShipmentIs("Order_Completed", ("Email", "Email_Failed_Bounced"), ("SMS", "SMS_Failed_InvalidRecipient"));

        var result = await CreateCommand().Execute(CreateContext(_now.AddMinutes(-5)));

        var failed = Assert.IsType<FailedWorkflowEngineCommandResult>(result);
        Assert.True(failed.NonRetryable);
        Assert.Equal(
            $"Notification not delivered. Email: Email_Failed_Bounced. SMS: SMS_Failed_InvalidRecipient. Shipment: {_shipmentId}.",
            failed.ErrorMessage
        );
        Assert.DoesNotContain("@", failed.ErrorMessage);
    }

    public static TheoryData<Exception> TransientReadFailures =>
        new()
        {
            new HttpRequestException("No connection"),
            new HttpRequestException("Server error", null, HttpStatusCode.ServiceUnavailable),
            new HttpRequestException("Too many requests", null, HttpStatusCode.TooManyRequests),
            new TaskCanceledException("The HTTP client timed out"),
            new JsonException("An answer that is not a shipment"),
        };

    [Theory]
    [MemberData(nameof(TransientReadFailures))]
    public async Task Execute_ReadingTheShipmentFailsForNow_DefersWithinTheWaitBudget(Exception exception)
    {
        ReadingTheShipmentThrows(exception);

        var result = await CreateCommand().Execute(CreateContext(_now.AddMinutes(-5)));

        Assert.IsType<DeferredWorkflowEngineCommandResult>(result);
    }

    [Fact]
    public async Task Execute_ReadingTheShipmentFailsOnTheFinalCheck_FailsPermanentlyAsUnknown()
    {
        ReadingTheShipmentThrows(new HttpRequestException("Server error", null, HttpStatusCode.BadGateway));

        var result = await CreateCommand()
            .Execute(CreateContext(_now.AddDays(-3), deferCount: 30, isFinalWaitCheck: true));

        var failed = Assert.IsType<FailedWorkflowEngineCommandResult>(result);
        Assert.True(failed.NonRetryable);
        Assert.Contains("could not be read", failed.ErrorMessage);
        Assert.Contains(_shipmentId.ToString(), failed.ErrorMessage);
    }

    [Fact]
    public async Task Execute_ReadingTheShipmentIsRefusedOnTheFinalCheck_FailsPermanentlyAsUnknown()
    {
        ReadingTheShipmentThrows(new HttpRequestException("Not found", null, HttpStatusCode.NotFound));

        var result = await CreateCommand()
            .Execute(CreateContext(_now.AddDays(-3), deferCount: 30, isFinalWaitCheck: true));

        var failed = Assert.IsType<FailedWorkflowEngineCommandResult>(result);
        Assert.True(failed.NonRetryable);
        Assert.Contains("could not be read", failed.ErrorMessage);
    }

    [Fact]
    public async Task Execute_ReadingTheShipmentIsRefused_FailsPermanentlyAtOnce()
    {
        ReadingTheShipmentThrows(new HttpRequestException("Not found", null, HttpStatusCode.NotFound));

        var result = await CreateCommand().Execute(CreateContext(_now.AddMinutes(-5)));

        var failed = Assert.IsType<FailedWorkflowEngineCommandResult>(result);
        Assert.True(failed.NonRetryable);
        Assert.Contains("404", failed.ErrorMessage);
        Assert.Contains(_shipmentId.ToString(), failed.ErrorMessage);
    }

    private void ReadingTheShipmentHangs() =>
        _shipmentClient
            .Setup(x => x.GetShipment(_shipmentId, It.IsAny<CancellationToken>()))
            .Returns<Guid, CancellationToken>(
                async (_, cancellationToken) =>
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                    throw new InvalidOperationException("Unreachable");
                }
            );

    [Fact]
    public async Task Execute_ReadThatHangs_GivesUpInTimeToDefer()
    {
        ReadingTheShipmentHangs();

        Task<WorkflowEngineCommandResult> execution = CreateCommand().Execute(CreateContext(_now.AddMinutes(-5)));
        _time.Advance(ReadTimeout);

        Assert.IsType<DeferredWorkflowEngineCommandResult>(await execution);
    }

    [Fact]
    public async Task Execute_ReadThatHangsNearTheExecutionDeadline_GivesUpBeforeIt()
    {
        ReadingTheShipmentHangs();
        TimeSpan untilDeadline = TimeSpan.FromSeconds(10);

        Task<WorkflowEngineCommandResult> execution = CreateCommand()
            .Execute(CreateContext(_now.AddMinutes(-5), executionDeadline: _now + untilDeadline));
        _time.Advance(untilDeadline - untilDeadline / 4);

        Assert.IsType<DeferredWorkflowEngineCommandResult>(await execution);
    }

    [Fact]
    public async Task Execute_ExecutionDeadlineShorterThanTheAnswerMargin_StillReads()
    {
        ShipmentIs("Order_Completed", ("Email", "Email_Delivered"));

        var result = await CreateCommand()
            .Execute(
                CreateContext(
                    _now.AddDays(-3),
                    isFinalWaitCheck: true,
                    executionDeadline: _now + TimeSpan.FromSeconds(3)
                )
            );

        Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
    }

    [Fact]
    public async Task Execute_ExecutionDeadlinePassed_DefersWithoutWaiting()
    {
        ReadingTheShipmentHangs();

        var result = await CreateCommand()
            .Execute(CreateContext(_now.AddMinutes(-5), executionDeadline: _now.AddSeconds(-1)));

        Assert.IsType<DeferredWorkflowEngineCommandResult>(result);
    }

    [Fact]
    public async Task Execute_CallbackCancelledWhileReading_LetsTheCancellationThrough()
    {
        using var callback = new CancellationTokenSource();
        callback.Cancel();
        ReadingTheShipmentThrows(new TaskCanceledException("The callback was cancelled"));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateCommand().Execute(CreateContext(_now.AddMinutes(-5), cancellationToken: callback.Token))
        );
    }

    [Fact]
    public async Task Execute_DeliveredAfterTheOtherChannelBounced_SucceedsWithAWarning()
    {
        ShipmentIs("Order_Completed", ("Email", "Email_Failed_Bounced"), ("SMS", "SMS_Delivered"));

        var result = await CreateCommand().Execute(CreateContext(_now.AddMinutes(-5)));

        Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        VerifyLogged(LogLevel.Warning, Times.Once());
    }

    [Fact]
    public async Task Execute_DroppedAfterTheOtherChannelBounced_SucceedsWithAWarning()
    {
        ShipmentIs("Order_Completed", ("Email", "Email_Failed_Bounced"), ("SMS", "SMS_SendConditionNotMet"));

        var result = await CreateCommand().Execute(CreateContext(_now.AddMinutes(-5)));

        Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        VerifyLogged(LogLevel.Warning, Times.Once());
    }

    [Theory]
    [InlineData("Order_Cancelled", null, nameof(DeliveryOutcome.NotSent))]
    [InlineData("Order_SendConditionNotMet", null, nameof(DeliveryOutcome.NotSent))]
    [InlineData("Order_Registered", null, nameof(DeliveryOutcome.Pending))]
    [InlineData("Order_Failed", null, nameof(DeliveryOutcome.Failed))]
    [InlineData("Order_Processing", "Email_Succeeded", nameof(DeliveryOutcome.Pending))]
    [InlineData("Order_Completed", "SMS_Delivered", nameof(DeliveryOutcome.Delivered))]
    [InlineData("Order_Completed", "Email_Failed_RecipientReserved", nameof(DeliveryOutcome.RecipientUnreachable))]
    [InlineData("Order_Completed", "SMS_Failed_RecipientNotIdentified", nameof(DeliveryOutcome.RecipientUnreachable))]
    [InlineData("Order_Completed", "Email_Failed_Quarantined", nameof(DeliveryOutcome.Failed))]
    [InlineData("Order_Completed", "Email_SendConditionNotMet", nameof(DeliveryOutcome.NotSent))]
    [InlineData("Order_Completed", "SMS_SendConditionNotMet", nameof(DeliveryOutcome.NotSent))]
    [InlineData("Order_Completed", "Email_Failed_TransientError", nameof(DeliveryOutcome.Failed))]
    [InlineData("Order_Processing", "Email_New", nameof(DeliveryOutcome.Pending))]
    public void Assess_OneRecipient(string orderStatus, string? recipientStatus, string expected)
    {
        var status = recipientStatus is null
            ? Shipment(orderStatus)
            : Shipment(orderStatus, ("Recipient", recipientStatus));

        Assert.Equal(expected, Assess(status).ToString());
    }

    [Fact]
    public void Assess_DeliveredOnOneChannel_IsDeliveredEvenWhenTheOtherFailed()
    {
        var status = Shipment("Order_Completed", ("Email", "Email_Failed_Bounced"), ("SMS", "SMS_Delivered"));

        Assert.Equal(DeliveryOutcome.Delivered, Assess(status));
    }

    [Fact]
    public void Assess_OneChannelDroppedForItsSendCondition_IsNotSentEvenWhenTheOtherFailed()
    {
        var status = Shipment("Order_Completed", ("Email", "Email_Failed_Bounced"), ("SMS", "SMS_SendConditionNotMet"));

        Assert.Equal(DeliveryOutcome.NotSent, Assess(status));
    }

    [Fact]
    public void Assess_OneChannelStillPending_IsPending()
    {
        var status = Shipment("Order_Processing", ("Email", "Email_Failed_Bounced"), ("SMS", "SMS_Sending"));

        Assert.Equal(DeliveryOutcome.Pending, Assess(status));
    }
}
