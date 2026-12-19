using KS.Fiks.IO.Client.Amqp;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client.Events;

namespace Altinn.App.Clients.Fiks.FiksIO;

// KS's DefaultAmqpWatcher is internal. Keep its diagnostics when taking over cancellation handling.
internal sealed class FiksIOAmqpWatcher(ILogger logger, Func<FiksIOAmqpWatcher, Task> reconnect) : IAmqpWatcher
{
    private volatile Task? _recovery;

    public bool Cancelled => _recovery is not null;
    internal Task Recovery => _recovery ?? Task.CompletedTask;

    public Task HandleBasicChannelCancel(string consumerTag)
    {
        logger.LogWarning("RabbitMQ Consumer Cancelled: {ConsumerTag}", consumerTag);
        // RabbitMQ awaits this callback, and disposing the old client waits for the consumer to return.
        _recovery = Task.Run(() => reconnect(this));
        return Task.CompletedTask;
    }

    public Task HandleConnectionBlocked(object sender, ConnectionBlockedEventArgs args)
    {
        logger.LogWarning("RabbitMQ Connection Blocked: {Reason}", args.Reason);
        return Task.CompletedTask;
    }

    public Task HandleConnectionUnblocked(object sender, AsyncEventArgs args)
    {
        logger.LogInformation("RabbitMQ Connection Unblocked");
        return Task.CompletedTask;
    }

    public Task HandleConnectionShutdown(object sender, ShutdownEventArgs args)
    {
        logger.LogWarning("RabbitMQ Connection Shutdown: {ReplyText}", args.ReplyText);
        return Task.CompletedTask;
    }

    public Task HandleConnectionRecoveryError(object sender, ConnectionRecoveryErrorEventArgs args)
    {
        logger.LogError(args.Exception, "RabbitMQ Connection Recovery Failed");
        return Task.CompletedTask;
    }

    public Task HandleRecoverySucceeded(object sender, AsyncEventArgs args)
    {
        logger.LogInformation("RabbitMQ Connection Recovery Succeeded");
        return Task.CompletedTask;
    }

    public Task HandleRecoveringConsumer(object sender, RecoveringConsumerEventArgs args)
    {
        logger.LogInformation("RabbitMQ Recovering Consumer: {ConsumerTag}", args.ConsumerTag);
        return Task.CompletedTask;
    }

    public Task HandleChannelShutdown(object sender, ShutdownEventArgs args)
    {
        logger.LogWarning("RabbitMQ Channel Shutdown: {ReplyText}", args.ReplyText);
        return Task.CompletedTask;
    }

    public Task HandleBasicChannelCancelOk(string consumerTag)
    {
        logger.LogInformation("RabbitMQ Consumer Cancellation Acknowledged: {ConsumerTag}", consumerTag);
        return Task.CompletedTask;
    }

    public Task HandleBasicChannelConsumeOk(string consumerTag)
    {
        logger.LogInformation("RabbitMQ Consumer Successfully Started: {ConsumerTag}", consumerTag);
        return Task.CompletedTask;
    }
}
