using LocalTest.Configuration;

using Microsoft.Extensions.Options;

using static LocalTest.Notifications.LocalTestNotifications.LocalFutureOrdersController;

namespace LocalTest.Notifications.LocalTestNotifications;

/// <summary>
/// Asks the app's send condition once a shipment's send time has passed, as Notifications' scheduled job does, so the
/// answer does not wait for someone to read the shipment's status. It looks for due shipments every second.
/// </summary>
public sealed class LocalShipmentProcessor(
    IOptions<LocalPlatformSettings> settings,
    LocalSendConditionClient sendCondition,
    TimeProvider time,
    ILogger<LocalShipmentProcessor> logger
) : BackgroundService
{
    private static readonly TimeSpan _interval = TimeSpan.FromSeconds(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await ProcessDueShipments();
        }
    }

    /// <summary>
    /// Asks the send condition of each due shipment that has no answer yet. A shipment the app gave no answer for is
    /// asked again on the next pass, and goes out regardless if that fails too, as in Notifications.
    /// </summary>
    public async Task ProcessDueShipments()
    {
        DirectoryInfo folder = ShipmentsFolder(settings.Value);
        if (!folder.Exists)
        {
            return;
        }

        foreach (FileInfo file in folder.GetFiles("*.json"))
        {
            try
            {
                await Process(file);
            }
            // One shipment that cannot be read must neither hold up the others nor stop Localtest.
            catch (Exception e)
            {
                logger.LogWarning(e, "The shipment in {File} could not be processed", file.Name);
            }
        }
    }

    private async Task Process(FileInfo file)
    {
        var shipment = await Read<StoredShipment>(file);
        if (
            shipment.ConditionEndpoint is null
            || shipment.SendCondition is ConditionMet or ConditionNotMet
            || time.GetUtcNow() < shipment.RequestedSendTime
        )
        {
            return;
        }

        string answer = await sendCondition.ShouldSend(new Uri(shipment.ConditionEndpoint)) switch
        {
            true => ConditionMet,
            false => ConditionNotMet,
            null when shipment.SendCondition is ConditionInconclusive => ConditionMet,
            null => ConditionInconclusive,
        };

        // The Messages page may have cleared the order while the app was asked.
        if (File.Exists(file.FullName))
        {
            await Write(file, shipment with { SendCondition = answer });
        }
    }
}
