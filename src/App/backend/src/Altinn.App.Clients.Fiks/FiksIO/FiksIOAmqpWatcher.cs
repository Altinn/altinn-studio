using KS.Fiks.IO.Client.Amqp;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client.Events;

namespace Altinn.App.Clients.Fiks.FiksIO;

// KS's DefaultAmqpWatcher is internal. Keep its diagnostics when taking over cancellation handling.
internal sealed class FiksIOAmqpWatcher : IAmqpWatcher, IDisposable
{
    private readonly ILogger _logger;
    private readonly Lock _lock = new();
    private CancellationTokenSource _deliveries = new();
    private volatile bool _needsReconnect;
    private readonly CancellationTokenSource _retiring = new();

    internal FiksIOAmqpWatcher(ILogger logger)
    {
        _logger = logger;
        Retiring = _retiring.Token;
    }

    // Retirement interrupts waits, but the channel stays open for an in-flight acknowledgement.
    internal CancellationToken Retiring { get; }

    public void Dispose()
    {
        if (Retiring.IsCancellationRequested)
            return;

        using (_retiring)
            _retiring.Cancel();
    }

    internal CancellationToken DeliveryLost
    {
        get
        {
            lock (_lock)
                return _deliveries.Token;
        }
    }

    internal bool NeedsReconnect => _needsReconnect;

    internal void SettlementFailed(CancellationToken deliveryLost)
    {
        // RabbitMQ may have accepted the ack. Keep processing any new deliveries until the health check.
        lock (_lock)
        {
            if (deliveryLost == _deliveries.Token)
                _needsReconnect = true;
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

    public Task HandleBasicChannelCancel(string consumerTag)
    {
        _logger.LogWarning("RabbitMQ Consumer Cancelled: {altinn.fiks.consumer.tag}", consumerTag);
        _needsReconnect = true;
        InvalidateDeliveries();
        return Task.CompletedTask;
    }

    public Task HandleConnectionBlocked(object sender, ConnectionBlockedEventArgs args)
    {
        _logger.LogWarning("RabbitMQ Connection Blocked: {altinn.failure.reason}", args.Reason);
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
        _logger.LogWarning("RabbitMQ Connection Shutdown: {altinn.failure.reason}", args.ReplyText);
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
        _logger.LogInformation("RabbitMQ Recovering Consumer: {altinn.fiks.consumer.tag}", args.ConsumerTag);
        return Task.CompletedTask;
    }

    public Task HandleChannelShutdown(object sender, ShutdownEventArgs args)
    {
        InvalidateDeliveries();
        _logger.LogWarning("RabbitMQ Channel Shutdown: {altinn.failure.reason}", args.ReplyText);
        return Task.CompletedTask;
    }

    public Task HandleBasicChannelCancelOk(string consumerTag)
    {
        _logger.LogInformation("RabbitMQ Consumer Cancellation Acknowledged: {altinn.fiks.consumer.tag}", consumerTag);
        return Task.CompletedTask;
    }

    public Task HandleBasicChannelConsumeOk(string consumerTag)
    {
        _logger.LogInformation("RabbitMQ Consumer Successfully Started: {altinn.fiks.consumer.tag}", consumerTag);
        return Task.CompletedTask;
    }
}
