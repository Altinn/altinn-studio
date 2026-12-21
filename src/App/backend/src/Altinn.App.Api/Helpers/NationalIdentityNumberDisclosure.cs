using Altinn.App.Core.Extensions;
using Altinn.App.Core.Features.Auth;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Infrastructure.Clients.Pdf;
using Altinn.App.Core.Internal.App;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Api.Helpers;

/// <summary>
/// Decides whether the responses to the current request carry full national identity numbers, the instance owner's
/// and those of the people in the process history, and masks them with
/// <see cref="NationalIdentityNumberExtensions.Mask"/> where they don't. Masking works on copies, so what the app holds
/// keeps the full numbers.
/// </summary>
internal sealed class NationalIdentityNumberDisclosure
{
    private readonly IAuthenticationContext _authenticationContext;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly IAppMetadata _appMetadata;

    public NationalIdentityNumberDisclosure(
        IAuthenticationContext authenticationContext,
        IHttpContextAccessor httpContextAccessor,
        IAppMetadata appMetadata
    )
    {
        _authenticationContext = authenticationContext;
        _httpContextAccessor = httpContextAccessor;
        _appMetadata = appMetadata;
    }

    /// <summary>
    /// <p>Whether the responses carry the full number: for everyone when the app sets
    /// <see cref="Application.ShowFullNationalIdentityNumber"/>, and otherwise only for the app's own service owner and
    /// the app itself.</p>
    /// <p>A PDF render often calls with the service owner's token, so there the setting decides alone, and the PDF
    /// shows the number as the instance owner sees it.</p>
    /// </summary>
    public bool ShowsFullNumber()
    {
        if (_appMetadata.ApplicationMetadata.ShowFullNationalIdentityNumber is true)
        {
            return true;
        }

        HttpContext httpContext =
            _httpContextAccessor.HttpContext
            ?? throw new InvalidOperationException(
                "The national identity number can only be masked for a response to an HTTP request."
            );
        if (httpContext.Request.Cookies.ContainsKey(PdfGeneratorClient.RenderCookieName))
        {
            return false;
        }

        // A service owner token may belong to another organization than the one that owns the app
        return _authenticationContext.Current switch
        {
            Authenticated.App => true,
            Authenticated.ServiceOwner serviceOwner => serviceOwner.Name == _appMetadata.ApplicationMetadata.Org,
            _ => false,
        };
    }

    /// <summary>
    /// Returns <paramref name="nationalIdentityNumber"/> as the response carries it.
    /// </summary>
    public string? ForResponse(string? nationalIdentityNumber) =>
        ShowsFullNumber() ? nationalIdentityNumber : NationalIdentityNumberExtensions.Mask(nationalIdentityNumber);

    /// <summary>
    /// Returns <paramref name="instance"/> as the response carries it: the instance itself when the response carries
    /// the full number, otherwise a copy with a copy of its owner whose person number is masked.
    /// </summary>
    public Instance ForResponse(Instance instance)
    {
        if (instance.InstanceOwner is null || ShowsFullNumber())
        {
            return instance;
        }

        Instance copy = ShallowCopy.Of(instance);
        copy.InstanceOwner = ShallowCopy.Of(instance.InstanceOwner);
        copy.InstanceOwner.PersonNumber = NationalIdentityNumberExtensions.Mask(instance.InstanceOwner.PersonNumber);
        return copy;
    }

    /// <summary>
    /// Returns <paramref name="history"/> as the response carries it: the history itself when the response carries
    /// full numbers, otherwise a copy where each performer identified by a national identity number is masked.
    /// </summary>
    public ProcessHistoryList ForResponse(ProcessHistoryList history)
    {
        if (history.ProcessHistory is null || ShowsFullNumber())
        {
            return history;
        }

        ProcessHistoryList copy = ShallowCopy.Of(history);
        copy.ProcessHistory = history.ProcessHistory.Select(MaskPerformer).ToList();
        return copy;
    }

    private static ProcessHistoryItem MaskPerformer(ProcessHistoryItem item)
    {
        if (!IsNationalIdentityNumber(item.PerformedBy))
        {
            return item;
        }

        ProcessHistoryItem copy = ShallowCopy.Of(item);
        copy.PerformedBy = NationalIdentityNumberExtensions.Mask(item.PerformedBy);
        return copy;
    }

    // Storage sets PerformedBy to the performer's national identity number, else the service owner's org code (such as
    // "ttd"), else a system user's nine-digit organization number, else empty (ProcessHelper.GetPerformedBy in
    // altinn-storage). Only the national identity number has eleven digits. Its checksum is not checked, so an
    // eleven-digit value that fails it is masked rather than shown.
    private static bool IsNationalIdentityNumber(string? performedBy) =>
        performedBy is { Length: 11 } && performedBy.All(char.IsAsciiDigit);
}
