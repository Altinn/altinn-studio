using System.Text.Json;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Tests.LayoutExpressions.TestUtilities;
using Altinn.Platform.Storage.Interface.Models;
using Moq;

namespace Altinn.App.Core.Tests.LayoutExpressions.ExpressionEvaluatorTests;

public class ViewerTimeTests
{
    [Theory]
    [InlineData("""["formatDate", "2026-12-25T23:30:00Z", "dd.MM.yyyy HH:mm"]""", "26.12.2026 00:30")]
    [InlineData("""["formatDate", "2026-06-10T22:00:00Z", "dd.MM.yyyy HH:mm"]""", "11.06.2026 00:00")]
    [InlineData("""["formatDate", "2026-12-25T23:30:00-05:00", "dd.MM.yyyy HH:mm"]""", "26.12.2026 05:30")]
    [InlineData("""["formatDate", "2026-12-25T23:30:00", "dd.MM.yyyy HH:mm"]""", "25.12.2026 23:30")]
    [InlineData("""["compare", "2026-12-25T23:30:00Z", "isSameDay", "2026-12-26T12:00:00Z"]""", true)]
    [InlineData("""["compare", "2026-12-25T12:00:00Z", "isSameDay", "2026-12-25T23:30:00Z"]""", false)]
    [InlineData("""["compare", "2026-12-25T00:00:00", "isSameDay", "2026-12-25T23:30:00"]""", true)]
    // The clocks change between these, so a server in Norway gives them different offsets
    [InlineData("""["compare", "2026-03-29T00:30:00", "isSameDay", "2026-03-29T05:30:00"]""", true)]
    public async Task Dates_AreInNorwegianTimeUnlessTheyHaveNoTimeZone(string expression, object expected)
    {
        using var data = JsonDocument.Parse("{}");
        var dataAccessor = DynamicClassBuilder.DataAccessorFromJsonDocument(
            new Instance(),
            Mock.Of<ITranslationService>(),
            layout: null,
            new FrontEndSettings(),
            data.RootElement,
            gatewayAction: null,
            language: null
        );
        var state = new LayoutEvaluatorState(
            dataAccessor,
            componentModel: null,
            Mock.Of<ITranslationService>(),
            new FrontEndSettings()
        );

        var result = await ExpressionEvaluator.EvaluateExpression(
            state,
            JsonSerializer.Deserialize<Expression>(expression),
            new ComponentContext(dataAccessor, component: null, rowIndices: null, dataElementIdentifier: null)
        );

        Assert.Equal(expected, result);
    }

    [Fact]
    public void TimeZoneThatTheServerDoesNotHave_IsUtc()
    {
        Assert.Equal(TimeZoneInfo.Utc, LayoutEvaluatorState.FindTimeZoneOrUtc("No/SuchPlace"));
    }
}
