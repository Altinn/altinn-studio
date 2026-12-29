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
