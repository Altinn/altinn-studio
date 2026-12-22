using Altinn.App.Clients.Fiks.FiksIO.Models;

namespace Altinn.App.Clients.Fiks.FiksIO;

/// <summary>
/// Contains logic for interacting with Fiks IO to send and receive messages.
/// </summary>
public interface IFiksIOClient : IAsyncDisposable
{
    /// <summary>
    /// The non-sensitive settings for the account.
    /// </summary>
    IFiksIOAccountSettings AccountSettings { get; }

    /// <summary>
    /// Indicates whether the AMQP connection is healthy. An HTTP send does not open a connection to RabbitMQ.
    /// </summary>
    Task<bool> IsHealthy();

    /// <summary>
    /// Forces a reconnection to Fiks IO.
    /// </summary>
    Task Reconnect();

    /// <summary>
    /// Registers a listener that must acknowledge or reject each message to receive the next.
    /// If the listener throws first, the default client requeues the message after five seconds.
    /// Each requeue counts toward the delivery limit.
    /// Fiks Arkiv monitors the subscription. Other listeners should periodically check <see cref="IsHealthy"/>
    /// and call <see cref="Reconnect"/> if it returns false. Sending a message does not repair a closed channel.
    /// The default client waits for the listener to finish before changing the connection.
    /// It throws InvalidOperationException if the listener calls Reconnect, OnMessageReceived or DisposeAsync.
    /// </summary>
    /// <param name="listener">The event handler to register.</param>
    Task OnMessageReceived(Func<FiksIOReceivedMessage, Task> listener);

    /// <summary>
    /// The default client sends over HTTP using the current account settings, even inside a listener.
    /// Use the received message's responder to reply from the account that received it.
    /// </summary>
    /// <param name="request">The message request.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    Task<FiksIOMessageResponse> SendMessage(
        FiksIOMessageRequest request,
        CancellationToken cancellationToken = default
    );
}
