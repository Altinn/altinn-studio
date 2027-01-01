using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Models;
using LibGit2Sharp;

namespace Altinn.Studio.Designer.Infrastructure.GitRepository;

/// <summary>
/// Reads and writes the files of a checkout of the repository an organization shares code lists and texts in.
/// </summary>
public interface IContentFiles : IContentFilesReader, IRepoFiles
{
    /// <summary>
    /// Creates a code list with the provided id.
    /// </summary>
    /// <param name="codeListId">The name of the code list to create.</param>
    /// <param name="codeList">The code list contents.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    Task CreateCodeList(string codeListId, List<Option> codeList, CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates a code list with the provided id.
    /// </summary>
    /// <param name="codeListId">The name of the code list to update.</param>
    /// <param name="codeList">The code list contents.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    Task UpdateCodeList(string codeListId, List<Option> codeList, CancellationToken cancellationToken = default);

    /// <summary>
    /// Renames a code list with the provided id.
    /// </summary>
    /// <param name="codeListId">The name of the code list to be renamed.</param>
    /// <param name="newCodeListId">The new name of the code list.</param>
    /// <exception cref="NotFoundException">File not found</exception>
    /// <exception cref="InvalidOperationException">Target code list name already exists.</exception>
    void UpdateCodeListId(string codeListId, string newCodeListId);

    /// <summary>
    /// Deletes a code list with the provided id.
    /// </summary>
    /// <param name="codeListId">The name of the code list to be deleted.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    void DeleteCodeList(string codeListId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves the text resource based on language code.
    /// </summary>
    /// <param name="languageCode">Language code</param>
    /// <param name="jsonTexts">text resource</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    Task SaveText(string languageCode, TextResource jsonTexts, CancellationToken cancellationToken = default);
}
