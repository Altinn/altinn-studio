using System.Collections.Concurrent;

using LocalTest.Configuration;

using Microsoft.Extensions.Options;

using static LocalTest.Notifications.LocalTestNotifications.LocalFutureOrdersController;

namespace LocalTest.Notifications.LocalTestNotifications;

/// <summary>
/// Asks the app's send condition once a shipment's send time has passed, as Notifications' scheduled job does, so the
/// answer does not wait for someone to read the shipment's status. It looks for due shipments every second, and asks
/// for each on its own, so an app that is slow to answer holds up only its own shipments.
/// </summary>
public sealed class LocalShipmentProcessor(
    IOptions<LocalPlatformSettings> settings,
    LocalSendConditionClient sendCondition,
    TimeProvider time,
    ILogger<LocalShipmentProcessor> logger
) : BackgroundService
{
    private const int MaxConcurrentChecks = 8;

    private static readonly TimeSpan _interval = TimeSpan.FromSeconds(1);

    private readonly ConcurrentDictionary<string, byte> _asking = new();
    private readonly SemaphoreSlim _concurrentChecks = new(MaxConcurrentChecks, MaxConcurrentChecks);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        HashSet<Task> running = [];
        using var timer = new PeriodicTimer(_interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                running.RemoveWhere(check => check.IsCompleted);
                running.UnionWith(await StartDueChecks(stoppingToken));
            }
        }
        finally
        {
            await Task.WhenAll(running);
        }
    }

    /// <summary>
    /// Asks the send condition of each due shipment that has no answer yet, and waits for the answers. A shipment the
    /// app gave no answer for is asked again on the next pass, and goes out regardless if that fails too, as in
    /// Notifications.
    /// </summary>
    public async Task ProcessDueShipments(CancellationToken cancellationToken = default) =>
        await Task.WhenAll(await StartDueChecks(cancellationToken));

    private async Task<List<Task>> StartDueChecks(CancellationToken cancellationToken)
    {
        List<Task> started = [];
        DirectoryInfo folder = ShipmentsFolder(settings.Value);
        if (!folder.Exists)
        {
            return started;
        }

        foreach (FileInfo file in folder.GetFiles("*.json"))
        {
            try
            {
                if (await IsDue(file) is { } shipment && _asking.TryAdd(file.FullName, 0))
                {
                    started.Add(Ask(file, shipment, cancellationToken));
                }
            }
            // One shipment that cannot be read must neither hold up the others nor stop Localtest.
            catch (Exception e)
            {
                logger.LogWarning(e, "The shipment in {File} could not be read", file.Name);
            }
        }

        return started;
    }

    /// <summary>
    /// The shipment, when its send time has passed and the app has not answered yet. An order that was not stored in
    /// full is not due: its registration failed, so Notifications would never have taken it.
    /// </summary>
    private async Task<StoredShipment?> IsDue(FileInfo file)
    {
        if (!File.Exists(file.FullName))
        {
            return null;
        }

        var shipment = await Read<StoredShipment>(file);
        return
            shipment.ConditionEndpoint is not null
            && shipment.SendCondition is null or ConditionInconclusive
            && time.GetUtcNow() >= shipment.RequestedSendTime
            && await IsRegistered(settings.Value, shipment)
            ? shipment
            : null;
    }

    private async Task Ask(FileInfo file, StoredShipment shipment, CancellationToken cancellationToken)
    {
        try
        {
            await _concurrentChecks.WaitAsync(cancellationToken);
            try
            {
                // The order may have been cleared, or placed again, while this check waited for its turn.
                if (
                    await IsDue(file) is not { } current
                    || current.Registration != shipment.Registration
                    || current.SendCondition != shipment.SendCondition
                )
                {
                    return;
                }

                string answer = await sendCondition.ShouldSend(new Uri(shipment.ConditionEndpoint!), cancellationToken) switch
                {
                    true => ConditionMet,
                    false => ConditionNotMet,
                    null when shipment.SendCondition is ConditionInconclusive => ConditionMet,
                    null => ConditionInconclusive,
                };
                await RecordSendCondition(file, shipment, answer);
            }
            finally
            {
                _concurrentChecks.Release();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception e)
        {
            logger.LogWarning(e, "The send condition of the shipment in {File} could not be recorded", file.Name);
        }
        finally
        {
            _asking.TryRemove(file.FullName, out _);
        }
    }
}
