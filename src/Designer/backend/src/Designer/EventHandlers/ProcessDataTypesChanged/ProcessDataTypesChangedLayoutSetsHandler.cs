#nullable disable
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Events;
using Altinn.Studio.Designer.Hubs.Sync;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Services.Interfaces;
using MediatR;
using NuGet.Versioning;

namespace Altinn.Studio.Designer.EventHandlers.ProcessDataTypeChanged;

public class ProcessDataTypesChangedLayoutSetsHandler : INotificationHandler<ProcessDataTypesChangedEvent>
{
    private readonly IFileSyncHandlerExecutor _fileSyncHandlerExecutor;
    private readonly IAppVersionService _appVersionService;

    public ProcessDataTypesChangedLayoutSetsHandler(
        IFileSyncHandlerExecutor fileSyncHandlerExecutor,
        IAppVersionService appVersionService
    )
    {
        _fileSyncHandlerExecutor = fileSyncHandlerExecutor;
        _appVersionService = appVersionService;
    }

    public async Task Handle(ProcessDataTypesChangedEvent notification, CancellationToken cancellationToken)
    {
        bool hasChanges = false;
        await _fileSyncHandlerExecutor.ExecuteWithExceptionHandlingAndConditionalNotification(
            notification.EditingContext,
            SyncErrorCodes.LayoutSetsDataTypeSyncError,
            "App/ui/layout-sets.json",
            async () =>
            {
                SemanticVersion version = _appVersionService.GetAppLibVersion(notification.EditingContext);
                if (!notification.Files.AppUsesLayoutSets() || version != null && version.Major >= 9)
                {
                    return hasChanges;
                }

                var layoutSets = await notification.Files.GetLayoutSetsFile(cancellationToken);
                if (TryChangeDataTypes(layoutSets, notification.NewDataTypes, notification.ConnectedTaskId))
                {
                    await notification.Files.SaveLayoutSets(layoutSets);
                    hasChanges = true;
                }

                return hasChanges;
            }
        );
    }

    private static bool TryChangeDataTypes(LayoutSets layoutSets, List<string> newDataTypes, string connectedTaskId)
    {
        bool hasChanges = false;
        var layoutSet = layoutSets.Sets?.Find(layoutSet => layoutSet.Tasks?[0] == connectedTaskId);
        if (layoutSet is not null && !newDataTypes.Contains(layoutSet.DataType))
        {
            layoutSet.DataType = newDataTypes[0];
            hasChanges = true;
        }

        return hasChanges;
    }
}
