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
    /// Indicates whether the client is healthy or not.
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
    /// </summary>
    /// <param name="listener">The event handler to register.</param>
    Task OnMessageReceived(Func<FiksIOReceivedMessage, Task> listener);

    /// <summary>
    /// Stops new calls, waits for the current listener call to finish and returns any unsettled delivery to Fiks IO.
    /// This method must not throw.
    /// Sending remains available. Call <see cref="OnMessageReceived"/> to subscribe again.
    /// </summary>
    Task PauseSubscription();

    /// <summary>
    /// Sends a Fiks IO message.
    /// </summary>
    /// <param name="request">The message request.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    Task<FiksIOMessageResponse> SendMessage(
        FiksIOMessageRequest request,
        CancellationToken cancellationToken = default
    );
}
