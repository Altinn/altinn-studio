using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Notifications;
using Altinn.App.Core.Features.Notifications.SecretProvider;
using Altinn.App.Core.Internal.AltinnCdn;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Profile;
using Altinn.App.Core.Internal.Registers;
using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Internal.WorkflowEngine.Models;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Notifications.Future;
using Altinn.Platform.Register.Models;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace Altinn.App.Core.Tests.Internal.WorkflowEngine.Commands;

/// <summary>
/// The send step hands the delivery check what to follow up. If it stopped recording the shipment, the check would
/// find nothing and succeed without reading anything, so this is pinned here rather than left to the check's tests.
/// </summary>
public class NotifyInstanceOwnerOnInstantiationTests
{
    private static readonly Guid _instanceGuid = Guid.Parse("4b8f3c1e-2d7a-4f6b-9e1c-5a3d2b7f8e90");
    private static readonly Guid _shipmentId = Guid.Parse("0f7a2d4e-3b1c-4c8e-9a5d-6e2f1b3c4d5e");
    private static readonly DateTime _requestedSendTime = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);

    private readonly Mock<INotificationOrderClient> _orderClient = new();
    private readonly Mock<IAltinnPartyClient> _partyClient = new();

    public NotifyInstanceOwnerOnInstantiationTests()
    {
        _partyClient
            .Setup(x => x.GetParty(1337, It.IsAny<StorageAuthenticationMethod?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Party { PartyId = 1337, Name = "Test AS" });
        _orderClient
            .Setup(x => x.Order(It.IsAny<NotificationOrderRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new NotificationOrderResponse
                {
                    OrderChainId = Guid.NewGuid(),
                    Notification = new NotificationOrderShipment { ShipmentId = _shipmentId },
                }
            );
    }

    private NotificationService BuiltInNotificationService()
    {
        var tokenGenerator = new Mock<INotificationConditionTokenGenerator>();
        tokenGenerator
            .Setup(x => x.GenerateToken(It.IsAny<Guid>(), It.IsAny<Telemetry?>(), It.IsAny<CancellationToken>()))
            .Returns("condition-token");

        return new NotificationService(
            _orderClient.Object,
            tokenGenerator.Object,
            Mock.Of<IProfileClient>(),
            Mock.Of<IAltinnCdnClient>(),
            Mock.Of<IAppMetadata>(),
            _partyClient.Object,
            Options.Create(new GeneralSettings()),
            NullLogger<NotificationService>.Instance
        );
    }

    private static WorkflowEngineCommandContext CreateContext(WorkflowCallbackStateCarry carry)
    {
        var mutator = new Mock<IInstanceDataMutator>();
        mutator
            .Setup(x => x.Instance)
            .Returns(
                new Instance
                {
                    Id = $"1337/{_instanceGuid}",
                    AppId = "ttd/test-app",
                    Org = "ttd",
                    InstanceOwner = new InstanceOwner { PartyId = "1337", OrganisationNumber = "310000000" },
                }
            );

        return new WorkflowEngineCommandContext
        {
            StateCarry = carry,
            AppId = new AppIdentifier("ttd", "test-app"),
            InstanceId = new InstanceIdentifier(1337, _instanceGuid),
            InstanceDataMutator = mutator.Object,
            CancellationToken = CancellationToken.None,
            Actor = new Actor { UserId = 1337 },
            Payload = new AppCallbackPayload
            {
                CommandKey = NotifyInstanceOwnerOnInstantiation.Key,
                State = "{}",
                WorkflowId = Guid.NewGuid(),
                StepId = Guid.NewGuid(),
                ExecutionReferenceTime = DateTimeOffset.UtcNow,
            },
        };
    }

    private static NotifyInstanceOwnerOnInstantiationPayload Payload() =>
        new(
            new InstantiationNotification
            {
                NotificationChannel = NotificationChannel.Email,
                RequestedSendTime = _requestedSendTime,
            }
        );

    [Fact]
    public async Task Execute_WithTheBuiltInService_RecordsTheShipmentForTheDeliveryCheck()
    {
        var command = new NotifyInstanceOwnerOnInstantiation(BuiltInNotificationService(), _partyClient.Object);
        var carry = new WorkflowCallbackStateCarry();

        var result = await command.Execute(CreateContext(carry), Payload());

        Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        CarriedNotificationShipment? shipment = carry.NotificationShipment;
        Assert.NotNull(shipment);
        Assert.Equal(_shipmentId, shipment.ShipmentId);
        Assert.Equal(new DateTimeOffset(_requestedSendTime), shipment.RequestedSendTime);
    }

    [Fact]
    public async Task Execute_WithAReplacedService_SendsThroughItAndRecordsNothing()
    {
        var replaced = new Mock<INotificationService>();
        var command = new NotifyInstanceOwnerOnInstantiation(replaced.Object, _partyClient.Object);
        var carry = new WorkflowCallbackStateCarry();

        var result = await command.Execute(CreateContext(carry), Payload());

        Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        replaced.Verify(
            x =>
                x.NotifyInstanceOwnerOnInstantiation(
                    It.IsAny<Instance>(),
                    It.IsAny<Party>(),
                    It.IsAny<InstantiationNotification>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        Assert.Null(carry.NotificationShipment);
        _orderClient.VerifyNoOtherCalls();
    }
}
