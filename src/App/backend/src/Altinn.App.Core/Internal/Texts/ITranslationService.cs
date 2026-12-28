using Altinn.App.Core.Features;
using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Models.Validation;

namespace Altinn.App.Core.Internal.Texts;

/// <summary>
/// Describes the public methods of a translation service
/// </summary>
public interface ITranslationService
{
    /// <summary>
    /// Get the translated value of a text resource
    /// </summary>
    /// <param name="key">Id of the text resource</param>
    /// <param name="language">Language for the text. If omitted, 'nb' will be used</param>
    /// <param name="customTextParameters">Dictionary of extra parameters for rendering this text <see cref="ValidationIssue.CustomTextParameters"/></param>
    /// <returns>The value of the text resource in the specified language</returns>
    Task<string?> TranslateTextKey(
        string key,
        string? language,
        Dictionary<string, string>? customTextParameters = null
    );

    /// <summary>
    /// Translates the specified text key using the provided instance data accessor and component context to support dynamic variable replacement.
    /// </summary>
    /// <param name="key">The resource key</param>
    /// <param name="instanceDataAccessor">The instance data accessor providing access to instance data</param>
    /// <param name="context">The component context used for relative path resolution</param>
    /// <param name="customTextParameters">Dictionary of extra parameters for rendering this text <see cref="ValidationIssue.CustomTextParameters"/></param>
    /// <returns>The translated text value, or null if the key cannot be translated</returns>
    Task<string?> TranslateTextKey(
        string key,
        IInstanceDataAccessor instanceDataAccessor,
        ComponentContext? context = null,
        Dictionary<string, string>? customTextParameters = null
    );

    /// <summary>
    /// Get the translated value of a text resource
    /// </summary>
    /// <param name="key">Id of the text resource. If null, returns null.</param>
    /// <param name="language">Language for the text. If omitted, 'nb' will be used</param>
    /// <returns>The value of the text resource in the specified language or null</returns>
    /// <exception cref="ArgumentException">If the text resource with the specified key does not exist</exception>
    Task<string?> TranslateTextKeyLenient(string? key, string? language);
}
