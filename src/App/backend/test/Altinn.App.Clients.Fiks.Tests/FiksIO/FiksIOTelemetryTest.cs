using System.Diagnostics;
using Altinn.App.Clients.Fiks.Extensions;
using Altinn.App.Clients.Fiks.FiksIO.Models;
using Altinn.App.Core.Features.Process;
using Altinn.App.Tests.Common;
using KS.Fiks.Arkiv.Models.V1.Meldingstyper;
using KS.Fiks.IO.Client.Amqp;
using KS.Fiks.IO.Client.Models;
using KS.Fiks.IO.Client.Send;
using KS.Fiks.IO.Crypto.Models;
using KS.Fiks.IO.Send.Client.Models;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using ExternalFiksIOConfiguration = KS.Fiks.IO.Client.Configuration.FiksIOConfiguration;

namespace Altinn.App.Clients.Fiks.Tests.FiksIO;

/// <summary>
/// Fiks IO telemetry follows the OpenTelemetry messaging semantic conventions: a send is a CLIENT span, a processed
/// message a CONSUMER span that starts its own trace, and the metrics are the conventions' messaging.* metrics.
/// Dashboards and queries read these names.
/// </summary>
public class FiksIOTelemetryTest
{
    private const string LibraryMeter = "Altinn.App";

    [Fact]
    public async Task SendMessage_IsAClientSpan_AndCountsTheSentMessage()
    {
        var recipient = Guid.NewGuid();
        var sendersReference = Guid.NewGuid();
        var inReplyTo = Guid.NewGuid();
        var messageId = Guid.NewGuid();
        var request = new FiksIOMessageRequest(
            Recipient: recipient,
            MessageType: "test.message.type",
            SendersReference: sendersReference,
            Payload: [],
            InReplyToMessage: inReplyTo,
            CorrelationId: "correlation-id-123"
        );
        var externalClient = ExternalClient(
            Task.FromResult(
                SendtMelding.FromSentMessageApiModel(
                    new SendtMeldingApiModel
                    {
                        MeldingId = messageId,
                        MeldingType = request.MessageType,
                        MottakerKontoId = recipient,
                    }
                )
            )
        );
        await using var fixture = TestFixture.Create(services =>
        {
            services.AddFiksIOClient();
            services.AddTelemetrySink();
        });
        fixture
            .FiksIOClientFactoryMock.Setup(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .ReturnsAsync(externalClient.Object);
        var telemetry = fixture.App.Services.GetRequiredService<TelemetrySink>();

        await fixture.FiksIOClient.SendMessage(request);

        Activity span = Assert.Single(telemetry.CapturedActivities);
        Assert.Equal(ActivityKind.Client, span.Kind);
        Assert.Equal("send", span.DisplayName);
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
        AssertTags(
            span,
            new()
            {
                ["messaging.system.name"] = "fiks_io",
                ["messaging.operation.type"] = "send",
                ["messaging.operation.name"] = "send",
                ["messaging.destination.name"] = recipient.ToString(),
                ["messaging.message.id"] = messageId.ToString(),
                ["messaging.message.conversation_id"] = "correlation-id-123",
                ["altinn.fiks.message.type"] = "test.message.type",
                ["altinn.fiks.message.senders_reference"] = sendersReference.ToString(),
                ["altinn.fiks.message.in_reply_to"] = inReplyTo.ToString(),
            }
        );

        MetricMeasurement sent = Assert.Single(
            telemetry.CapturedMetrics[("messaging.client.sent.messages", LibraryMeter)]
        );
        Assert.Equal(1, sent.Value);
        AssertMetricTags(sent, operationName: "send", errorType: null);
    }

    [Fact]
    public async Task SendMessage_WhenSendFails_MarksTheSpanAndTheCountWithTheErrorType()
    {
        var externalClient = ExternalClient(
            Task.FromException<SendtMelding>(new InvalidOperationException("Test send failure"))
        );
        await using var fixture = TestFixture.Create(services =>
        {
            services.AddFiksIOClient();
            services.AddTelemetrySink();
        });
        fixture
            .FiksIOClientFactoryMock.Setup(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .ReturnsAsync(externalClient.Object);
        var telemetry = fixture.App.Services.GetRequiredService<TelemetrySink>();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.FiksIOClient.SendMessage(
                new FiksIOMessageRequest(Guid.NewGuid(), "test.message.type", Guid.NewGuid(), [])
            )
        );

        Activity span = Assert.Single(telemetry.CapturedActivities);
        Assert.Equal(ActivityKind.Client, span.Kind);
        Assert.Equal(ActivityStatusCode.Error, span.Status);
        Assert.Equal("System.InvalidOperationException", span.GetTagItem("error.type"));
        Assert.Null(span.GetTagItem("messaging.message.id"));

        MetricMeasurement sent = Assert.Single(
            telemetry.CapturedMetrics[("messaging.client.sent.messages", LibraryMeter)]
        );
        AssertMetricTags(sent, operationName: "send", errorType: "System.InvalidOperationException");
    }

    [Fact]
    public async Task ProcessingAReceivedMessage_IsAConsumerSpanThatStartsItsOwnTrace()
    {
        var recipient = Guid.NewGuid();
        var sender = Guid.NewGuid();
        var messageId = Guid.NewGuid();
        var sendersReference = Guid.NewGuid();
        var inReplyTo = Guid.NewGuid();
        var replyAddress = Guid.NewGuid();
        var svarSender = new Mock<ISvarSender>();
        FiksIOReceivedMessage message = ReceivedMessage(
            recipient,
            sender,
            messageId,
            sendersReference,
            inReplyTo,
            replyAddress,
            svarSender
        );
        var forwarder = new Mock<IServiceTaskReplyForwarder>();
        await using var fixture = TestFixture.Create(services =>
        {
            services.AddFiksArkiv();
            services.AddSingleton(forwarder.Object);
            services.AddTelemetrySink();
        });
        var telemetry = fixture.App.Services.GetRequiredService<TelemetrySink>();

        // What is current on the subscription's thread, such as a long-lived span, must not become the parent.
        using (var subscription = new Activity("fiks.subscription").Start())
        {
            await fixture.FiksArkivSubscriber.IncomingMessageListener(message);
            Assert.Same(subscription, Activity.Current);
        }

        Activity span = Assert.Single(telemetry.CapturedActivities);
        Assert.Equal(ActivityKind.Consumer, span.Kind);
        Assert.Equal("process", span.DisplayName);
        Assert.Null(span.Parent);
        Assert.Equal(default, span.ParentSpanId);
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
        AssertTags(
            span,
            new()
            {
                ["messaging.system.name"] = "fiks_io",
                ["messaging.operation.type"] = "process",
                ["messaging.operation.name"] = "process",
                ["messaging.destination.name"] = recipient.ToString(),
                ["messaging.message.id"] = messageId.ToString(),
                ["messaging.message.conversation_id"] = replyAddress.ToString(),
                ["altinn.fiks.message.type"] = FiksArkivMeldingtype.ArkivmeldingOpprettKvittering,
                ["altinn.fiks.message.sender"] = sender.ToString(),
                ["altinn.fiks.message.senders_reference"] = sendersReference.ToString(),
                ["altinn.fiks.message.in_reply_to"] = inReplyTo.ToString(),
            }
        );

        MetricMeasurement consumed = Assert.Single(
            telemetry.CapturedMetrics[("messaging.client.consumed.messages", LibraryMeter)]
        );
        Assert.Equal(1, consumed.Value);
        AssertMetricTags(consumed, operationName: "process", errorType: null);
        MetricMeasurement duration = Assert.Single(
            telemetry.CapturedMetrics[("messaging.process.duration", LibraryMeter)]
        );
        Assert.True(duration.Value >= 0);
        AssertMetricTags(duration, operationName: "process", errorType: null);
        svarSender.Verify(x => x.AckAsync(), Times.Once);
    }

    [Fact]
    public async Task ProcessingAReceivedMessage_ThatNoTaskTakes_HasTheForwardingOutcomeAsErrorType()
    {
        var svarSender = new Mock<ISvarSender>();
        var replyAddress = Guid.NewGuid();
        FiksIOReceivedMessage message = ReceivedMessage(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            null,
            replyAddress,
            svarSender
        );
        var forwarder = new Mock<IServiceTaskReplyForwarder>();
        forwarder
            .Setup(x =>
                x.ForwardReply(
                    It.IsAny<Guid>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(
                new ServiceTaskReplyForwardException(
                    ServiceTaskReplyForwardOutcome.Late,
                    replyAddress,
                    null,
                    "The mailbox is closed"
                )
            );
        await using var fixture = TestFixture.Create(services =>
        {
            services.AddFiksArkiv();
            services.AddSingleton(forwarder.Object);
            services.AddTelemetrySink();
        });
        var telemetry = fixture.App.Services.GetRequiredService<TelemetrySink>();

        await fixture.FiksArkivSubscriber.IncomingMessageListener(message);

        Activity span = Assert.Single(telemetry.CapturedActivities);
        Assert.Equal(ActivityStatusCode.Error, span.Status);
        Assert.Equal("late", span.GetTagItem("error.type"));
        MetricMeasurement consumed = Assert.Single(
            telemetry.CapturedMetrics[("messaging.client.consumed.messages", LibraryMeter)]
        );
        AssertMetricTags(consumed, operationName: "process", errorType: "late");
        svarSender.Verify(x => x.AckAsync(), Times.Once);
    }

    private static void AssertTags(Activity span, Dictionary<string, string> expected)
    {
        foreach ((string key, string value) in expected)
            Assert.Equal(value, span.GetTagItem(key));

        // No altinn.* copy of a convention attribute.
        Assert.DoesNotContain(
            span.TagObjects,
            t => t.Key.StartsWith("altinn.fiks.message.id", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(span.TagObjects, t => t.Key == "altinn.fiks.message.recipient");
        Assert.DoesNotContain(span.TagObjects, t => t.Key == "altinn.fiks.message.correlation_id");
    }

    private static void AssertMetricTags(MetricMeasurement measurement, string operationName, string? errorType)
    {
        var expected = new Dictionary<string, object?>
        {
            ["messaging.system.name"] = "fiks_io",
            ["messaging.operation.name"] = operationName,
        };
        if (errorType is not null)
            expected["error.type"] = errorType;

        Assert.Equal(expected.OrderBy(x => x.Key), measurement.Tags.OrderBy(x => x.Key));
    }

    private static Mock<KS.Fiks.IO.Client.IFiksIOClient> ExternalClient(Task<SendtMelding> sendResult)
    {
        var externalClient = new Mock<KS.Fiks.IO.Client.IFiksIOClient>();
        externalClient.Setup(x => x.IsOpenAsync()).ReturnsAsync(true);
        externalClient
            .Setup(x => x.Send(It.IsAny<MeldingRequest>(), It.IsAny<IList<IPayload>>(), It.IsAny<CancellationToken>()))
            .Returns(sendResult);
        return externalClient;
    }

    private static FiksIOReceivedMessage ReceivedMessage(
        Guid recipient,
        Guid sender,
        Guid messageId,
        Guid? sendersReference,
        Guid? inReplyTo,
        Guid replyAddress,
        Mock<ISvarSender> svarSender
    )
    {
        var melding = new Mock<IMottattMelding>();
        melding.Setup(x => x.MeldingType).Returns(FiksArkivMeldingtype.ArkivmeldingOpprettKvittering);
        melding.Setup(x => x.MeldingId).Returns(messageId);
        melding.Setup(x => x.MottakerKontoId).Returns(recipient);
        melding.Setup(x => x.AvsenderKontoId).Returns(sender);
        melding.Setup(x => x.KlientMeldingId).Returns(sendersReference);
        melding.Setup(x => x.SvarPaMelding).Returns(inReplyTo);
        melding.Setup(x => x.KlientKorrelasjonsId).Returns(replyAddress.ToString().ToUrlSafeBase64());
        melding.Setup(x => x.HasPayload).Returns(false);
        return new FiksIOReceivedMessage(new MottattMeldingArgs(melding.Object, svarSender.Object));
    }
}
