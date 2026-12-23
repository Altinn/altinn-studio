using Altinn.App.Api.Extensions;
using Altinn.App.Core.Extensions;
using Altinn.App.Core.Features.Auth;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.App;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Api.Helpers;

/// <summary>
/// Decides whether full national identity numbers, the instance owner's and those of the people in the process history,
/// are visible in the responses to the current request, and masks them with
/// <see cref="NationalIdentityNumberExtensions.Mask"/> when they aren't. Masking works on copies, so what the app holds
/// keeps the full numbers.
/// </summary>
internal sealed class NationalIdentityNumberVisibility
{
    private readonly IAuthenticationContext _authenticationContext;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly IAppMetadata _appMetadata;

    public NationalIdentityNumberVisibility(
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
    /// Whether the full number is visible in the response to the current request. The first rule that applies decides.
    /// </summary>
    public bool IsFullNumberVisible()
    {
        // 1: The app shows the full number to everyone, in PDFs too
        if (_appMetadata.ApplicationMetadata.ShowFullNationalIdentityNumber is true)
        {
            return true;
        }

        // 2: Otherwise a PDF is always masked: the token belongs to whoever renders it, not to those who will read it
        if (_httpContextAccessor.HttpContext?.IsPdfRender() is true)
        {
            return false;
        }

        // 3: Otherwise only the app itself and its own service owner see the full number, not other service owners
        return _authenticationContext.Current switch
        {
            Authenticated.App => true,
            Authenticated.ServiceOwner serviceOwner => serviceOwner.Name == _appMetadata.ApplicationMetadata.Org,
            _ => false,
        };
    }

    /// <summary>
    /// Returns <paramref name="nationalIdentityNumber"/>, masked unless the full number is visible.
    /// </summary>
    public string? MaskIfRequired(string? nationalIdentityNumber) =>
        IsFullNumberVisible() ? nationalIdentityNumber : NationalIdentityNumberExtensions.Mask(nationalIdentityNumber);

    /// <summary>
    /// Returns <paramref name="instance"/> itself when the full number is visible, otherwise a copy with a copy of its
    /// owner whose person number is masked.
    /// </summary>
    public Instance MaskIfRequired(Instance instance)
    {
        if (instance.InstanceOwner is null || IsFullNumberVisible())
        {
            return instance;
        }

        Instance copy = ShallowCopy.Of(instance);
        copy.InstanceOwner = ShallowCopy.Of(instance.InstanceOwner);
        copy.InstanceOwner.PersonNumber = NationalIdentityNumberExtensions.Mask(instance.InstanceOwner.PersonNumber);
        return copy;
    }

    /// <summary>
    /// Returns <paramref name="history"/> itself when full numbers are visible, otherwise a copy where each performer
    /// identified by a national identity number is masked.
    /// </summary>
    public ProcessHistoryList MaskIfRequired(ProcessHistoryList history)
    {
        if (history.ProcessHistory is null || IsFullNumberVisible())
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
