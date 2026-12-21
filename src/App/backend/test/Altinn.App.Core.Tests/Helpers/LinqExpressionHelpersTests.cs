using System.Text.Json.Serialization;
using Altinn.App.Core.Helpers;

namespace Altinn.App.Core.Tests.Helpers;

public class LinqExpressionHelpersTests
{
    public class MyModel
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("age")]
        public int? Age { get; set; }

        public List<MyModel>? Children { get; set; }
    }

    [Fact]
    public void GetJsonPath_OneLevelDeep()
    {
        var propertyName = LinqExpressionHelpers.GetJsonPath<MyModel, string?>(m => m.Name);
        Assert.Equal("name", propertyName);
    }

    [Fact]
    public void GetJsonPath_TwoLevelsDeep()
    {
        var propertyName = LinqExpressionHelpers.GetJsonPath<MyModel, int?>(m => m.Children![0].Age);
        Assert.Equal("Children[0].age", propertyName);
    }

    [Fact()]
    public void GetJsonPath_TwoLevelsDeepUsingFirst()
    {
        var propertyName = LinqExpressionHelpers.GetJsonPath<MyModel, IEnumerable<int?>>(m =>
            m.Children!.Select(c => c.Age)
        );
        Assert.Equal("Children.age", propertyName);
    }

    [Fact]
    public void GetJsonPath_ManyLevelsDeep()
    {
        var propertyName = LinqExpressionHelpers.GetJsonPath<MyModel, IEnumerable<int?>>(m =>
            m.Children![0].Children![2].Children!.Select(c => c.Children![44].Age)
        );
        Assert.Equal("Children[0].Children[2].Children.Children[44].age", propertyName);
    }

    [Fact]
    public void GetJsonPath_IndexInVariable()
    {
        var index = 123;
        var propertyName = LinqExpressionHelpers.GetJsonPath<MyModel, int?>(m => m.Children![index].Age);
        Assert.Equal("Children[123].age", propertyName);
    }

    [Fact]
    public void GetJsonPath_IndexInSelectStatement()
    {
        var i = 134;
        var list = new List<string> { "a", "b", "c" };
        foreach (var (id, j) in list.Select((id, j) => (id, j)))
        {
            var propertyName = LinqExpressionHelpers.GetJsonPath<MyModel, int?>(m => m.Children![i].Children![j].Age);
            Assert.Equal($"Children[{i}].Children[{j}].age", propertyName);
        }
    }

    [Fact]
    public void GetJsonPath_IndexInVariableLoop()
    {
        for (var i = 0; i < 10; i++)
        {
            var index = i; // Needed to avoid "Access to modified closure" error
            var propertyName = LinqExpressionHelpers.GetJsonPath<MyModel, int?>(m => m.Children![index].Age);
            Assert.Equal($"Children[{index}].age", propertyName);
        }
    }

    [Fact]
    public void GetJsonPath_AritmeticExpression()
    {
        var list = new List<string> { "one", "two" };
        var propertyName = LinqExpressionHelpers.GetJsonPath<MyModel, int?>(m => m.Children![list.Count - 1].Age);
        Assert.Equal("Children[1].age", propertyName);
    }

    [Fact]
    public void GetJsonPath_AritmeticExpressionOnRecursiveModel()
    {
        var model = new MyModel
        {
            Children = new()
            {
                new() { Age = 3 },
                new() { Age = 4 },
            },
        };
        var propertyName = LinqExpressionHelpers.GetJsonPath<MyModel, int?>(m =>
            m.Children![model.Children.Count + 1].Age
        );
        Assert.Equal("Children[3].age", propertyName);
    }
}
