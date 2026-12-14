using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Altinn.Platform.Storage.Helpers;
using Xunit;

namespace Altinn.Platform.Storage.UnitTest.HelperTests;

public class MemoryCachePrefixesTests
{
    [Fact]
    public void Prefixes_AreNotTheStartOfOneAnother()
    {
        List<(string Name, string Value)> prefixes = typeof(MemoryCachePrefixes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (field.Name, (string)field.GetRawConstantValue()!))
            .ToList();

        List<string> collisions = [];
        foreach ((string name, string value) in prefixes)
        {
            foreach ((string otherName, string otherValue) in prefixes)
            {
                if (name != otherName && otherValue.StartsWith(value, StringComparison.Ordinal))
                {
                    collisions.Add(
                        $"{otherName} (\"{otherValue}\") starts with {name} (\"{value}\")"
                    );
                }
            }
        }

        Assert.NotEmpty(prefixes);
        Assert.Empty(collisions);
    }
}
