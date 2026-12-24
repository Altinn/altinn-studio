using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Models;
using LibGit2Sharp;
using JsonSerializer = System.Text.Json.JsonSerializer;

namespace Altinn.Studio.Designer.Infrastructure.GitRepository;

public partial class AltinnOrgGitRepository : AltinnGitRepository, IContentFiles
{
    private const string CodeListFolder = "CodeLists/";
    private const string CodeListWithTextResourcesFolder = "CodeListsWithTextResources/";
    private const string LanguageResourceFolderName = "Texts/";
    private const string TextResourceFileNamePattern = "resource.*.json";

    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>
    /// Initializes a new instance of the <see cref="AltinnOrgGitRepository"/> class.
    /// </summary>
    /// <param name="org">Organization owning the repository identified by it's short name.</param>
    /// <param name="repository">Repository name to search for schema files.</param>
    /// <param name="developer">Developer that is working on the repository.</param>
    /// <param name="repositoriesRootDirectory">Base path (full) for where the repository resides on-disk.</param>
    /// <param name="repositoryDirectory">Full path to the root directory of this repository on-disk.</param>
    public AltinnOrgGitRepository(
        string org,
        string repository,
        string developer,
        string repositoriesRootDirectory,
        string repositoryDirectory
    )
        : base(org, repository, developer, repositoriesRootDirectory, repositoryDirectory) { }

    /// <inheritdoc/>
    public List<string> GetLanguages()
    {
        if (!DirectoryExistsByRelativePath(LanguageResourceFolderName))
        {
            return [];
        }

        string[] languageFilePaths = GetFilesByRelativeDirectory(
            LanguageResourceFolderName,
            TextResourceFileNamePattern
        );

        var languageCodes = new List<string>();

        foreach (string filePath in languageFilePaths)
        {
            string? fileName = Path.GetFileNameWithoutExtension(filePath);
            if (fileName is null)
            {
                continue;
            }

            Match match = LanguageCodeRegex().Match(fileName);
            if (!match.Success)
            {
                continue;
            }

            languageCodes.Add(match.Groups["lang"].Value);
        }

        return [.. languageCodes];
    }

    /// <inheritdoc/>
    public async Task<TextResource> GetText(string languageCode, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TextResourceFileExists(languageCode))
        {
            throw new NotFoundException("Text resource file not found.");
        }

        string resourcePath = TextResourceFilePath(languageCode);
        string fileContent = await ReadTextByRelativePath(resourcePath, cancellationToken);
        TextResource? textResource = JsonSerializer.Deserialize<TextResource>(fileContent, s_jsonOptions);

        if (textResource is null)
        {
            throw new InvalidOperationException("Text resource file was empty.");
        }

        return textResource;
    }

    /// <inheritdoc/>
    public async Task SaveText(
        string languageCode,
        TextResource jsonTexts,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        string textsFileRelativeFilePath = TextResourceFilePath(languageCode);
        string texts = JsonSerializer.Serialize(jsonTexts, s_jsonOptions);
        await WriteTextByRelativePath(textsFileRelativeFilePath, texts, true, cancellationToken);
    }

    /// <inheritdoc/>
    public bool TextResourceFileExists(string languageCode)
    {
        string path = TextResourceFilePath(languageCode);
        return FileExistsByRelativePath(path);
    }

    /// <inheritdoc/>
    public List<string> GetCodeListIds(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!DirectoryExistsByRelativePath(CodeListWithTextResourcesFolder))
        {
            return [];
        }

        string[] fileNames = GetFilesByRelativeDirectoryAscSorted(CodeListWithTextResourcesFolder, "*.json");
        return [.. fileNames.Select(Path.GetFileNameWithoutExtension).OfType<string>()];
    }

    /// <inheritdoc/>
    public async Task<List<Option>> GetCodeList(string codeListId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string codeListFilePath = CodeListWithTextResourcesFilePath(codeListId);
        if (!FileExistsByRelativePath(codeListFilePath))
        {
            throw new NotFoundException($"code list file {codeListId}.json was not found.");
        }
        string fileContent = await ReadTextByRelativePath(codeListFilePath, cancellationToken);
        List<Option>? codeList = JsonSerializer.Deserialize<List<Option>>(fileContent, s_jsonOptions);

        if (codeList is null)
        {
            throw new InvalidOperationException("No codes found in codelist.");
        }

        return codeList;
    }

    /// <inheritdoc/>
    public async Task CreateCodeList(
        string codeListId,
        List<Option> codeList,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        string payloadString = JsonSerializer.Serialize(codeList, s_jsonOptions);

        string codeListFilePath = CodeListWithTextResourcesFilePath(codeListId);
        await WriteTextByRelativePath(codeListFilePath, payloadString, true, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task UpdateCodeList(
        string codeListId,
        List<Option> codeList,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        string codeListString = JsonSerializer.Serialize(codeList, s_jsonOptions);

        string codeListFilePath = CodeListWithTextResourcesFilePath(codeListId);
        await WriteTextByRelativePath(codeListFilePath, codeListString, false, cancellationToken);
    }

    /// <inheritdoc/>
    public void UpdateCodeListId(string codeListId, string newCodeListId)
    {
        string currentFilePath = CodeListWithTextResourcesFilePath(codeListId);
        if (!FileExistsByRelativePath(currentFilePath))
        {
            throw new NotFoundException($"code list file {codeListId}.json was not found.");
        }

        string newFilePath = CodeListWithTextResourcesFilePath(newCodeListId);
        if (FileExistsByRelativePath(newFilePath))
        {
            throw new InvalidOperationException($"code list file {newCodeListId}.json already exists.");
        }

        string destinationFileName = CodeListFileName(newCodeListId);
        MoveFileByRelativePath(currentFilePath, newFilePath, destinationFileName);
    }

    /// <inheritdoc/>
    public void DeleteCodeList(string codeListId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string codeListFilePath = CodeListWithTextResourcesFilePath(codeListId);
        if (!FileExistsByRelativePath(codeListFilePath))
        {
            throw new NotFoundException($"code list file {codeListId}.json was not found.");
        }

        DeleteFileByRelativePath(codeListFilePath);
    }

    private void DeleteFileIfExists(string filePath)
    {
        if (FileExistsByRelativePath(filePath))
        {
            DeleteFileByRelativePath(filePath);
        }
    }

    private static string TextResourceFilePath(string languageCode)
    {
        string fileName = TextResourceFileName(languageCode);
        return PathToTextResourceFileFromFilename(fileName);
    }

    private static string CodeListWithTextResourcesFilePath(string codeListId)
    {
        return Path.Join(CodeListWithTextResourcesFolder, CodeListFileName(codeListId));
    }

    private static string CodeListFilePath(string codeListId)
    {
        return Path.Join(CodeListFolder, CodeListFileName(codeListId));
    }

    private static string TextResourceFileName(string languageCode)
    {
        return $"resource.{languageCode}.json";
    }

    private static string CodeListFileName(string codeListId)
    {
        return $"{codeListId}.json";
    }

    private static string PathToTextResourceFileFromFilename(string fileName)
    {
        return string.IsNullOrEmpty(fileName)
            ? LanguageResourceFolderName
            : Path.Join(LanguageResourceFolderName, fileName);
    }

    [GeneratedRegex(@"^resource\.(?<lang>[A-Za-z]{2,3})$")]
    private static partial Regex LanguageCodeRegex();
}
