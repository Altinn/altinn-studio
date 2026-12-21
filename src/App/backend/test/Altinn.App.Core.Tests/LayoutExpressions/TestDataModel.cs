using System.Text.Json;
using System.Text.Json.Serialization;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Helpers.DataModel;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Tests.LayoutExpressions.TestUtilities;
using Newtonsoft.Json;
using JsonSerializer = System.Text.Json.JsonSerializer;

namespace Altinn.App.Core.Tests.LayoutExpressions;

public class TestDataModel
{
    [Fact]
    public void TestSimpleGet()
    {
        var model = new Model { Name = new() { Value = "myValue" } };
        var modelHelper = new ReflectionFormDataWrapper(model, null!);
        Assert.Null(modelHelper.Get("does.not.exist"));
        Assert.Equal(model.Name.Value, modelHelper.Get("name.value"));
        Assert.Equal(model.Name.Value, modelHelper.Get(modelHelper.AddIndexToPath("name.value", [1, 2, 3])));
    }

    [Fact]
    public void AttributeNoAttributeCaseSensitive()
    {
        var model = new Model { NoAttribute = "asdfsf559" };
        var modelHelper = new ReflectionFormDataWrapper(model, null!);
        // data model lookup is case sensitive
        Assert.Null(modelHelper.Get("NOATTRIBUTE"));
        Assert.Null(modelHelper.Get("noAttribute"));
        Assert.Equal("asdfsf559", modelHelper.Get("NoAttribute"));
    }

    [Fact]
    public void NewtonsoftAttributeWorks()
    {
        var modelHelper = new ReflectionFormDataWrapper(new Model { OnlyNewtonsoft = "asdfsf559" }, null!);
        // Attribute should win over property when set
        Assert.Null(modelHelper.Get("OnlyNewtonsoft"));
        Assert.Null(modelHelper.Get("ONlyNewtonsoft"));
        Assert.Equal("asdfsf559", modelHelper.Get("onlyNewtonsoft"));
    }

    [Fact]
    public void SystemTextJsonAttributeWorks()
    {
        var modelHelper = new ReflectionFormDataWrapper(new Model { OnlySystemTextJson = "asdfsf559" }, null!);
        // Attribute should win over property when set
        Assert.Null(modelHelper.Get("OnlySystemTextJson"));
        Assert.Null(modelHelper.Get("onlysystemtextjson"));
        Assert.Equal("asdfsf559", modelHelper.Get("onlySystemTextJson"));
    }

    [Fact]
    public void RecursiveLookup()
    {
        var model = new Model
        {
            Friends = new List<Friend>
            {
                new()
                {
                    Name = new() { Value = "Donald Duck" },
                    Age = 123,
                },
                new() { Name = new() { Value = "Dolly Duck" } },
            },
        };
        var modelHelper = new ReflectionFormDataWrapper(model, null!);
        Assert.Null(modelHelper.Get("friends.name.value"));
        Assert.Equal("Donald Duck", modelHelper.Get("friends[0].name.value"));
        Assert.Equal("Donald Duck", modelHelper.Get("friends.name.value", [0]));
        Assert.Equal(123M, modelHelper.Get("friends[0].age"));
        Assert.Equal(123M, modelHelper.Get("friends.age", [0]));
        Assert.Equal("Dolly Duck", modelHelper.Get("friends[1].name.value"));
        Assert.Equal("Dolly Duck", modelHelper.Get("friends.name.value", [1]));

        // Run the same tests with JsonDataModel
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(model));
        var jsonModelHelper = new ReflectionFormDataWrapper(
            DynamicClassBuilder.DataObjectFromJsonDocument(doc.RootElement),
            null!
        );
        Assert.Null(jsonModelHelper.Get("friends.name.value"));
        Assert.Equal("Donald Duck", jsonModelHelper.Get("friends[0].name.value"));
        Assert.Equal("Donald Duck", jsonModelHelper.Get("friends.name.value", [0]));
        Assert.Equal(123D, jsonModelHelper.Get("friends[0].age"));
        Assert.Equal(123D, jsonModelHelper.Get("friends.age", [0]));
        Assert.Equal("Dolly Duck", jsonModelHelper.Get("friends[1].name.value"));
        Assert.Equal("Dolly Duck", jsonModelHelper.Get("friends.name.value", [1]));
    }

    [Fact]
    public void DoubleRecursiveLookup()
    {
        var model = new Model
        {
            Friends = new List<Friend>
            {
                new()
                {
                    Name = new() { Value = "Donald Duck" },
                    Age = 123,
                    Friends = new List<Friend>
                    {
                        new()
                        {
                            Name = new() { Value = "Onkel Skrue" },
                            Age = 2022,
                            Friends = new List<Friend>
                            {
                                new()
                                {
                                    Name = new() { Value = "LykkeTiøringen" },
                                    Age = 23,
                                },
                                new()
                                {
                                    Name = new() { Value = "Madam mim" },
                                    Age = 23,
                                },
                            },
                        },
                    },
                },
                new()
                {
                    Name = new() { Value = "Dolly Duck" },
                    Friends = new List<Friend>
                    {
                        new()
                        {
                            Name = new() { Value = "Onkel Skrue" },
                            Age = 2022,
                            Friends = new List<Friend>()
                            {
                                new()
                                {
                                    Name = new() { Value = "LykkeTiøringen" },
                                    Age = 23,
                                },
                                new()
                                {
                                    Name = new() { Value = "Madam mim" },
                                    Age = 23,
                                },
                            },
                        },
                    },
                },
            },
        };

        var modelHelper = new ReflectionFormDataWrapper(model, null!);
        Assert.Equal("Onkel Skrue", modelHelper.Get("friends[1].friends[0].name.value"));
        Assert.Null(modelHelper.Get("friends[1].friends.name.value", [0, 0]));
        // context indexes should not be used after literal index is used
        Assert.Null(modelHelper.Get("friends[1].friends.name.value", [1, 0]));
        Assert.Null(modelHelper.Get("friends[1].friends.name.value", [1]));
        Assert.Equal("Onkel Skrue", modelHelper.Get("friends.friends[0].name.value", [1, 4, 5, 7]));
        Assert.Equal(1, modelHelper.GetRowCount("friends[1].friends", Array.Empty<int>()));
        Assert.Equal(1, modelHelper.GetRowCount("friends.friends", [1]));
        Assert.Null(modelHelper.GetRowCount("friends[1].friends.friends", [1, 0, 0]));
        Assert.Equal(2, modelHelper.GetRowCount("friends[1].friends[0].friends", [1, 0, 0]));
        Assert.Equal(2, modelHelper.GetRowCount("friends.friends.friends", [1, 0]));
        Assert.Equal(1, modelHelper.GetRowCount("friends.friends", [1]));

        // Run the same tests with JsonDataModel
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(model));
        var jsonModelHelper = new ReflectionFormDataWrapper(
            DynamicClassBuilder.DataObjectFromJsonDocument(doc.RootElement),
            null!
        );
        Assert.Equal("Onkel Skrue", jsonModelHelper.Get("friends[1].friends[0].name.value"));
        Assert.Null(jsonModelHelper.Get("friends[1].friends.name.value", [0, 0]));
        // context indexes should not be used after literal index is used
        Assert.Null(jsonModelHelper.Get("friends[1].friends.name.value", [1, 0]));
        Assert.Null(jsonModelHelper.Get("friends[1].friends.name.value", [1]));
        Assert.Equal("Onkel Skrue", jsonModelHelper.Get("friends.friends[0].name.value", [1, 4, 5, 7]));
        Assert.Equal(1, jsonModelHelper.GetRowCount("friends[1].friends", Array.Empty<int>()));
        Assert.Equal(1, jsonModelHelper.GetRowCount("friends.friends", [1]));
        Assert.Null(jsonModelHelper.GetRowCount("friends[1].friends.friends", [1, 0, 0]));
        Assert.Equal(2, jsonModelHelper.GetRowCount("friends[1].friends[0].friends", [1, 0, 0]));
        Assert.Equal(2, jsonModelHelper.GetRowCount("friends.friends.friends", [1, 0]));
        Assert.Equal(1, jsonModelHelper.GetRowCount("friends.friends", [1]));
    }

    [Fact]
    public void TestRemoveFields()
    {
        var model = new Model()
        {
            Id = 2,
            Name = new() { Value = "Ivar" },
            Friends = new List<Friend>
            {
                new()
                {
                    Name = new() { Value = "Første venn" },
                    Age = 1235,
                    Friends = new List<Friend>
                    {
                        new()
                        {
                            Name = new() { Value = "Første venn sin venn" },
                            Age = 233,
                        },
                    },
                },
            },
        };
        var modelHelper = new ReflectionFormDataWrapper(model, null!);
        Assert.Equal(2, model.Id);
        modelHelper.RemoveField("id");
        // A non-nullable value type gets the value it has in a new object, here from its property initializer
        Assert.Equal(123, model.Id);

        Assert.Equal("Ivar", model.Name.Value);
        modelHelper.RemoveField("name");
        Assert.Null(model.Name);

        Assert.Equal("Første venn", model.Friends.First().Name!.Value);
        modelHelper.RemoveField("friends[0].name.value");
        Assert.Null(model.Friends.First().Name!.Value);
        modelHelper.RemoveField("friends[0].name");
        Assert.Null(model.Friends.First().Name);
        Assert.Equal(1235, model.Friends.First().Age);

        Assert.Equal(233, model.Friends.First().Friends!.First().Age);
        modelHelper.RemoveField("friends[0].friends");
        Assert.Null(model.Friends.First().Friends);
    }

    [Fact]
    public void TestRemoveRows()
    {
        var model = new Model()
        {
            Id = 2,
            Name = new() { Value = "Per" },
            Friends = new List<Friend>
            {
                new()
                {
                    Name = new() { Value = "Første venn" },
                    Age = 1235,
                    Friends = new List<Friend>
                    {
                        new()
                        {
                            Name = new() { Value = "Første venn sin første venn" },
                            Age = 233,
                        },
                        new()
                        {
                            Name = new() { Value = "Første venn sin andre venn" },
                            Age = 233,
                        },
                        new()
                        {
                            Name = new() { Value = "Første venn sin tredje venn" },
                            Age = 233,
                        },
                    },
                },
                new()
                {
                    Name = new() { Value = "Andre venn" },
                    Age = 1235,
                    Friends = new List<Friend>
                    {
                        new()
                        {
                            Name = new() { Value = "Andre venn sin venn" },
                            Age = 233,
                        },
                    },
                },
                new()
                {
                    Name = new() { Value = "Tredje venn" },
                    Age = 1235,
                    Friends = new List<Friend>
                    {
                        new()
                        {
                            Name = new() { Value = "Tredje venn sin venn" },
                            Age = 233,
                        },
                    },
                },
            },
        };
        var serializedModel = JsonSerializer.Serialize(model);

        var model2 = JsonSerializer.Deserialize<Model>(serializedModel)!;
        var modelHelper2 = new ReflectionFormDataWrapper(model2, null!);

        modelHelper2.RemoveField("friends[0].friends[0]");
        Assert.Equal(2, model2.Friends![0].Friends!.Count);
        Assert.Equal("Første venn sin andre venn", model2.Friends[0].Friends![0].Name!.Value);

        modelHelper2.RemoveField("friends[1]");
        Assert.Equal(2, model2.Friends.Count);
        Assert.Equal("Tredje venn", model2.Friends[1].Name!.Value);
    }

    [Fact]
    public void TestErrorCases()
    {
        var modelHelper = new ReflectionFormDataWrapper(
            new Model()
            {
                Id = 3,
                Friends = new List<Friend>() { new() { Name = new() { Value = "Ole" } } },
            },
            null!
        );
        Assert.Null(modelHelper.Get("."));
        Assert.Equal("Ole", Assert.IsType<Friend>(modelHelper.Get("friends[0]")).Name?.Value);
        Assert.Null(modelHelper.Get("friends[3]"));

        Assert.Null(modelHelper.AddIndexToPath("tull.sd", [2]));

        var exception = Assert.ThrowsAny<DataModelException>(() => modelHelper.AddIndexToPath("id[4]", [6]));
        Assert.Equal("Index on non indexable property", exception.Message);
    }

    [Fact]
    public void TestAddIndexes()
    {
        var modelHelper = new ReflectionFormDataWrapper(
            new Model
            {
                Id = 3,
                Friends = new List<Friend>() { new() { Name = new() { Value = "Ole" } } },
            },
            null!
        );

        // Plain add indexes
        Assert.Equal("friends[0].friends[1].name", modelHelper.AddIndexToPath("friends.friends.name", [0, 1]));

        // Ignore extra indexes
        Assert.Equal("friends[0].friends[1]", modelHelper.AddIndexToPath("friends.friends", [0, 1, 4, 6]));

        // Add empty when too few indexes
        Assert.Null(modelHelper.AddIndexToPath("friends.friends.friends", [0]));

        // Don't add indexes if they are specified in input
        Assert.Equal("friends[3]", modelHelper.AddIndexToPath("friends[3]", [0]));

        // First index (and remaining) is ignored if first is explicit
        Assert.Null(modelHelper.AddIndexToPath("friends[0].friends.friends", [2, 3]));

        // After we have used one index from context, we still respect explicit indexes
        Assert.Equal("friends[10].friends[4].name", modelHelper.AddIndexToPath("friends.friends[4].name", [10, 10]));
    }

    [Fact]
    public void AddIndexes_WhenGivenIndexOnNonIndexableProperty_ThrowsError()
    {
        var modelHelper = new ReflectionFormDataWrapper(new Model { Id = 3 }, null!);

        // Throws because id is not indexable
        var exception = Assert.ThrowsAny<DataModelException>(() => modelHelper.AddIndexToPath("id[0]", [1, 2, 3]));
        Assert.Equal("Index on non indexable property", exception.Message);
    }

    [Fact]
    public void RemoveField_WhenValueDoesNotExist_DoNothing()
    {
        var modelHelper = new ReflectionFormDataWrapper(new Model(), null!);

        // real fields works, no error
        modelHelper.RemoveField("id");

        // non-existent-fields works, no error
        modelHelper.RemoveField("doesNotExist");

        // non-existent-fields in subfield works, no error
        modelHelper.RemoveField("friends.doesNotExist");

        // non-existent-fields in subfield works, no error
        modelHelper.RemoveField("friends[0].doesNotExist");
    }
}

public class Model
{
    [JsonProperty("id")]
    [JsonPropertyName("id")]
    public int Id { get; set; } = 123;

    [JsonProperty("name")]
    [JsonPropertyName("name")]
    public Name? Name { get; set; }

    public string? NoAttribute { get; set; }

    [JsonProperty("onlyNewtonsoft")]
    public string? OnlyNewtonsoft { get; set; }

    [JsonPropertyName("onlySystemTextJson")]
    public string? OnlySystemTextJson { get; set; }

    [JsonProperty("newtonsoftWrongName")]
    public string? DifferentName { get; set; }

    [JsonProperty("friends")]
    [JsonPropertyName("friends")]
    public IList<Friend>? Friends { get; set; }
}

public class Name
{
    [JsonProperty("value")]
    [JsonPropertyName("value")]
    public string? Value { get; set; }
}

public class Friend
{
    [JsonProperty("name")]
    [JsonPropertyName("name")]
    public Name? Name { get; set; }

    [JsonProperty("age")]
    [JsonPropertyName("age")]
    public decimal? Age { get; set; }

    // Infinite recursion. Simple way for testing
    [JsonProperty("friends")]
    [JsonPropertyName("friends")]
    public IList<Friend>? Friends { get; set; }
}
