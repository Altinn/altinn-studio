using System.Diagnostics.CodeAnalysis;
using Altinn.App.Core.Extensions;
using Altinn.Platform.Profile.Models;
using Altinn.Platform.Register.Models;

namespace Altinn.App.Core.Helpers;

/// <summary>
/// Produces copies of <see cref="Party"/> objects with their national identity numbers masked,
/// so the full number is never leaked in HTTP responses (e.g. "12345678901" becomes "123456*****").
/// The masking rule itself lives in <see cref="NationalIdentityNumberExtensions.Mask"/>; this type only
/// applies it across the party graph. The original objects (which may be cached and used server-side)
/// are never modified.
/// </summary>
internal static class NationalIdentityNumberMasking
{
    /// <summary>
    /// Returns a copy of <paramref name="profile"/> with the national identity number masked on its nested
    /// <see cref="UserProfile.Party"/> (including that party's <see cref="Party.Person"/> and
    /// <see cref="Party.ChildParties"/>). Returns <c>null</c> if <paramref name="profile"/> is <c>null</c>.
    /// </summary>
    [return: NotNullIfNotNull(nameof(profile))]
    public static UserProfile? Mask(UserProfile? profile)
    {
        if (profile is null)
        {
            return null;
        }

        UserProfile clone = ShallowCopy.Of(profile);

        clone.Party = Mask(profile.Party);

        return clone;
    }

    /// <summary>
    /// Returns a new list where every party is a masked copy of the corresponding input party.
    /// </summary>
    public static List<Party> Mask(IEnumerable<Party> parties)
    {
        List<Party> maskedParties = new List<Party>();
        foreach (Party party in parties)
        {
            maskedParties.Add(Mask(party));
        }

        return maskedParties;
    }

    /// <summary>
    /// Returns a copy of <paramref name="party"/> with the national identity number masked, including the nested
    /// <see cref="Party.Person"/> and any <see cref="Party.ChildParties"/>. Returns <c>null</c> if
    /// <paramref name="party"/> is <c>null</c>.
    /// </summary>
    [return: NotNullIfNotNull(nameof(party))]
    public static Party? Mask(Party? party)
    {
        if (party is null)
        {
            return null;
        }

        // Copy every field as-is, then transform only the parts that carry a national identity number.
        Party clone = ShallowCopy.Of(party);

        clone.SSN = NationalIdentityNumberExtensions.Mask(party.SSN);
        clone.Person = MaskPerson(party.Person);
        clone.ChildParties = MaskChildParties(party.ChildParties);

        return clone;
    }

    private static List<Party>? MaskChildParties(List<Party>? childParties)
    {
        if (childParties is null)
        {
            return null;
        }

        return Mask(childParties);
    }

    /// <summary>
    /// Returns a copy of <paramref name="person"/> with only the national identity number masked; all other fields are
    /// copied as-is. Returns <c>null</c> if <paramref name="person"/> is <c>null</c>.
    /// </summary>
    private static Person? MaskPerson(Person? person)
    {
        if (person is null)
        {
            return null;
        }

        Person clone = ShallowCopy.Of(person);

        clone.SSN = NationalIdentityNumberExtensions.Mask(person.SSN);

        return clone;
    }
}
