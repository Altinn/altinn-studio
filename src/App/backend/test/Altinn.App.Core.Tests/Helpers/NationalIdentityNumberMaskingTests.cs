using System.Reflection;
using Altinn.App.Core.Helpers;
using Altinn.Platform.Profile.Models;
using Altinn.Platform.Register.Enums;
using Altinn.Platform.Register.Models;

namespace Altinn.App.Core.Tests.Helpers;

public class NationalIdentityNumberMaskingTests
{
    [Fact]
    public void Mask_Party_MasksTheNumbersOnParty_Person_AndChildParties()
    {
        var party = new Party
        {
            PartyId = 1,
            PartyTypeName = PartyType.Person,
            Name = "Ola Nordmann",
            SSN = "12345678901",
            Person = new Person { SSN = "12345678901", Name = "Ola Nordmann" },
            ChildParties = new List<Party>
            {
                new()
                {
                    PartyId = 2,
                    Name = "Kari Nordmann",
                    SSN = "10987654321",
                },
            },
        };

        Party masked = NationalIdentityNumberMasking.Mask(party);

        Assert.Equal("123456*****", masked.SSN);
        Assert.Equal("123456*****", masked.Person.SSN);
        Assert.Equal("109876*****", masked.ChildParties[0].SSN);

        // Fields other than the number are copied unchanged.
        Assert.Equal("Ola Nordmann", masked.Name);
        Assert.Equal("Ola Nordmann", masked.Person.Name);
        Assert.Equal("Kari Nordmann", masked.ChildParties[0].Name);
        Assert.Equal(PartyType.Person, masked.PartyTypeName);
    }

    [Fact]
    public void Mask_Party_DoesNotMutateTheSourceParty()
    {
        var party = new Party
        {
            SSN = "12345678901",
            Person = new Person { SSN = "12345678901" },
        };

        Party masked = NationalIdentityNumberMasking.Mask(party);

        // The masking returns a copy; the original object keeps its full number.
        Assert.Equal("12345678901", party.SSN);
        Assert.Equal("12345678901", party.Person.SSN);
        Assert.NotSame(party, masked);
        Assert.NotSame(party.Person, masked.Person);
    }

    [Fact]
    public void Mask_Party_LeavesOrganizationFieldsIntact()
    {
        var party = new Party
        {
            PartyTypeName = PartyType.Organisation,
            Name = "Acme AS",
            OrgNumber = "987654321",
            SSN = null,
        };

        Party masked = NationalIdentityNumberMasking.Mask(party);

        Assert.Null(masked.SSN);
        Assert.Equal("987654321", masked.OrgNumber);
        Assert.Equal("Acme AS", masked.Name);
    }

    [Fact]
    public void Mask_Parties_MasksEveryPartyInTheList()
    {
        var parties = new List<Party>
        {
            new() { PartyId = 1, SSN = "12345678901" },
            new() { PartyId = 2, SSN = "10987654321" },
        };

        List<Party> masked = NationalIdentityNumberMasking.Mask(parties);

        Assert.Equal("123456*****", masked[0].SSN);
        Assert.Equal("109876*****", masked[1].SSN);
    }

    [Fact]
    public void Mask_Parties_ReturnsNullForNull()
    {
        Assert.Null(NationalIdentityNumberMasking.Mask((IEnumerable<Party>?)null));
    }

    [Fact]
    public void Mask_UserProfile_MasksTheNumberOnTheNestedParty_AndKeepsOtherFields()
    {
        var profile = new UserProfile
        {
            UserId = 2029633,
            Email = "nullstilt@altinn.xyz",
            PartyId = 51005394,
            Party = new Party
            {
                PartyId = 51005394,
                PartyTypeName = PartyType.Person,
                Name = "GRENSE TROVERDIG",
                SSN = "26917699894",
                Person = new Person { SSN = "26917699894", Name = "GRENSE TROVERDIG" },
            },
        };

        UserProfile masked = NationalIdentityNumberMasking.Mask(profile);

        Assert.Equal("269176*****", masked.Party.SSN);
        Assert.Equal("269176*****", masked.Party.Person.SSN);

        // Fields other than the number are copied unchanged.
        Assert.Equal(2029633, masked.UserId);
        Assert.Equal("nullstilt@altinn.xyz", masked.Email);
        Assert.Equal(51005394, masked.PartyId);
        Assert.Equal("GRENSE TROVERDIG", masked.Party.Name);

        // The masking returns copies; the original keeps its full number.
        Assert.Equal("26917699894", profile.Party.SSN);
        Assert.NotSame(profile, masked);
        Assert.NotSame(profile.Party, masked.Party);
    }

    [Fact]
    public void Mask_UserProfile_CopiesEveryPropertyButTheNumbers()
    {
        var party = Filled<Party>();
        party.SSN = "12345678901";
        party.Person = Filled<Person>();
        party.Person.SSN = "12345678901";
        party.Organization = Filled<Organization>();
        var childParty = Filled<Party>();
        childParty.SSN = "12345678901";
        party.ChildParties = [childParty];
        var profile = Filled<UserProfile>();
        profile.Party = party;
        profile.ProfileSettingPreference = Filled<ProfileSettingPreference>();

        UserProfile masked = NationalIdentityNumberMasking.Mask(profile);

        AssertCopiedButTheNumbers(profile, masked, nameof(UserProfile));
    }

    // Sets every writable property of a simple type, so that a copy that drops one shows a difference
    private static T Filled<T>()
        where T : new()
    {
        var value = new T();
        foreach (PropertyInfo property in WritableProperties(typeof(T)))
        {
            Type type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            object? sample =
                type == typeof(string) ? $"{property.Name} value"
                : type == typeof(int) ? 7
                : type == typeof(long) ? 7L
                : type == typeof(bool) ? true
                : type.IsEnum ? Enum.GetValues(type).Cast<object>().Last()
                : type == typeof(DateTime) ? new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)
                : type == typeof(Guid) ? new Guid("6f1b5f0e-6f0b-4b44-9a43-5a1d0c4c2d11")
                : null;
            if (sample is not null)
            {
                property.SetValue(value, sample);
            }
        }

        return value;
    }

    private static void AssertCopiedButTheNumbers(object source, object masked, string path)
    {
        Assert.NotSame(source, masked);
        foreach (PropertyInfo property in WritableProperties(source.GetType()))
        {
            object? sourceValue = property.GetValue(source);
            object? maskedValue = property.GetValue(masked);
            string propertyPath = $"{path}.{property.Name}";

            if (property.Name == nameof(Party.SSN))
            {
                Assert.True("123456*****".Equals(maskedValue), $"{propertyPath} is {maskedValue}");
            }
            else if (sourceValue is Party or Person)
            {
                Assert.NotNull(maskedValue);
                AssertCopiedButTheNumbers(sourceValue, maskedValue, propertyPath);
            }
            else if (sourceValue is List<Party> sourceParties)
            {
                var maskedParties = Assert.IsType<List<Party>>(maskedValue);
                Assert.Equal(sourceParties.Count, maskedParties.Count);
                for (int index = 0; index < sourceParties.Count; index++)
                {
                    AssertCopiedButTheNumbers(sourceParties[index], maskedParties[index], $"{propertyPath}[{index}]");
                }
            }
            else
            {
                Assert.True(Equals(sourceValue, maskedValue), $"{propertyPath} was not copied");
            }
        }
    }

    private static IEnumerable<PropertyInfo> WritableProperties(Type type) =>
        type.GetProperties()
            .Where(property => property.CanRead && property.CanWrite && property.GetIndexParameters().Length == 0);
}
