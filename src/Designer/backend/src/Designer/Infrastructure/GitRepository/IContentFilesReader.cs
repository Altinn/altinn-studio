using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Models;

namespace Altinn.Studio.Designer.Infrastructure.GitRepository;

/// <summary>
/// Reads the files of a checkout of the repository an organization shares code lists and texts in.
/// </summary>
public interface IContentFilesReader : IRepoFilesReader
{
    /// <summary>
    /// Gets all code list Ids
    /// </summary>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>A list of code list Ids</returns>
    List<string> GetCodeListIds(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets a specific code list with the provided id.
    /// </summary>
    /// <param name="codeListId">The name of the code list to fetch.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>The code list as a string.</returns>
    Task<List<Option>> GetCodeList(string codeListId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the languages there are text resources in.
    /// </summary>
    List<string> GetLanguages();

    /// <summary>
    /// Checks if a text resource file corresponding to the specified language code exists.
    /// </summary>
    /// <param name="languageCode">The language code corresponding to the text resource file.</param>
    bool TextResourceFileExists(string languageCode);

    /// <summary>
    /// Returns a specific text resource based on language code.
    /// </summary>
    /// <param name="languageCode">Language code</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>The text file as a <see cref="TextResource"/></returns>
    /// <remarks>
    /// Format of the <see cref="TextResource"/> is: &lt;textResourceElementId &lt;language, textResourceElement&gt;&gt;
    /// </remarks>
    Task<TextResource> GetText(string languageCode, CancellationToken cancellationToken = default);
}
