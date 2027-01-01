using System.Text.RegularExpressions;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Language;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Expressions;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>Resolves the app's texts in the PDF's language.</summary>
internal sealed partial class PrintTexts(
    PrintExpressions expressions,
    ITranslationService translations,
    IAppResources resources,
    AppIdentifier app,
    string language
)
{
    private HashSet<string>? _keys;

    public string Language => language;

    /// <summary>
    /// The text the component binds to the first of the names it has one for, or null. A blank text counts as having
    /// one, since that is how apps leave out a title, but there is nothing to show.
    /// </summary>
    public async Task<string?> GetBinding(ComponentContext context, params string[] names)
    {
        foreach (string name in names)
        {
            if (
                context.Component?.TextResourceBindings.TryGetValue(name, out Expression expression) is true
                && await expressions.GetText(expression, context) is { } key
            )
            {
                string? text = await Translate(key, context);
                return string.IsNullOrWhiteSpace(text) ? null : text;
            }
        }

        return null;
    }

    /// <summary>Whether the component binds an empty text to the name, and not just none.</summary>
    public async Task<bool> IsEmpty(ComponentContext context, string name) =>
        context.Component?.TextResourceBindings.TryGetValue(name, out Expression expression) is true
        && (await expressions.Evaluate(expression, context)).ToStringForText() is "";

    /// <summary>
    /// The text with the key. A key without a text is a text itself, as in the app, and a text can be the key of
    /// another one.
    /// </summary>
    public async Task<string?> Translate(string? key, ComponentContext context)
    {
        if (string.IsNullOrEmpty(key))
        {
            return null;
        }

        string text = key;
        HashSet<string> seen = [];
        do
        {
            seen.Add(text);
            text = await translations.TranslateTextKey(text, context.DataAccessor, context) ?? text;
        } while (!seen.Contains(text) && await IsKey(text));

        return text;
    }

    /// <summary>A text the backend has a default for, with a value for each of its parameters.</summary>
    public async Task<string> Get(BackendTextResource text, params string[] parameters) =>
        await translations.TranslateTextKey(text.Key, language, text.CreateCustomTextParameters(parameters))
        ?? text.Key;

    /// <summary>Plain text as Markdown that shows it as it is.</summary>
    public static string Escape(string plainText) => MarkdownPunctuation().Replace(plainText, @"\$0");

    /// <param name="key">The key of a text that does not belong to a component, such as the app's name.</param>
    /// <param name="form">Where the text finds the form data, or null when there is no form.</param>
    public async Task<string?> Find(string key, ComponentContext? form)
    {
        if (form is null)
        {
            return await translations.TranslateTextKey(key, language);
        }

        string? text = await translations.TranslateTextKey(key, form.DataAccessor, form);
        return string.IsNullOrEmpty(text) ? text : await Translate(text, form);
    }

    /// <summary>Whether the app has a text with the key. A lookup parses all the texts, so this does it only once.</summary>
    private async Task<bool> IsKey(string text)
    {
        if (_keys is null)
        {
            TextResource? texts =
                await resources.GetTexts(app.Org, app.App, language)
                ?? await resources.GetTexts(app.Org, app.App, LanguageConst.Nb);
            _keys = texts?.Resources.Select(resource => resource.Id).ToHashSet(StringComparer.Ordinal) ?? [];
        }

        return _keys.Contains(text);
    }

    [GeneratedRegex(@"[!-/:-@\[-`{-~]")]
    private static partial Regex MarkdownPunctuation();
}
