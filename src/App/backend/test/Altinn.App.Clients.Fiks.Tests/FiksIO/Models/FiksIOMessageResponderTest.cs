using Altinn.App.Clients.Fiks.FiksIO.Models;
using KS.Fiks.IO.Client.Amqp;
using KS.Fiks.IO.Client.Send;
using KS.Fiks.IO.Crypto.Models;
using Moq;

namespace Altinn.App.Clients.Fiks.Tests.FiksIO.Models;

public class FiksIOMessageResponderTest
{
    /// <summary>
    /// The Fiks IO client's acknowledge manager takes one action per AMQP answer; the third is the requeue that
    /// counts toward the delivery limit (basic.reject with requeue).
    /// </summary>
    [Theory]
    [InlineData(nameof(FiksIOMessageResponder.Ack), "ack")]
    [InlineData(nameof(FiksIOMessageResponder.Nack), "nack")]
    [InlineData(nameof(FiksIOMessageResponder.RejectWithRequeue), "reject-with-requeue")]
    public async Task EachAnswer_ReachesTheMatchingActionOfTheFiksIOClient(string answer, string expectedAction)
    {
        var actions = new List<string>();
        var acknowledgeManager = new AmqpAcknowledgeManager(
            () => Record("ack"),
            () => Record("nack"),
            () => Record("reject-with-requeue")
        );
        var responder = new FiksIOMessageResponder(new SvarSender(Mock.Of<ISendHandler>(), null!, acknowledgeManager));

        await (
            answer switch
            {
                nameof(FiksIOMessageResponder.Ack) => responder.Ack(),
                nameof(FiksIOMessageResponder.Nack) => responder.Nack(),
                _ => responder.RejectWithRequeue(),
            }
        );

        Assert.Equal([expectedAction], actions);

        Task Record(string action)
        {
            actions.Add(action);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task AFailedAcknowledgement_CannotBeFollowedByARejectionOnACopy()
    {
        var sender = new Mock<ISvarSender>();
        sender.Setup(x => x.AckAsync()).ThrowsAsync(new IOException());
        var responder = new FiksIOMessageResponder(sender.Object);
        var copy = responder with { };

        await Assert.ThrowsAsync<IOException>(responder.Ack);
        await Assert.ThrowsAsync<InvalidOperationException>(copy.RejectWithRequeue);

        sender.Verify(x => x.RejectWithRequeueAsync(), Times.Never);
    }

    [Fact]
    public async Task Respond_IsMappedToSvar()
    {
        var svarSenderMock = new Mock<ISvarSender>();
        var responder = new FiksIOMessageResponder(svarSenderMock.Object);

        await responder.Respond(string.Empty, [], Guid.Empty, CancellationToken.None);
        await responder.Respond(string.Empty, Guid.Empty, CancellationToken.None);

        svarSenderMock.Verify(
            s =>
                s.Svar(
                    It.IsAny<string>(),
                    It.IsAny<IList<IPayload>>(),
                    It.IsAny<Guid?>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        svarSenderMock.Verify(
            s => s.Svar(It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()),
            Times.Once
        );
    }
}
