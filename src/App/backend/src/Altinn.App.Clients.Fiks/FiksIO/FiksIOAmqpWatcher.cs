using KS.Fiks.IO.Client.Amqp;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client.Events;

namespace Altinn.App.Clients.Fiks.FiksIO;

// KS's DefaultAmqpWatcher is internal. Keep its diagnostics when taking over cancellation handling.
internal sealed class FiksIOAmqpWatcher : IAmqpWatcher, IDisposable
{
    private readonly ILogger _logger;
    private readonly Func<FiksIOAmqpWatcher, Task> _reconnect;
    private readonly Lock _lock = new();
    private CancellationTokenSource _deliveries = new();
    private readonly CancellationTokenSource _retiring = new();

    internal FiksIOAmqpWatcher(ILogger logger, Func<FiksIOAmqpWatcher, Task> reconnect)
    {
        _logger = logger;
        _reconnect = reconnect;
        Retiring = _retiring.Token;
    }

    // Retirement interrupts waits, but the channel stays open for an in-flight acknowledgement.
    internal CancellationToken Retiring { get; }
    internal string? RetirementReason { get; private set; }

    internal void Retire(string reason)
    {
        if (Retiring.IsCancellationRequested)
            return;

        RetirementReason = reason;
        using (_retiring)
            _retiring.Cancel();
    }

    public void Dispose() => Retire("the client is shutting down");

    internal CancellationToken DeliveryLost
    {
        get
        {
            lock (_lock)
                return _deliveries.Token;
        }
    }

    private void InvalidateDeliveries()
    {
        CancellationTokenSource deliveries;
        lock (_lock)
        {
            deliveries = _deliveries;
            // Automatic recovery can deliver again on the same KS client.
            _deliveries = new();
        }

        using (deliveries)
            deliveries.Cancel();
    }

    internal string? RecoveryReason { get; private set; }
    internal Task? Recovery
    {
        get
        {
            lock (_lock)
                return field;
        }
        private set;
    }

    public Task HandleBasicChannelCancel(string consumerTag)
    {
        _logger.LogWarning("RabbitMQ Consumer Cancelled: {ConsumerTag}", consumerTag);
        RequestRecovery("the broker cancelled the subscription");
        return Task.CompletedTask;
    }

    internal void RequestRecovery(string reason)
    {
        lock (_lock)
        {
            if (Retiring.IsCancellationRequested || Recovery is { IsCompleted: false })
                return;

            // Disposing the old client waits for the callback that requested recovery to return.
            RecoveryReason = reason;
            Recovery = Task.Run(() => _reconnect(this));
        }
    }

    public Task HandleConnectionBlocked(object sender, ConnectionBlockedEventArgs args)
    {
        _logger.LogWarning("RabbitMQ Connection Blocked: {Reason}", args.Reason);
        return Task.CompletedTask;
    }

    public Task HandleConnectionUnblocked(object sender, AsyncEventArgs args)
    {
        _logger.LogInformation("RabbitMQ Connection Unblocked");
        return Task.CompletedTask;
    }

    public Task HandleConnectionShutdown(object sender, ShutdownEventArgs args)
    {
        InvalidateDeliveries();
        _logger.LogWarning("RabbitMQ Connection Shutdown: {ReplyText}", args.ReplyText);
        return Task.CompletedTask;
    }

    public Task HandleConnectionRecoveryError(object sender, ConnectionRecoveryErrorEventArgs args)
    {
        _logger.LogError(args.Exception, "RabbitMQ Connection Recovery Failed");
        return Task.CompletedTask;
    }

    public Task HandleRecoverySucceeded(object sender, AsyncEventArgs args)
    {
        _logger.LogInformation("RabbitMQ Connection Recovery Succeeded");
        return Task.CompletedTask;
    }

    public Task HandleRecoveringConsumer(object sender, RecoveringConsumerEventArgs args)
    {
        _logger.LogInformation("RabbitMQ Recovering Consumer: {ConsumerTag}", args.ConsumerTag);
        return Task.CompletedTask;
    }

    public Task HandleChannelShutdown(object sender, ShutdownEventArgs args)
    {
        InvalidateDeliveries();
        _logger.LogWarning("RabbitMQ Channel Shutdown: {ReplyText}", args.ReplyText);
        return Task.CompletedTask;
    }

    public Task HandleBasicChannelCancelOk(string consumerTag)
    {
        _logger.LogInformation("RabbitMQ Consumer Cancellation Acknowledged: {ConsumerTag}", consumerTag);
        return Task.CompletedTask;
    }

    public Task HandleBasicChannelConsumeOk(string consumerTag)
    {
        _logger.LogInformation("RabbitMQ Consumer Successfully Started: {ConsumerTag}", consumerTag);
        return Task.CompletedTask;
    }
}
