#nullable disable
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Events;
using Altinn.Studio.Designer.Hubs.Sync;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Services.Interfaces;
using MediatR;

namespace Altinn.Studio.Designer.EventHandlers.ProcessTaskIdChanged;

public class ProcessTaskIdChangedLayoutSetsHandler : INotificationHandler<ProcessTaskIdChangedEvent>
{
    private readonly IFileSyncHandlerExecutor _fileSyncHandlerExecutor;

    public ProcessTaskIdChangedLayoutSetsHandler(IFileSyncHandlerExecutor fileSyncHandlerExecutor)
    {
        _fileSyncHandlerExecutor = fileSyncHandlerExecutor;
    }

    public async Task Handle(ProcessTaskIdChangedEvent notification, CancellationToken cancellationToken)
    {
        if (!notification.Files.AppUsesLayoutSets())
        {
            return;
        }

        await _fileSyncHandlerExecutor.ExecuteWithExceptionHandlingAndConditionalNotification(
            notification.EditingContext,
            SyncErrorCodes.LayoutSetsTaskIdSyncError,
            "App/ui/layout-sets.json",
            async () =>
            {
                bool hasChanged = false;

                var layoutSets = await notification.Files.GetLayoutSetsFile(cancellationToken);
                if (TryChangeLayoutSetTaskIds(layoutSets, notification.OldId, notification.NewId))
                {
                    await notification.Files.SaveLayoutSets(layoutSets);
                    hasChanged = true;
                }

                return hasChanged;
            }
        );
    }

    private static bool TryChangeLayoutSetTaskIds(LayoutSets layoutSets, string oldId, string newId)
    {
        bool hasChanged = false;
        foreach (
            var layoutSet in layoutSets.Sets.Where(layoutSet =>
                layoutSet.Tasks != null && layoutSet.Tasks.Contains(oldId)
            )
        )
        {
            layoutSet.Tasks!.Remove(oldId);
            layoutSet.Tasks!.Add(newId);
            hasChanged = true;
        }

        return hasChanged;
    }
}
