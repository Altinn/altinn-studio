using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Models.Validation;

namespace Altinn.App.Core.Internal.Validation;

/// <summary>
/// Fills in the description of file validation issues that only carry a text key, so that clients that do not
/// resolve text keys themselves still get a readable message in the requested language. Issues from validators are
/// translated by the validation service, with the data of the instance.
/// </summary>
internal static class ValidationIssueTranslation
{
    public static async Task TranslateValidationIssues(
        this ITranslationService translationService,
        IEnumerable<ValidationIssueWithSource> issues,
        string? language
    )
    {
        foreach (var issue in issues)
        {
            await Translate(translationService, issue, language);
        }
    }

    private static async Task Translate(
        ITranslationService translationService,
        ValidationIssueWithSource issue,
        string? language
    )
    {
        if (string.IsNullOrEmpty(issue.Description) && !string.IsNullOrEmpty(issue.CustomTextKey))
        {
            // File validation runs before the data element exists, and during instantiation before the instance exists.
            // There is no instance data, data element or field to translate with, so only the language is used.
            issue.Description = await translationService.TranslateTextKey(
                issue.CustomTextKey,
                language,
                issue.CustomTextParameters
            ) ?? issue.Description;
        }
    }
}
