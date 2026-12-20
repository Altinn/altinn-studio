using System;
using Altinn.Studio.DataModeling.Converter.Csharp;
using Xunit;

namespace DataModeling.Tests;

public class DataModelGeneratorOptionsTests
{
    [Theory]
    [InlineData(0, false, false)]
    [InlineData(1, true, false)]
    [InlineData(2, true, true)]
    // A version from a later Designer gets the latest options this Designer knows.
    [InlineData(3, true, true)]
    public void FromVersionNumber_GivesTheOptionsOfTheVersion(
        int version,
        bool useNullableReferenceTypes,
        bool enforceRequiredReferenceTypes
    )
    {
        DataModelGeneratorOptions options = DataModelGeneratorOptions.FromVersionNumber(version);

        Assert.Equal(useNullableReferenceTypes, options.UseNullableReferenceTypes);
        Assert.Equal(enforceRequiredReferenceTypes, options.EnforceRequiredReferenceTypes);
        // Version 2 also brings DateOnly and nullable value type attributes.
        Assert.Equal(enforceRequiredReferenceTypes, options.UseDateOnlyForDates);
        Assert.Equal(enforceRequiredReferenceTypes, options.UseNullableValueTypeAttributes);
    }

    [Fact]
    public void FromVersionNumber_NegativeVersion_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DataModelGeneratorOptions.FromVersionNumber(-1));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void VersionWithoutVersionSetting_FollowsUseNullableReferenceTypes(
        bool useNullableReferenceTypes,
        int version
    )
    {
        Assert.Equal(version, DataModelGeneratorOptions.VersionWithoutVersionSetting(useNullableReferenceTypes));
    }
}
