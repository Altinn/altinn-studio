namespace Altinn.Platform.Storage.Helpers;

/// <summary>
/// The keys and key prefixes of the entries in the memory cache, which all of Storage and the libraries it
/// uses share. Every key in the cache starts with one of these. None of them is the start of another, so
/// keys made from different prefixes cannot collide.
/// </summary>
/// <remarks>
/// A prefix without a separator at the end, such as <see cref="AzureCredentials"/>, is used as the whole key.
/// </remarks>
public static class MemoryCachePrefixes
{
    /// <summary>
    /// Decisions from Altinn Authorization, followed by the attributes of the decision request.
    /// </summary>
    public const string PdpDecision = "PEP:";

    /// <summary>
    /// Application metadata, followed by the application id (<c>org/app</c>).
    /// </summary>
    public const string ApplicationMetadata = "aid:";

    /// <summary>
    /// The titles of all applications.
    /// </summary>
    public const string ApplicationTitles = "allAppTitles";

    /// <summary>
    /// Text resources, followed by <c>org-app-language</c>.
    /// </summary>
    public const string TextResource = "tid:";

    /// <summary>
    /// The service owners from the Altinn CDN.
    /// </summary>
    public const string CdnOrganisations = "altinnCdnOrgs";

    /// <summary>
    /// The Azure credentials for blob storage.
    /// </summary>
    public const string AzureCredentials = "creds";

    /// <summary>
    /// Blob container clients, followed by <c>org-storageAccountNumber</c>.
    /// </summary>
    public const string BlobContainerClient = "blob-";

    /// <summary>
    /// User delegation keys for blob storage, followed by the service URI.
    /// </summary>
    public const string UserDelegationKey = "user-delegation-key-";

    /// <summary>
    /// Compiled XSLT for A2 print views, followed by the print view id.
    /// </summary>
    public const string A2PrintXslt = "xslt:";

    /// <summary>
    /// PDF modification parameters for A2 print views, followed by the print view id.
    /// </summary>
    public const string A2PrintPdfParameters = "pdf:";

    /// <summary>
    /// Responses from the A2 form server, followed by the request parameters.
    /// </summary>
    public const string A2FormServerResponse = "pa:";

    /// <summary>
    /// Used by Altinn.Common.AccessToken for the certificates that validate platform access tokens, followed
    /// by the issuer. Storage does not use this prefix itself.
    /// </summary>
    public const string AccessTokenCertificate = "cert-access-token-";
}
