using System.Text.Json;
using System.Text.Json.Serialization;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.SourceGenerator.Integration.Tests.Models;
using Xunit;
using DataType = Altinn.Platform.Storage.Interface.Models.DataType;

namespace Altinn.App.SourceGenerator.Integration.Tests.UnitTest;

/// <summary>
/// <see cref="Complaint"/> calculates values, a list and an object from what is in the form
/// </summary>
public class TestCalculatedProperties
{
    private static readonly DataType _dataType = new() { Id = "complaint" };

    private readonly Complaint _complaint = new()
    {
        Reference = "2026/17",
        Claimants =
        [
            new()
            {
                Role = "helper",
                Contact = new() { Email = "ola@example.com" },
            },
            new() { Role = "owner", Name = "Kari" },
        ],
    };

    private IFormDataWrapper CreateWrapper(bool reflection) =>
        reflection
            ? new ReflectionFormDataWrapper(_complaint, _dataType)
            : new Altinn_App_SourceGenerator_Integration_Tests_Models_ComplaintFormDataWrapper(_complaint, _dataType);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CanBeRead(bool reflection)
    {
        var wrapper = CreateWrapper(reflection);

        Assert.Equal("2026/17 from 2", wrapper.Get("title", []));
        Assert.Equal("2026/17", wrapper.Get("alias", []));
        // The number that the API writes
        Assert.Equal(2, ExpressionValue.FromObject(wrapper.Get("stage", [])).Number);
        Assert.Equal(true, wrapper.Get("claimants.isOwner", [1]));
        Assert.Equal(true, wrapper.Get("claimants.contact.hasEmail", [0]));
        Assert.Equal(["claimants[0].isOwner", "claimants[1].isOwner"], wrapper.GetResolvedKeys("claimants.isOwner"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhatTheApiLeavesOut_CannotBeRead(bool reflection)
    {
        var wrapper = CreateWrapper(reflection);

        Assert.Null(wrapper.Get("internal"));
        Assert.Empty(wrapper.GetResolvedKeys("internal"));

        Assert.True(wrapper.Set("onlyRead", "from the form"));
        Assert.Equal("from the form", _complaint.OnlyRead);
        Assert.Null(wrapper.Get("onlyRead"));
    }

    [Theory]
    [InlineData(true, "title")]
    [InlineData(false, "title")]
    [InlineData(true, "alias")]
    [InlineData(false, "alias")]
    [InlineData(true, "claimants[0].isOwner")]
    [InlineData(false, "claimants[0].isOwner")]
    [InlineData(true, "owners")]
    [InlineData(false, "owners")]
    [InlineData(true, "owners[0]")]
    [InlineData(false, "owners[0]")]
    [InlineData(true, "owners[0].name")]
    [InlineData(false, "owners[0].name")]
    [InlineData(true, "firstContact")]
    [InlineData(false, "firstContact")]
    [InlineData(true, "firstContact.email")]
    [InlineData(false, "firstContact.email")]
    public void CannotBeSetOrCleared(bool reflection, string path)
    {
        var wrapper = CreateWrapper(reflection);
        var before = JsonSerializer.Serialize(_complaint);

        Assert.False(wrapper.Set(path, "changed"));
        Assert.False(wrapper.AddRow(path, "changed"));
        wrapper.RemoveField(path);

        Assert.Equal(before, JsonSerializer.Serialize(_complaint));
    }

    private class Base
    {
        [JsonInclude]
        public virtual string? Alias { get; protected set; }

        [JsonIgnore]
        public virtual string? Phone { get; set; }
    }

    private sealed class Derived : Base
    {
        public string? Kept { get; set; }

        public override string? Alias
        {
            get => Kept;
            protected set => Kept = value;
        }

        public override string? Phone { get; set; }
    }

    [Fact]
    public void AttributesOfAnOverriddenProperty_DoNotCount()
    {
        var model = new Derived { Kept = "answer", Phone = "12345678" };
        var wrapper = new ReflectionFormDataWrapper(model, _dataType);

        wrapper.RemoveField("alias");

        Assert.Equal("answer", model.Kept);
        Assert.Equal("12345678", wrapper.Get("phone"));
    }
}
