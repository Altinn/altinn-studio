#nullable disable
using System.Threading;
using System.Threading.Tasks;
using Altinn.Platform.Storage.Interface.Models;
using Altinn.Studio.Designer.Events;
using Altinn.Studio.Designer.Helpers.Extensions;
using Altinn.Studio.Designer.Hubs.Sync;
using Altinn.Studio.Designer.Services.Interfaces;
using MediatR;

namespace Altinn.Studio.Designer.EventHandlers.ProcessTaskIdChanged;

public class ProcessTaskIdChangedApplicationMetadataHandler : INotificationHandler<ProcessTaskIdChangedEvent>
{
    private readonly IFileSyncHandlerExecutor _fileSyncHandlerExecutor;
    private readonly IAppVersionService _appVersionService;

    public ProcessTaskIdChangedApplicationMetadataHandler(
        IFileSyncHandlerExecutor fileSyncHandlerExecutor,
        IAppVersionService appVersionService
    )
    {
        _fileSyncHandlerExecutor = fileSyncHandlerExecutor;
        _appVersionService = appVersionService;
    }

    public async Task Handle(ProcessTaskIdChangedEvent notification, CancellationToken cancellationToken)
    {
        bool hasChanges = false;
        await _fileSyncHandlerExecutor.ExecuteWithExceptionHandlingAndConditionalNotification(
            notification.EditingContext,
            SyncErrorCodes.ApplicationMetadataTaskIdSyncError,
            "App/config/applicationmetadata.json",
            async () =>
            {
                var applicationMetadata = await notification.Files.GetApplicationMetadata(cancellationToken);
                bool usesTaskIds = _appVersionService.IsV9App(notification.EditingContext);

                if (TryChangeTaskIds(applicationMetadata, notification.OldId, notification.NewId, usesTaskIds))
                {
                    await notification.Files.SaveApplicationMetadata(applicationMetadata);
                    hasChanges = true;
                }

                return hasChanges;
            }
        );
    }

    /// <summary>
    /// Tries to change the task ids in the application metadata.
    /// If there are changes, the application metadata is updated and the method returns true.
    /// Otherwise, the method returns false.
    /// </summary>
    private static bool TryChangeTaskIds(Application applicationMetadata, string oldId, string newId, bool usesTaskIds)
    {
        bool hasChanges = false;
        foreach (DataType applicationMetadataDataType in applicationMetadata.DataTypes)
        {
            hasChanges |= applicationMetadataDataType.RenameTask(oldId, newId, usesTaskIds);
        }

        return hasChanges;
    }
}
