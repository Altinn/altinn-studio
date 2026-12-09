using Altinn.App.Core.Features.Correspondence.Models;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Internal.Sign;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.UserAction;

namespace Altinn.App.Core.Features.Signing.Services;

/// <summary>
/// Interface for sending correspondence receipt for a signing user action.
/// </summary>
internal interface ISigningReceiptService
{
    /// <summary>
    /// Sends correspondence to a signee after signing action has been completed, with the signed data elements as
    /// attachments as <paramref name="signedData"/> holds them.
    /// </summary>
    Task<SendCorrespondenceResponse?> SendSignatureReceipt(
        InstanceIdentifier instanceIdentifier,
        Signee signee,
        IEnumerable<DataElementSignature> dataElementSignatures,
        UserActionContext context,
        IInstanceDataAccessor signedData,
        List<AltinnEnvironmentConfig>? correspondenceResources,
        CancellationToken cancellationToken
    );
}
