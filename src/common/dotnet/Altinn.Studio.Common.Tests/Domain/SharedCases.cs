using System;
using System.IO;
using System.Text.Json;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain;

/// <summary>Cases in src/common/domain-tests, which the Go domain model is checked against too.</summary>
internal static class SharedCases
{
    public static TheoryData<string, bool> Read(string name)
    {
        using JsonDocument document = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "DomainTests", name))
        );
        var cases = new TheoryData<string, bool>();
        foreach (JsonElement value in document.RootElement.GetProperty("valid").EnumerateArray())
        {
            cases.Add(value.GetString()!, true);
        }

        foreach (JsonElement value in document.RootElement.GetProperty("invalid").EnumerateArray())
        {
            cases.Add(value.GetString()!, false);
        }

        return cases;
    }
}
