using Altinn.App.Core.Extensions;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Features.Signing.Helpers;

internal static class SignatureConfigurationHelper
{
    /// <summary>
    /// Whether the task signs form data bound to the task itself, which the end of the task would otherwise clean.
    /// The build check <c>ALTINNAPP1033</c> is the build-time side of the same rule: it reports such data with shadow
    /// fields.
    /// </summary>
    internal static bool SignsOwnFormData(
        AltinnSignatureConfiguration? signatureConfiguration,
        ApplicationMetadata appMetadata,
        string taskId
    ) => appMetadata.DataTypes.Exists(dataType => IsSignedOwnFormData(signatureConfiguration, dataType, taskId));

    /// <summary>
    /// Whether the data type is form data bound to the task, and the task signs it.
    /// </summary>
    internal static bool IsSignedOwnFormData(
        AltinnSignatureConfiguration? signatureConfiguration,
        DataType dataType,
        string taskId
    ) =>
        (signatureConfiguration?.DataTypesToSign ?? []).Contains(dataType.Id, StringComparer.OrdinalIgnoreCase)
        && dataType.AppLogic?.ClassRef is not null
        && dataType.IsBoundToTask(taskId);
}
