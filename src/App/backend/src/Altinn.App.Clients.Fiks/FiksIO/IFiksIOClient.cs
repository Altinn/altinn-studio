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
    /// The default client returns false until it connects with the current settings.
    /// It also returns false if the connection closes, the broker cancels the consumer, or an acknowledgement
    /// or rejection fails. A healthy connection alone does not mean a listener is registered.
    /// </summary>
    Task<bool> IsHealthy();

    /// <summary>
    /// Reconnects to Fiks IO using the current settings. Existing subscriptions keep their previous
    /// settings until reconnecting. Fiks Arkiv checks for changes every 15 seconds while connected.
    /// </summary>
    Task Reconnect();

    /// <summary>
    /// Registers a listener that must acknowledge or reject each message to receive the next.
    /// If the listener throws first, the default client requeues the message after five seconds.
    /// Each requeue counts toward the delivery limit.
    /// Fiks Arkiv retries registration and monitors the subscription automatically.
    /// Other callers must retry <see cref="OnMessageReceived"/> if registration fails. Once registered,
    /// check <see cref="IsHealthy"/> periodically and call <see cref="Reconnect"/> if it returns false.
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
