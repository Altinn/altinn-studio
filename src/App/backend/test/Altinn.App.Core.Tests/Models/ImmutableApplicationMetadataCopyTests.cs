using System.Collections;
using System.Reflection;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Tests.TestUtils;
using Immutable = Altinn.App.Core.Models.Immutable;

namespace Altinn.App.Core.Tests.Models;

public class ImmutableApplicationMetadataCopyTests
{
    public static TheoryData<string> MetadataFiles() => ImmutableApplicationMetadataTests.MetadataFiles();

    [Theory]
    [MemberData(nameof(MetadataFiles))]
    public void CopyConstructor_CopiesEveryProperty(string file)
    {
        var appFiles = new AppFiles(
            applicationMetadata: File.ReadAllBytes(
                Path.Join(Path.GetDirectoryName(PathUtils.GetCoreTestsPath())!, file)
            )
        );
        Immutable.ApplicationMetadata root;
        try
        {
            root = Immutable.ApplicationMetadata.Parse(appFiles);
        }
        catch (ApplicationConfigException)
        {
            return;
        }

        var mirrors = new List<object>();
        CollectMirrors(root, mirrors);
        Assert.Contains(mirrors, m => m is Immutable.DataType || root.DataTypes.IsEmpty);

        foreach (var original in mirrors)
        {
            var type = original.GetType();
            var copy = type.GetConstructor([type])!.Invoke([original]);

            foreach (var property in type.GetProperties(BindingFlags.Instance | BindingFlags.Public))
            {
                Assert.True(
                    Equals(property.GetValue(original), property.GetValue(copy)),
                    $"{type.Name}.{property.Name} differs in the copy"
                );
            }
        }
    }

    [Fact]
    public void PartyTypesAllowed_NoneSet_AllowsEveryPartyAndKeepsTheFileValues()
    {
        var legacy = new Altinn.Platform.Storage.Interface.Models.PartyTypesAllowed();

        var copy = Immutable.PartyTypesAllowed.From(legacy);

        Assert.True(copy.BankruptcyEstate);
        Assert.True(copy.Organization);
        Assert.True(copy.Person);
        Assert.True(copy.SubUnit);
        var back = copy.ToLegacy();
        Assert.False(back.BankruptcyEstate || back.Organisation || back.Person || back.SubUnit);
        Assert.False(new Immutable.PartyTypesAllowed(copy).ToLegacy().Person);

        var personOnly = new Immutable.PartyTypesAllowed(copy) { Person = true };

        Assert.True(personOnly.Person);
        Assert.False(personOnly.Organization);
        Assert.False(personOnly.BankruptcyEstate);
        Assert.False(personOnly.SubUnit);
    }

    [Fact]
    public void PartyTypesAllowed_SomeSet_AllowsOnlyThose()
    {
        var noneSet = new Immutable.PartyTypesAllowed
        {
            BankruptcyEstate = false,
            Organization = false,
            Person = false,
            SubUnit = false,
        };

        var copy = new Immutable.PartyTypesAllowed(noneSet) { Person = true };

        Assert.True(copy.Person);
        Assert.False(copy.BankruptcyEstate);
        Assert.False(copy.Organization);
        Assert.False(copy.SubUnit);
        Assert.True(copy.ToLegacy().Person);
        Assert.False(copy.ToLegacy().Organisation);

        var clearedAgain = new Immutable.PartyTypesAllowed(copy) { Person = false };

        Assert.True(clearedAgain.Organization);
        Assert.True(clearedAgain.Person);
        Assert.False(clearedAgain.ToLegacy().Person);
    }

    [Fact]
    public void CopyConstructor_WithAnInitializer_ChangesWhatItSets()
    {
        var original = new Immutable.Keyword { Word = "ord", Language = "nn" };

        var copy = new Immutable.Keyword(original) { Language = "en" };

        Assert.Equal("ord", copy.Word);
        Assert.Equal("en", copy.Language);
        Assert.Equal("en", copy.ToLegacy().Language);
        Assert.Equal("nn", original.ToLegacy().Language);
    }

    private static void CollectMirrors(object? value, List<object> mirrors)
    {
        if (value is null || value is string)
        {
            return;
        }

        if (value.GetType().Namespace == typeof(Immutable.DataType).Namespace && value is not IEnumerable)
        {
            mirrors.Add(value);
            foreach (var property in value.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public))
            {
                CollectMirrors(property.GetValue(value), mirrors);
            }
        }
        else if (value is IEnumerable items)
        {
            foreach (var item in items)
            {
                CollectMirrors(
                    item?.GetType() is { IsGenericType: true } t
                    && t.GetGenericTypeDefinition() == typeof(KeyValuePair<,>)
                        ? t.GetProperty("Value")!.GetValue(item)
                        : item,
                    mirrors
                );
            }
        }
    }
}
