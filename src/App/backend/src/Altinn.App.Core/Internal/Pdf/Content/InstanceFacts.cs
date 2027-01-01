using System.Globalization;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Registers;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Models.Expressions;
using Altinn.Platform.Storage.Interface.Models;
using RegisterParty = Altinn.Platform.Register.Models.Party;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>Who sent the instance to whom, and when.</summary>
internal sealed class InstanceFacts(
    Instance instance,
    AppOwner owner,
    IAltinnPartyClient parties,
    StorageAuthenticationMethod? authenticationMethod,
    PrintTexts texts
)
{
    private RegisterParty? _instanceOwner;

    /// <summary>The last part of the instance's id, which Altinn shows users as the reference.</summary>
    public static string GetReference(Instance instance) => instance.Id[(instance.Id.LastIndexOf('-') + 1)..];

    /// <param name="elements">Which facts to print, or null for all of them.</param>
    /// <param name="form">Where the app's texts find the form data, or null when there is no form.</param>
    public async Task<Facts> Print(InstanceInformationElements? elements, ComponentContext? form)
    {
        elements ??= new InstanceInformationElements();
        List<Fact> facts = [];
        if (elements.DateSent && instance.LastChanged is { } lastChanged)
        {
            var sent = new DateTimeOffset(DateTime.SpecifyKind(lastChanged, DateTimeKind.Utc));
            await Add(PdfTexts.DateSent, DisplayFormats.Moment(sent, " / ", texts.Language));
        }

        if (elements.Sender)
        {
            await Add(PdfTexts.Sender, await GetSender());
        }

        if (elements.Receiver)
        {
            await Add(PdfTexts.Receiver, await owner.GetReceiver(form));
        }

        if (elements.ReferenceNumber)
        {
            await Add(PdfTexts.ReferenceNumber, GetReference(instance));
        }

        return new Facts(facts);

        async Task Add(BackendTextResource label, string? value)
        {
            if (value is not null)
            {
                facts.Add(new Fact(await texts.Get(label), value));
            }
        }
    }

    /// <summary>The name of the person or organization the form belongs to.</summary>
    public async Task<string?> GetInstanceOwnerName() => (await GetInstanceOwner())?.Name;

    private async Task<string?> GetSender()
    {
        RegisterParty? party = await GetInstanceOwner();
        string? number = party?.SSN is { Length: 11 } nationalIdentityNumber
            ? nationalIdentityNumber[..6] + "*****"
            : party?.OrgNumber;
        return string.IsNullOrEmpty(number) ? party?.Name : $"{number}-{party?.Name}";
    }

    private async Task<RegisterParty?> GetInstanceOwner() =>
        _instanceOwner ??= await parties.GetParty(
            int.Parse(instance.InstanceOwner.PartyId, CultureInfo.InvariantCulture),
            authenticationMethod
        );
}
