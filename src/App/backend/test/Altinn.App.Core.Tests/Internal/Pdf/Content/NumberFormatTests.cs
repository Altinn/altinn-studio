using System.Text.Json;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Internal.Pdf.Content;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Tests.LayoutExpressions.TestUtilities;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

public class NumberFormatTests
{
    // Most of these are also among the frontend's shared tests of formatNumber
    [Theory]
    [InlineData("10000", """{"currency":"NOK"}""", "kr 10 000")]
    [InlineData("10000", """{"currency":"NOK","position":"suffix"}""", "10 000 kr")]
    [InlineData("10000.5", """{"unit":"kilogram"}""", "10 000,5 kg")]
    [InlineData("10000.5", """{"unit":"kilogram","position":"prefix"}""", "kg 10 000,5")]
    [InlineData("15", """{"unit":"hour"}""", "15 t")]
    [InlineData("10", """{"unit":"year"}""", "10 år")]
    [InlineData("10", """{"unit":"furlong"}""", "10 furlong")]
    [InlineData("170", """{"currency":"EUR"}""", "€ 170")]
    [InlineData("170", """{"currency":"SEK"}""", "SEK 170")]
    [InlineData("-   215 195", """{"currency":"NOK","position":"suffix"}""", "-   215 195 kr")]
    [InlineData("10000", """{"currency":"NOK","number":{"prefix":"SEK "}}""", "SEK 10 000")]
    [InlineData(
        "12345.678",
        """{"number":{"thousandSeparator":" ","decimalSeparator":",","decimalScale":2}}""",
        "12 345,67"
    )]
    [InlineData("12.5", """{"number":{"decimalScale":2,"fixedDecimalScale":true}}""", "12.50")]
    [InlineData("12.5", """{"number":{"decimalScale":0}}""", "12")]
    [InlineData("-1234.5", """{"number":{"thousandSeparator":" ","prefix":"ca. "}}""", "-ca. 1 234.5")]
    [InlineData("1234", """{"number":{"thousandSeparator":true}}""", "1,234")]
    [InlineData("1234", """{"number":{"thousandSeparator":false}}""", "1234")]
    [InlineData("1234.5", """{"number":{"decimalSeparator":["if",["equals",1,1],","]}}""", "1234,5")]
    [InlineData("01039012345", """{"number":{"format":"###### #####"}}""", "010390 12345")]
    [InlineData("0123", """{"number":{"suffix":" stk"}}""", "0123 stk")]
    [InlineData("123", """{"number":{"format":"### ##","mask":"_"}}""", "123 __")]
    public async Task Format_IsTheAppsOwn(string value, string settings, string expected) =>
        Assert.Equal(expected, await Format(value, settings, "nb"));

    [Theory]
    [InlineData("10000.5", """{"currency":"NOK"}""", "NOK 10,000.5")]
    [InlineData("170", """{"currency":"USD"}""", "$ 170")]
    [InlineData("15", """{"unit":"hour"}""", "15 hr")]
    public async Task Format_InEnglish(string value, string settings, string expected) =>
        Assert.Equal(expected, await Format(value, settings, "en"));

    private static async Task<string> Format(string value, string settings, string language)
    {
        var data = new InstanceDataAccessorFake(
            new Instance(),
            applicationMetadata: null,
            Mock.Of<ITranslationService>(),
            layout: null,
            new FrontEndSettings(),
            gatewayAction: null,
            language
        );
        var context = new ComponentContext(data, component: null, rowIndices: null, dataElementIdentifier: null);
        NumberFormatting formatting = JsonSerializer.Deserialize<NumberFormatting>(
            settings,
            JsonSerializerOptions.Web
        )!;
        NumberFormat format = await NumberFormat.Create(
            formatting,
            language,
            new PrintExpressions(NullLogger<PrintExpressions>.Instance),
            context
        );
        return format.Format(value).Replace('\u00a0', ' ');
    }
}
