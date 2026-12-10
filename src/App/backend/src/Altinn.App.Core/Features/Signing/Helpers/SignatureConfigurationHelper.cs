using Altinn.App.Core.Extensions;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Models;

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
    )
    {
        List<string> dataTypeIds = signatureConfiguration?.DataTypesToSign ?? [];
        return appMetadata.DataTypes.Exists(dataType =>
            dataTypeIds.Contains(dataType.Id, StringComparer.OrdinalIgnoreCase)
            && dataType.AppLogic?.ClassRef is not null
            && dataType.IsBoundToTask(taskId)
        );
    }
}
