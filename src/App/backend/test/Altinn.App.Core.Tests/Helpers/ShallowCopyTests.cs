using System.Text.Json;
using Altinn.App.Core.Helpers;
using Altinn.Platform.Register.Enums;
using Altinn.Platform.Register.Models;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Tests.Helpers;

public class ShallowCopyTests
{
    [Fact]
    public void Of_Party_CopiesEverything_AndLeavesTheOriginalAlone()
    {
        var party = new Party
        {
            PartyId = 501337,
            PartyUuid = Guid.NewGuid(),
            PartyTypeName = PartyType.Person,
            SSN = "12345678901",
            Name = "Kari Nordmann",
            IsDeleted = true,
            Person = new Person { SSN = "12345678901", LastName = "Nordmann" },
            ChildParties = [new Party { PartyId = 501338 }],
        };
        string before = JsonSerializer.Serialize(party);

        Party copy = ShallowCopy.Of(party);

        Assert.NotSame(party, copy);
        Assert.Equal(before, JsonSerializer.Serialize(copy));

        copy.SSN = "123456*****";
        copy.Person = null;
        copy.ChildParties = [];

        Assert.Equal(before, JsonSerializer.Serialize(party));
    }

    [Fact]
    public void Of_Instance_CopiesEverything_AndLeavesTheOriginalAlone()
    {
        var instance = new Instance
        {
            Id = $"501337/{Guid.NewGuid()}",
            AppId = "ttd/app",
            Org = "ttd",
            InstanceOwner = new InstanceOwner { PartyId = "501337", PersonNumber = "12345678901" },
            Process = new ProcessState { CurrentTask = new ProcessElementInfo { ElementId = "Task_1" } },
            Status = new InstanceStatus { IsArchived = true },
            Data = [new DataElement { Id = Guid.NewGuid().ToString(), DataType = "model" }],
            DataValues = new Dictionary<string, string> { ["key"] = "value" },
            Created = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
            LastChangedBy = "1337",
        };
        string before = JsonSerializer.Serialize(instance);

        Instance copy = ShallowCopy.Of(instance);

        Assert.NotSame(instance, copy);
        Assert.Equal(before, JsonSerializer.Serialize(copy));

        copy.Id = "changed";
        copy.InstanceOwner = new InstanceOwner { PersonNumber = "123456*****" };
        copy.Data = [];

        Assert.Equal(before, JsonSerializer.Serialize(instance));
    }

    [Fact]
    public void Of_SharesTheMembersWithTheOriginal()
    {
        var instance = new Instance { InstanceOwner = new InstanceOwner(), Data = [new DataElement()] };

        Instance copy = ShallowCopy.Of(instance);

        Assert.Same(instance.InstanceOwner, copy.InstanceOwner);
        Assert.Same(instance.Data, copy.Data);
    }

    [Fact]
    public void Of_CopiesWhatPropertiesWithSettersDoNotCover()
    {
        var original = new DifficultObject
        {
            InitOnly = "init",
            Field = "field",
            Doubled = 4,
        };
        original.WithoutSetter.Add("item");
        original.SetHiddenState("hidden");

        DifficultObject copy = ShallowCopy.Of(original);

        Assert.NotSame(original, copy);
        Assert.Equal(original.SetByTheConstructor, copy.SetByTheConstructor);
        Assert.Equal(["item"], copy.WithoutSetter);
        Assert.Equal("init", copy.InitOnly);
        Assert.Equal("field", copy.Field);
        Assert.Equal("hidden", copy.GetHiddenState());
        Assert.Equal(8, copy.Doubled);
    }

    [Fact]
    public void Of_KeepsTheTypeAndStateOfASubclass()
    {
        DifficultObject original = new DifficultSubclass { Extra = "extra" };

        DifficultObject copy = ShallowCopy.Of(original);

        Assert.Equal("extra", Assert.IsType<DifficultSubclass>(copy).Extra);
    }

    // Holds state in ways that copying one property at a time can lose or change
    private class DifficultObject
    {
        private string? _hiddenState;
        private int _doubled;

        public string? Field;

        public Guid SetByTheConstructor { get; } = Guid.NewGuid();

        public List<string> WithoutSetter { get; } = [];

        public string? InitOnly { get; init; }

        public int Doubled
        {
            get => _doubled;
            set => _doubled = value * 2;
        }

        public void SetHiddenState(string value) => _hiddenState = value;

        public string? GetHiddenState() => _hiddenState;
    }

    private sealed class DifficultSubclass : DifficultObject
    {
        public string? Extra { get; init; }
    }
}
