using System.Collections.Immutable;
using Altinn.App.Core.Models.Immutable;
using Altinn.App.Core.Models.Immutable.Utils;

namespace Altinn.App.Core.Tests.Models;

public class ImmutableCollectionGuardTests
{
    [Fact]
    public void NotDefault_returns_an_initialized_array()
    {
        ImmutableArray<int> empty = [];
        ImmutableArray<int> values = [1, 2];

        Assert.Equal(empty, ImmutableCollectionGuard.NotDefault(empty));
        Assert.Equal(values, ImmutableCollectionGuard.NotDefault(values));
    }

    [Fact]
    public void NotDefault_throws_for_a_default_array_naming_the_property()
    {
        var exception = Assert.Throws<ArgumentException>(() => new Holder { Items = default });

        Assert.Equal(nameof(Holder.Items), exception.ParamName);
    }

    [Fact]
    public void NotNull_returns_the_value()
    {
        var value = new List<int>();

        Assert.Same(value, ImmutableCollectionGuard.NotNull(value));
    }

    [Fact]
    public void NotNull_throws_for_null_naming_the_property()
    {
        var exception = Assert.Throws<ArgumentNullException>(() => new Holder { Names = null! });

        Assert.Equal(nameof(Holder.Names), exception.ParamName);
    }

    [Fact]
    public void Properties_that_are_not_set_keep_their_initial_values()
    {
        var holder = new Holder();

        Assert.Empty(holder.Items);
        Assert.Empty(holder.Names);
    }

    private sealed class Holder
    {
        public ImmutableArray<int> Items
        {
            get;
            init => field = ImmutableCollectionGuard.NotDefault(value);
        } = [];

        public ImmutableOrderedDictionary<string, string> Names
        {
            get;
            init => field = ImmutableCollectionGuard.NotNull(value);
        } = ImmutableOrderedDictionary<string, string>.Empty;
    }
}
