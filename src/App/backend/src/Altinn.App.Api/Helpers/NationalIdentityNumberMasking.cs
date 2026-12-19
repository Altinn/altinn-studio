using Altinn.App.Core.Extensions;
using Altinn.App.Core.Features.Auth;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Infrastructure.Clients.Pdf;
using Altinn.App.Core.Internal.App;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Api.Helpers;

/// <summary>
/// Decides whether the responses to the current request carry the instance owner's full national identity number,
/// and masks it with <see cref="NationalIdentityNumberExtensions.Mask"/> where they don't. Masking works on copies,
/// so the instance the app holds keeps the full number.
/// </summary>
internal sealed class NationalIdentityNumberMasking
{
    private readonly IAuthenticationContext _authenticationContext;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly IAppMetadata _appMetadata;

    public NationalIdentityNumberMasking(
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
    /// <see cref="Application.ShowFullNationalIdentityNumber"/>, and otherwise only for the service owner and the app
    /// itself.</p>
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

        return _authenticationContext.Current is Authenticated.ServiceOwner or Authenticated.App;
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
}
