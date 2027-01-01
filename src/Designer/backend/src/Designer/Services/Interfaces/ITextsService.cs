#nullable disable
using System.Collections.Generic;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.Models;

namespace Altinn.Studio.Designer.Services.Interfaces;

/// <summary>
/// Interface for handling texts in new format.
/// </summary>
public interface ITextsService
{
    /// <summary>
    /// Creates the default text resource file in old text format with appName
    /// </summary>
    /// <param name="files">The files to change.</param>
    public Task CreateLanguageResources(IAppFiles files);

    /// <summary>
    /// Returns the app languages
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="developer">Username of developer</param>
    /// <returns>The text</returns>
    public List<string> GetLanguages(string org, string app, string developer);

    /// <summary>
    /// Gets texts file in old format in app repository according to
    /// specified languageCode.
    /// </summary>
    /// <param name="org">Organization</param>
    /// <param name="repo">Repository</param>
    /// <param name="developer">Username of developer</param>
    /// <param name="languageCode">LanguageCode</param>
    /// <returns>The text file</returns>
    public Task<TextResource> GetText(string org, string repo, string developer, string languageCode);

    /// <summary>
    /// Saves text resource in old format.
    /// </summary>
    /// <param name="files">The files to change.</param>
    /// <param name="textResource">The text resource to be saved</param>
    /// <param name="languageCode">LanguageCode</param>
    /// <returns></returns>
    public Task SaveText(IAppFiles files, TextResource textResource, string languageCode);

    /// <summary>
    /// Updates text values for the specified keys and returns the updated TextResource.
    /// </summary>
    /// <param name="files">The files to change.</param>
    /// <param name="keysTexts"></param>
    /// <param name="languageCode"></param>
    /// <returns>The updated TextResource object after applying the changes.</returns>
    public Task<TextResource> UpdateTextsForKeys(
        IAppFiles files,
        Dictionary<string, string> keysTexts,
        string languageCode
    );

    /// <summary>
    /// Updates references to text keys in layout files.
    /// </summary>
    /// <param name="files">The files to change.</param>
    /// <param name="keyMutations">A list of the keys that are updated</param>
    /// <returns></returns>
    public Task<List<string>> UpdateRelatedFiles(IAppFiles files, List<TextIdMutation> keyMutations);
}
