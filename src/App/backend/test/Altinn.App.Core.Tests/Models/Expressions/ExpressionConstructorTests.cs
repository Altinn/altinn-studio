using Altinn.App.Core.Models.Expressions;

namespace Altinn.App.Core.Tests.Models.Expressions;

public class ExpressionConstructorTests
{
    [Fact]
    public void A_list_of_arguments_is_copied()
    {
        List<Expression> args = [new("2026-12-30"), new("dd.MM.yyyy")];

        var expression = new Expression(ExpressionFunction.formatDate, args);
        args.Clear();

        Assert.Equal(2, expression.Args.Length);
        Assert.Equal("dd.MM.yyyy", expression.Args[1].ValueUnion.String);
    }

    [Fact]
    public void A_collection_expression_uses_the_immutable_array_constructor()
    {
        // Compiles without ambiguity between the List and the ImmutableArray constructor
        var expression = new Expression(ExpressionFunction.formatDate, [new("2026-12-30"), new("dd.MM.yyyy")]);

        Assert.Equal(2, expression.Args.Length);
    }

    [Fact]
    public void A_null_list_is_rejected()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new Expression(ExpressionFunction.formatDate, (List<Expression>)null!)
        );
    }
}
