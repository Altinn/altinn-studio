using System.Collections.Immutable;
using System.Text;
using Altinn.App.Core.Implementation;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Language;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit.Abstractions;

namespace Altinn.App.Core.Tests.Internal.Texts;

public class TranslationServiceTests
{
    private readonly Mock<IAppResources> _appResourcesMock = new(MockBehavior.Strict);
    private readonly IServiceCollection _services = new ServiceCollection();

    public TranslationServiceTests(ITestOutputHelper outputHelper)
    {
        _appResourcesMock
            .Setup(appResources => appResources.GetTexts(It.IsAny<string>(), It.IsAny<string>(), LanguageConst.Nb))
            .ReturnsAsync(
                new TextResource
                {
                    Resources =
                    [
                        TextWithText("in_itself", "in_itself"),
                        TextWithText("in_each_other_a", "in_each_other_b"),
                        TextWithText("in_each_other_b", "in_each_other_a"),
                        TextWithText("twice", "text", "text"),
                        new TextResourceElement { Id = "text", Value = "bokmål" },
                        new TextResourceElement { Id = "text2", Value = "bokmål2" },
                        new TextResourceElement
                        {
                            Id = "text_with_custom_params",
                            Value = "første er {0} og andre er {1}",
                            Variables = new()
                            {
                                new TextResourceVariable() { Key = "first", DataSource = "customTextParameters" },
                                new TextResourceVariable() { Key = "second", DataSource = "customTextParameters" },
                            },
                        },
                        new TextResourceElement
                        {
                            Id = "validation_errors.file_infected",
                            Value = "Filen {0} inneholder virus.",
                            Variables =
                            [
                                new TextResourceVariable() { Key = "filename", DataSource = "customTextParameters" },
                            ],
                        },
                    ],
                }
            );

        _appResourcesMock
            .Setup(appResources => appResources.GetTexts(It.IsAny<string>(), It.IsAny<string>(), LanguageConst.En))
            .ReturnsAsync(
                new TextResource { Resources = [new TextResourceElement { Id = "text", Value = "english" }] }
            );

        // Fallback for nn that returns null
        _appResourcesMock
            .Setup(appResources => appResources.GetTexts(It.IsAny<string>(), It.IsAny<string>(), LanguageConst.Nn))
            .ReturnsAsync((TextResource?)null);

        _services.AddSingleton(_appResourcesMock.Object);
        _services.AddSingleton(new AppFilesAccessor(new AppFiles()));
        _services.AddSingleton<ITranslationService, TranslationService>();
        _services.AddSingleton(new AppIdentifier("ttd", "test"));
        _services.AddFakeLoggingWithXunit(outputHelper);
    }

    private static TextResourceElement TextWithText(string id, params string[] texts) =>
        new()
        {
            Id = id,
            Value = string.Join(" and ", texts.Select((_, index) => $"({{{index}}})")),
            Variables = [.. texts.Select(text => new TextResourceVariable { Key = text, DataSource = "text" })],
        };

    [Theory]
    [InlineData("in_itself", "(in_itself)")]
    [InlineData("in_each_other_a", "((in_each_other_a))")]
    [InlineData("twice", "(bokmål) and (bokmål)")]
    public async Task TranslateTextKey_TextThatIsPartOfItself_HasItsKeyThere(string key, string expected)
    {
        await using var provider = _services.BuildServiceProvider();
        var translationService = provider.GetRequiredService<ITranslationService>();

        Assert.Equal(expected, await translationService.TranslateTextKey(key, LanguageConst.Nb));
    }

    [Fact]
    public async Task TranslateTextKey_Returns_Nb()
    {
        await using var provider = _services.BuildServiceProvider();
        var translationService = provider.GetRequiredService<ITranslationService>();
        var result = await translationService.TranslateTextKey("text", LanguageConst.Nb);
        Assert.Equal("bokmål", result);
    }

    [Fact]
    public async Task TranslateTextKey_Returns_En()
    {
        await using var provider = _services.BuildServiceProvider();
        var translationService = provider.GetRequiredService<ITranslationService>();
        var result = await translationService.TranslateTextKey("text", LanguageConst.En);
        Assert.Equal("english", result);
    }

    [Fact]
    public async Task TranslateTextKey_Default_Nb()
    {
        await using var provider = _services.BuildServiceProvider();
        var translationService = provider.GetRequiredService<ITranslationService>();
        var result = await translationService.TranslateTextKey("text", language: null);
        Assert.Equal("bokmål", result);
    }

    [Fact]
    public async Task TranslateTextKey_Fallback_Nb()
    {
        await using var provider = _services.BuildServiceProvider();
        var translationService = provider.GetRequiredService<ITranslationService>();
        var result = await translationService.TranslateTextKey("text", LanguageConst.Nn);
        Assert.Equal("bokmål", result);
    }

    [Fact]
    public async Task TranslateTextKey_Fail_Missing()
    {
        await using var provider = _services.BuildServiceProvider();
        var translationService = provider.GetRequiredService<ITranslationService>();
        var result = await translationService.TranslateTextKey("missing", "nb");
        Assert.Null(result);
    }

    [Fact]
    public async Task TranslateTextKeyLenient_Returns_Null_If_Key_Is_Null()
    {
        await using var provider = _services.BuildServiceProvider();
        var translationService = provider.GetRequiredService<ITranslationService>();
        var result = await translationService.TranslateTextKeyLenient(null, LanguageConst.Nb);
        Assert.Null(result);
    }

    [Fact]
    public async Task TranslateTextKey_CustomTextParameters()
    {
        await using var provider = _services.BuildServiceProvider();
        var translationService = provider.GetRequiredService<ITranslationService>();
        var result = await translationService.TranslateTextKey(
            "text_with_custom_params",
            LanguageConst.Nb,
            new() { ["first"] = "111", ["second"] = "222" }
        );
        Assert.Equal("første er 111 og andre er 222", result);
    }

    [Fact]
    public async Task TranslateTextKey_CustomTextParameters_Fallback()
    {
        await using var provider = _services.BuildServiceProvider();
        var translationService = provider.GetRequiredService<ITranslationService>();
        var result = await translationService.TranslateTextKey(
            "text_with_custom_params",
            LanguageConst.Nb,
            new() { ["second"] = "222" }
        );
        Assert.Equal("første er first og andre er 222", result);
    }

    [Fact]
    public async Task TranslateTextKey_BackendFallback()
    {
        await using var provider = _services.BuildServiceProvider();
        var translationService = provider.GetRequiredService<ITranslationService>();

        var resultNn = await translationService.TranslateTextKey("validation_errors.required", LanguageConst.Nn);
        Assert.Equal("Feltet er påkravd", resultNn);

        var resultEn = await translationService.TranslateTextKey("validation_errors.required", LanguageConst.En);
        Assert.Equal("Field is required", resultEn);

        var resultNb = await translationService.TranslateTextKey("validation_errors.required", LanguageConst.Nb);
        Assert.Equal("Feltet er påkrevd", resultNb);
    }

    [Theory]
    [InlineData("pdf.preview_text", LanguageConst.Nb, "Dokumentet er en forhåndsvisning")]
    [InlineData("pdf.preview_text", LanguageConst.Nn, "Dokumentet er ein førehandsvisning")]
    [InlineData("pdf.preview_text", LanguageConst.En, "The document is a preview")]
    [InlineData("validation_errors.missing_signatures", LanguageConst.Nb, "Det mangler påkrevde signaturer.")]
    [InlineData("validation_errors.missing_signatures", LanguageConst.Nn, "Det manglar påkravde signaturar.")]
    [InlineData("validation_errors.missing_signatures", LanguageConst.En, "Required signatures are missing.")]
    [InlineData("validation_errors.missing_signatures", null, "Det mangler påkrevde signaturer.")]
    [InlineData(
        "validation_errors.invalid_signature_hash",
        LanguageConst.Nb,
        "Signerte data er endret etter at signaturen ble utført."
    )]
    [InlineData(
        "validation_errors.invalid_signature_hash",
        LanguageConst.Nn,
        "Signerte data er endra etter at signaturen vart utført."
    )]
    [InlineData(
        "validation_errors.invalid_signature_hash",
        LanguageConst.En,
        "The signed data has been modified after the signature was made."
    )]
    [InlineData(
        "validation_errors.file_infected",
        LanguageConst.En,
        "The file is infected with malware and cannot be used."
    )]
    public async Task TranslateTextKey_BackendValidationFallback(string key, string? language, string expected)
    {
        await using var provider = _services.BuildServiceProvider();
        var translationService = provider.GetRequiredService<ITranslationService>();

        var result = await translationService.TranslateTextKey(key, language);

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(
        "validation_errors.file_too_large",
        "maxSize",
        "25",
        "Filen er for stor. Største tillatte filstørrelse er 25 MB."
    )]
    [InlineData(
        "validation_errors.xsd",
        "path",
        "/Skjema/dato",
        "Feltet /Skjema/dato bryter reglene satt av XSD. Melding: "
    )]
    public async Task TranslateTextKey_BackendValidationFallback_WithParameter(
        string key,
        string parameter,
        string value,
        string expected
    )
    {
        await using var provider = _services.BuildServiceProvider();
        var translationService = provider.GetRequiredService<ITranslationService>();

        var result = await translationService.TranslateTextKey(key, LanguageConst.Nb, new() { [parameter] = value });

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(
        "validation_errors.too_many_data_elements",
        "maxCount",
        "3",
        "Det er lagt til flere enn 3 elementer av typen vedlegg."
    )]
    [InlineData(
        "validation_errors.too_few_data_elements",
        "minCount",
        "2",
        "Det må legges til minst 2 elementer av typen vedlegg."
    )]
    public async Task TranslateTextKey_BackendValidationFallback_WithCountAndDataType(
        string key,
        string countParameter,
        string count,
        string expected
    )
    {
        await using var provider = _services.BuildServiceProvider();
        var translationService = provider.GetRequiredService<ITranslationService>();

        var result = await translationService.TranslateTextKey(
            key,
            LanguageConst.Nb,
            new() { [countParameter] = count, ["dataType"] = "vedlegg" }
        );

        Assert.Equal(expected, result);
    }

    [Fact]
    public async Task TranslateTextKey_ContentTypeNotAllowed_NamesAllowedTypes()
    {
        await using var provider = _services.BuildServiceProvider();
        var translationService = provider.GetRequiredService<ITranslationService>();

        var result = await translationService.TranslateTextKey(
            "validation_errors.file_content_type_not_allowed",
            LanguageConst.En,
            new() { ["allowedContentTypes"] = "application/pdf, image/png" }
        );

        Assert.EndsWith("Allowed file types are: application/pdf, image/png.", result);
    }

    [Fact]
    public async Task TranslateTextKey_AppOverridesBuiltInValidationText_WithParameters()
    {
        await using var provider = _services.BuildServiceProvider();
        var translationService = provider.GetRequiredService<ITranslationService>();

        var result = await translationService.TranslateTextKey(
            "validation_errors.file_infected",
            LanguageConst.Nb,
            new() { ["filename"] = "skjema.pdf", ["dataType"] = "vedlegg" }
        );

        Assert.Equal("Filen skjema.pdf inneholder virus.", result);
    }

    [Fact]
    public async Task TranslateTextKey_ReadsTheTextsOfALanguageOnce()
    {
        await using var provider = _services.BuildServiceProvider();
        var translationService = provider.GetRequiredService<ITranslationService>();

        await translationService.TranslateTextKey("text", LanguageConst.Nb);
        await translationService.TranslateTextKey("text2", LanguageConst.Nb);

        _appResourcesMock.Verify(a => a.GetTexts("ttd", "test", LanguageConst.Nb), Times.Once);
    }

    [Fact]
    public async Task TranslateTextKey_UsesTheNewTextsAfterTheAppFilesAreReloaded()
    {
        var appFiles = new AppFilesAccessor(AppFilesWithNbTexts("""{ "id": "text", "value": "before" }"""));
        var translationService = TranslationServiceFor(appFiles);
        Assert.Equal("before", await translationService.TranslateTextKey("text", LanguageConst.Nb));

        appFiles.Update(AppFilesWithNbTexts("""{ "id": "text", "value": "after" }"""));

        Assert.Equal("after", await translationService.TranslateTextKey("text", LanguageConst.Nb));
    }

    [Fact]
    public async Task TranslateTextKey_UsesTheLastTextWhenAKeyIsRepeated_AsTheFrontendDoes()
    {
        var translationService = TranslationServiceFor(
            new AppFilesAccessor(
                AppFilesWithNbTexts("""{ "id": "text", "value": "first" }, { "id": "text", "value": "second" }""")
            )
        );

        Assert.Equal("second", await translationService.TranslateTextKey("text", LanguageConst.Nb));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("""{ "value": "no id" }""")]
    public async Task TranslateTextKey_FindsTheOtherTextsWhenAnEntryHasNoKey(string entry)
    {
        var translationService = TranslationServiceFor(
            new AppFilesAccessor(AppFilesWithNbTexts($$"""{{entry}}, { "id": "text", "value": "found" }"""))
        );

        Assert.Equal("found", await translationService.TranslateTextKey("text", LanguageConst.Nb));
    }

    private static TranslationService TranslationServiceFor(AppFilesAccessor appFiles) =>
        new(
            new AppIdentifier("ttd", "test"),
            new AppResourcesSI(appFiles, Mock.Of<IAppMetadata>()),
            appFiles,
            NullLogger<TranslationService>.Instance
        );

    private static AppFiles AppFilesWithNbTexts(string textsJson) =>
        new(
            textResources: ImmutableSortedDictionary.CreateRange<string, ReadOnlyMemory<byte>>(
                StringComparer.Ordinal,
                [new(LanguageConst.Nb, Encoding.UTF8.GetBytes($$"""{ "resources": [{{textsJson}}] }"""))]
            )
        );
}
