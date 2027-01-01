using Altinn.App.Core.Internal.AltinnCdn;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Language;
using Altinn.App.Core.Models.Expressions;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>The app's owner as the app presents it: the name and the logo.</summary>
internal sealed class AppOwner(PrintTexts texts, IAltinnCdnClient altinnCdn, IAppMetadata metadata, PrintImages images)
{
    /// <summary>The key of the text with the address of the app's own logo.</summary>
    private const string LogoAddress = "appLogo.url";

    /// <param name="form">Where the app's texts find the form data, or null when there is no form.</param>
    public Task<string?> GetName(ComponentContext? form) => GetName("appOwner", form);

    /// <summary>Who receives the form, which is the owner unless the app says otherwise.</summary>
    /// <param name="form">Where the app's texts find the form data, or null when there is no form.</param>
    public Task<string?> GetReceiver(ComponentContext? form) => GetName("appReceiver", form);

    private async Task<string?> GetName(string textKey, ComponentContext? form)
    {
        // An app hides the name with a blank text
        if (await texts.Find(textKey, form) is { } text)
        {
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }

        AltinnCdnOrgName? name = (await altinnCdn.GetOrgDetails())?.Name;
        return texts.Language switch
        {
            LanguageConst.En => name?.En,
            LanguageConst.Nn => name?.Nn,
            _ => name?.Nb,
        };
    }

    /// <summary>The logo, or null when the app has none.</summary>
    /// <param name="form">Where the app's texts find the form data, or null when there is no form.</param>
    public async Task<Logo?> GetLogo(ComponentContext? form)
    {
        if (metadata.ApplicationMetadata.Logo is not { } logo)
        {
            return null;
        }

        string? ownersLogo = logo.Source is null or "org" ? (await altinnCdn.GetOrgDetails())?.Logo : null;
        string? address = string.IsNullOrEmpty(ownersLogo) ? await texts.Find(LogoAddress, form) : ownersLogo;
        if (string.IsNullOrEmpty(address))
        {
            return null;
        }

        string? name = await GetName(form);
        return new Logo(
            await images.Fetch(
                address,
                metadata.ApplicationMetadata.Id,
                name: ownersLogo is { Length: > 0 } ? null : LogoAddress
            ),
            await texts.Find("appLogo.altText", form) ?? name,
            logo.Size switch
            {
                "medium" => LogoSize.Medium,
                "large" => LogoSize.Large,
                _ => LogoSize.Small,
            },
            logo.DisplayAppOwnerNameInHeader ? name : null
        );
    }
}
