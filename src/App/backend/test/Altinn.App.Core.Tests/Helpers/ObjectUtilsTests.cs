using Altinn.App.Core.Helpers;

namespace Altinn.App.Core.Tests.Helpers;

public class ObjectUtilsTests
{
    public class TestClass
    {
        public Guid AltinnRowId { get; set; }

        public string? StringValue { get; set; }

        public decimal Decimal { get; set; }

        public decimal? NullableDecimal { get; set; }

        public DateTime? DateTime { get; set; }

        public TestClass? Child { get; set; }

        public List<TestClass>? Children { get; set; }
    }

    [Fact]
    public void TestSimple()
    {
        var test = new TestClass();
        Assert.Null(test.Children);

        ObjectUtils.InitializeAltinnRowId(test);
        ObjectUtils.PrepareModelForXmlStorage(test);

        Assert.Empty(test.Children!);
    }

    [Fact]
    public void TestSimpleStringInitialized()
    {
        var test = new TestClass() { StringValue = "some" };
        Assert.Null(test.Children);

        ObjectUtils.InitializeAltinnRowId(test);
        ObjectUtils.PrepareModelForXmlStorage(test);

        Assert.Empty(test.Children!);
        Assert.Equal("some", test.StringValue);
    }

    [Fact]
    public void TestSimpleListInitialized()
    {
        var test = new TestClass() { Children = new() };
        Assert.Empty(test.Children);

        ObjectUtils.InitializeAltinnRowId(test);

        Assert.Empty(test.Children);
    }

    [Fact]
    public void TestMultipleLevelsInitialized()
    {
        var test = new TestClass()
        {
            Child = new TestClass()
            {
                Child = new TestClass()
                {
                    Child = new TestClass() { Children = new() { new TestClass() { Child = new TestClass() } } },
                },
            },
        };
        Assert.Null(test.Children);
        Assert.Null(test.Child.Children);
        Assert.Null(test.Child.Child.Children);
        var subChild = Assert.Single(test.Child.Child.Child.Children);
        Assert.Null(subChild.Children);
        Assert.NotNull(subChild.Child);
        Assert.Null(subChild.Child!.Children);

        // Act
        ObjectUtils.InitializeAltinnRowId(test);
        ObjectUtils.PrepareModelForXmlStorage(test);

        // Assert
        Assert.Empty(test.Children!);
        Assert.Empty(test.Child.Children!);
        Assert.Empty(test.Child.Child.Children!);
        subChild = Assert.Single(test.Child.Child.Child.Children);
        Assert.Empty(subChild.Children!);
        Assert.NotNull(subChild.Child);
        Assert.Empty(subChild.Child!.Children!);
    }

    [Fact]
    public void TestGuidInitialized()
    {
        var dateTime = DateTime.Parse("2021-01-01");
        var test = new TestClass()
        {
            Child = new(),
            Children = new List<TestClass>() { new TestClass(), new TestClass() },
            DateTime = dateTime,
            NullableDecimal = 1.1m,
            Decimal = 2.2m,
        };
        Assert.Equal(Guid.Empty, test.AltinnRowId);
        Assert.Equal(Guid.Empty, test.Child.AltinnRowId);
        Assert.All(test.Children, c => Assert.Equal(Guid.Empty, c.AltinnRowId));

        ObjectUtils.InitializeAltinnRowId(test);

        Assert.NotEqual(Guid.Empty, test.AltinnRowId);
        Assert.NotEqual(Guid.Empty, test.Child.AltinnRowId);
        Assert.All(test.Children, c => Assert.NotEqual(Guid.Empty, c.AltinnRowId));
        Assert.Equal(dateTime, test.DateTime);
        Assert.Equal(1.1m, test.NullableDecimal);
        Assert.Equal(2.2m, test.Decimal);

        ObjectUtils.RemoveAltinnRowId(test);

        Assert.Equal(Guid.Empty, test.AltinnRowId);
        Assert.Equal(Guid.Empty, test.Child.AltinnRowId);
        Assert.All(test.Children, c => Assert.Equal(Guid.Empty, c.AltinnRowId));
    }

    [Fact]
    public void TestRemoveAltinnRowId()
    {
        var test = new TestClass()
        {
            AltinnRowId = Guid.NewGuid(),
            Child = new()
            {
                AltinnRowId = Guid.NewGuid(),
                Child = new()
                {
                    AltinnRowId = Guid.NewGuid(),
                    Children = new()
                    {
                        new TestClass()
                        {
                            AltinnRowId = Guid.NewGuid(),
                            Child = new() { AltinnRowId = Guid.NewGuid() },
                        },
                    },
                },
            },
        };
        Assert.NotEqual(Guid.Empty, test.AltinnRowId);
        Assert.NotEqual(Guid.Empty, test.Child.AltinnRowId);
        Assert.NotEqual(Guid.Empty, test.Child.Child.AltinnRowId);
        Assert.NotEqual(Guid.Empty, Assert.Single(test.Child.Child.Children).AltinnRowId);
        Assert.NotEqual(Guid.Empty, Assert.Single(test.Child.Child.Children).Child!.AltinnRowId);

        ObjectUtils.RemoveAltinnRowId(test);

        Assert.Equal(Guid.Empty, test.AltinnRowId);
        Assert.Equal(Guid.Empty, test.Child.AltinnRowId);
        Assert.Equal(Guid.Empty, test.Child.Child.AltinnRowId);
        Assert.Equal(Guid.Empty, Assert.Single(test.Child.Child.Children).AltinnRowId);
        Assert.Equal(Guid.Empty, Assert.Single(test.Child.Child.Children).Child!.AltinnRowId);

        ObjectUtils.InitializeAltinnRowId(test);

        Assert.NotEqual(Guid.Empty, test.AltinnRowId);
        Assert.NotEqual(Guid.Empty, test.Child.AltinnRowId);
        Assert.NotEqual(Guid.Empty, test.Child.Child.AltinnRowId);
        Assert.NotEqual(Guid.Empty, Assert.Single(test.Child.Child.Children).AltinnRowId);
        Assert.NotEqual(Guid.Empty, Assert.Single(test.Child.Child.Children).Child!.AltinnRowId);
    }

    [Fact]
    public void TestRemoveAltinnRowIdWithNulls()
    {
        var test = new TestClass()
        {
            AltinnRowId = Guid.NewGuid(),
            Child = new()
            {
                AltinnRowId = Guid.NewGuid(),
                Child = new()
                {
                    AltinnRowId = Guid.NewGuid(),
                    Children = new()
                    {
                        new TestClass()
                        {
                            AltinnRowId = Guid.NewGuid(),
                            Child = new() { AltinnRowId = Guid.NewGuid() },
                        },
                        null!,
                    },
                },
            },
        };
        Assert.NotEqual(Guid.Empty, test.AltinnRowId);
        Assert.NotEqual(Guid.Empty, test.Child.AltinnRowId);
        Assert.NotEqual(Guid.Empty, test.Child.Child.AltinnRowId);
        Assert.Equal(2, test.Child.Child.Children!.Count);
        Assert.NotEqual(Guid.Empty, Assert.Single(test.Child.Child.Children, d => d != null)!.AltinnRowId);
        Assert.Single(test.Child.Child.Children, d => d == null);

        ObjectUtils.RemoveAltinnRowId(test);

        Assert.Equal(Guid.Empty, test.AltinnRowId);
        Assert.Equal(Guid.Empty, test.Child.AltinnRowId);
        Assert.Equal(Guid.Empty, test.Child.Child.AltinnRowId);
        Assert.Equal(2, test.Child.Child.Children!.Count);
        Assert.Equal(Guid.Empty, Assert.Single(test.Child.Child.Children, d => d != null)!.AltinnRowId);
        Assert.Single(test.Child.Child.Children, d => d == null);

        ObjectUtils.InitializeAltinnRowId(test);

        Assert.NotEqual(Guid.Empty, test.AltinnRowId);
        Assert.NotEqual(Guid.Empty, test.Child.AltinnRowId);
        Assert.NotEqual(Guid.Empty, test.Child.Child.AltinnRowId);
        Assert.Equal(2, test.Child.Child.Children!.Count);
        Assert.NotEqual(Guid.Empty, Assert.Single(test.Child.Child.Children, d => d != null)!.AltinnRowId);
        Assert.Single(test.Child.Child.Children, d => d == null);
    }

    [Fact]
    public void TestInitializeRowIdWithNulls()
    {
        var test = new TestClass()
        {
            AltinnRowId = Guid.Empty,
            Child = new()
            {
                AltinnRowId = Guid.Empty,
                Child = new()
                {
                    AltinnRowId = Guid.Empty,
                    Children = new()
                    {
                        new TestClass()
                        {
                            AltinnRowId = Guid.Empty,
                            Child = new() { AltinnRowId = Guid.Empty },
                        },
                        null!,
                    },
                },
            },
        };
        Assert.Equal(Guid.Empty, test.AltinnRowId);
        Assert.Equal(Guid.Empty, test.Child.AltinnRowId);
        Assert.Equal(Guid.Empty, test.Child.Child.AltinnRowId);
        Assert.Equal(2, test.Child.Child.Children!.Count);
        Assert.Equal(Guid.Empty, Assert.Single(test.Child.Child.Children, d => d != null)!.AltinnRowId);
        Assert.Single(test.Child.Child.Children, d => d == null);

        ObjectUtils.InitializeAltinnRowId(test);

        Assert.NotEqual(Guid.Empty, test.AltinnRowId);
        Assert.NotEqual(Guid.Empty, test.Child.AltinnRowId);
        Assert.NotEqual(Guid.Empty, test.Child.Child.AltinnRowId);
        Assert.Equal(2, test.Child.Child.Children!.Count);
        Assert.NotEqual(Guid.Empty, Assert.Single(test.Child.Child.Children, d => d != null)!.AltinnRowId);
        Assert.Single(test.Child.Child.Children, d => d == null);

        ObjectUtils.RemoveAltinnRowId(test);

        Assert.Equal(Guid.Empty, test.AltinnRowId);
        Assert.Equal(Guid.Empty, test.Child.AltinnRowId);
        Assert.Equal(Guid.Empty, test.Child.Child.AltinnRowId);
        Assert.Equal(2, test.Child.Child.Children!.Count);
        Assert.Equal(Guid.Empty, Assert.Single(test.Child.Child.Children, d => d != null)!.AltinnRowId);
        Assert.Single(test.Child.Child.Children, d => d == null);
    }

    private sealed class ReplaceTestClass
    {
        public string? Value { get; set; }

        public string ReadOnlyValue => "old";

        public string this[int index] => "old";

        public List<string>? Values { get; set; }

        public List<List<string>>? NestedValues { get; set; }

        public List<ReplaceTestClass>? Children { get; set; }
    }

    [Fact]
    public void TestReplaceStringValues()
    {
        var test = new ReplaceTestClass
        {
            Values = ["old", "other"],
            NestedValues =
            [
                ["old", "other"],
            ],
            Children = [new ReplaceTestClass { Value = "old" }],
        };

        ObjectUtils.ReplaceStringValues(test, new Dictionary<string, string> { ["old"] = "new" });

        Assert.Equal(["new", "other"], test.Values);
        Assert.Equal(["new", "other"], test.NestedValues[0]);
        Assert.Equal("new", test.Children[0].Value);
        Assert.Equal("old", test.ReadOnlyValue);
    }
}
