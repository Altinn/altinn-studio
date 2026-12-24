#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Services.Interfaces;

namespace Altinn.Studio.Designer.Services.Implementation;

/// <summary>
/// Service for handling texts in new format in an app repository.
/// </summary>
public class TextsService : ITextsService
{
    private readonly IAltinnGitRepositoryFactory _altinnGitRepositoryFactory;
    private readonly IApplicationMetadataService _applicationMetadataService;
    private readonly IOptionsService _optionsService;
    private readonly IAppVersionService _appVersionService;

    /// <summary>
    /// Constructor
    /// </summary>
    /// <param name="altinnGitRepositoryFactory">Opens the files of checkouts to read.</param>
    /// <param name="applicationMetadataService">IApplicationMetadataService</param>
    /// <param name="optionsService">IOptionsService</param>
    /// <param name="appVersionService">IAppVersionService</param>
    public TextsService(
        IAltinnGitRepositoryFactory altinnGitRepositoryFactory,
        IApplicationMetadataService applicationMetadataService,
        IOptionsService optionsService,
        IAppVersionService appVersionService
    )
    {
        _altinnGitRepositoryFactory = altinnGitRepositoryFactory;
        _applicationMetadataService = applicationMetadataService;
        _optionsService = optionsService;
        _appVersionService = appVersionService;
    }

    public async Task CreateLanguageResources(IAppFiles files)
    {
        if (!string.IsNullOrEmpty(files.EditingContext.Repo))
        {
            TextResource textResource = await files.GetText("nb");
            if (textResource?.Resources == null)
            {
                textResource = new TextResource();
                textResource.Language = "nb";
                textResource.Resources = new List<TextResourceElement>();
            }

            textResource.Resources.Add(new TextResourceElement() { Id = "appName", Value = files.EditingContext.Repo });
            await files.SaveText("nb", textResource);
        }
    }

    /// <inheritdoc />
    public List<string> GetLanguages(string org, string app, string developer)
    {
        var altinnAppGitRepository = _altinnGitRepositoryFactory.GetAltinnAppGitRepository(org, app, developer);
        List<string> languages = altinnAppGitRepository.GetLanguages();

        return languages;
    }

    /// <inheritdoc />
    public async Task<TextResource> GetText(string org, string repo, string developer, string languageCode)
    {
        var altinnAppGitRepository = _altinnGitRepositoryFactory.GetAltinnAppGitRepository(org, repo, developer);

        TextResource texts = await altinnAppGitRepository.GetText(languageCode);

        return texts;
    }

    /// <inheritdoc />
    public async Task SaveText(IAppFiles files, TextResource textResource, string languageCode)
    {
        string[] duplicateKeys = textResource
            .Resources.GroupBy(resource => resource.Id)
            .Where(grp => grp.Count() > 1)
            .Select(grp => grp.Key)
            .ToArray();
        if (duplicateKeys.Length > 0)
        {
            throw new ArgumentException(
                $"Text keys must be unique. Please review keys: {string.Join(", ", duplicateKeys)}"
            );
        }

        // updating application metadata with appTitle.
        TextResourceElement appTitleResourceElement = textResource.Resources.FirstOrDefault(resource =>
            resource.Id == "appName" || resource.Id == "ServiceName"
        );

        if (appTitleResourceElement != null && !string.IsNullOrEmpty(appTitleResourceElement.Value))
        {
            await _applicationMetadataService.UpdateAppTitleInAppMetadata(files, "nb", appTitleResourceElement.Value);
        }
        else
        {
            throw new ArgumentException("The application name must be a value.");
        }

        await files.SaveText(languageCode, textResource);
    }

    public async Task<TextResource> UpdateTextsForKeys(
        IAppFiles files,
        Dictionary<string, string> keysTexts,
        string languageCode
    )
    {
        TextResource textResourceObject = await files.GetText(languageCode);

        // handle if file not already exist

        foreach (KeyValuePair<string, string> kvp in keysTexts)
        {
            if ((kvp.Key == "appName" || kvp.Key == "serviceName") && string.IsNullOrEmpty(kvp.Value))
            {
                throw new ArgumentException("The application name must be a value.");
            }

            TextResourceElement textResourceContainsKey = textResourceObject.Resources.Find(textResourceElement =>
                textResourceElement.Id == kvp.Key
            );
            if (textResourceContainsKey is null)
            {
                textResourceObject.Resources.Insert(0, new TextResourceElement() { Id = kvp.Key, Value = kvp.Value });
            }
            else
            {
                int indexTextResourceElementUpdateKey = textResourceObject.Resources.IndexOf(textResourceContainsKey);
                if (textResourceContainsKey.Variables == null)
                {
                    textResourceObject.Resources[indexTextResourceElementUpdateKey] = new TextResourceElement
                    {
                        Id = kvp.Key,
                        Value = kvp.Value,
                    };
                }
                else
                {
                    List<TextResourceVariable> variables = textResourceContainsKey.Variables;
                    textResourceObject.Resources[indexTextResourceElementUpdateKey] = new TextResourceElement
                    {
                        Id = kvp.Key,
                        Value = kvp.Value,
                        Variables = variables,
                    };
                }
            }
        }

        await files.SaveText(languageCode, textResourceObject);
        return textResourceObject;
    }

    /// <inheritdoc />
    public async Task<List<string>> UpdateRelatedFiles(IAppFiles files, List<TextIdMutation> keyMutations)
    {
        // handle if no layout exists
        List<string> updatedFiles = [];

        if (_appVersionService.IsV9App(files.EditingContext))
        {
            foreach (string uiFolderName in await GetUiFolderNames(files))
            {
                updatedFiles.AddRange(await UpdateKeysInLayoutsInLayoutSet(files, uiFolderName, keyMutations));
            }
        }
        else if (files.AppUsesLayoutSets())
        {
            foreach (string layoutSetName in files.GetLayoutSetNames())
            {
                updatedFiles.AddRange(await UpdateKeysInLayoutsInLayoutSet(files, layoutSetName, keyMutations));
            }
        }
        else
        {
            updatedFiles.AddRange(await UpdateKeysInLayoutsInLayoutSet(files, null, keyMutations));
        }

        updatedFiles.AddRange(await UpdateKeysInOptionLists(files, keyMutations));
        return updatedFiles;
    }

    private static async Task<IEnumerable<string>> GetUiFolderNames(IAppFilesReader altinnAppGitRepository)
    {
        try
        {
            return await altinnAppGitRepository.GetUiFolders();
        }
        catch (LibGit2Sharp.NotFoundException)
        {
            return [];
        }
    }

    /// <summary>
    /// Updates text keys in layouts for a specific layoutset
    /// </summary>
    /// <param name="files">The files to change.</param>
    /// <param name="layoutSetName">Name of the layoutset</param>
    /// <param name="keyMutations">A list of the keys that are updated</param>
    private async Task<List<string>> UpdateKeysInLayoutsInLayoutSet(
        IAppFiles files,
        string layoutSetName,
        List<TextIdMutation> keyMutations
    )
    {
        string[] layoutNames = files.GetLayoutNames(layoutSetName);
        List<string> updatedFiles = [];
        foreach (string layoutName in layoutNames)
        {
            JsonNode layout = await files.GetLayout(layoutSetName, layoutName);
            if (layout?["data"]?["layout"] is not JsonArray layoutArray)
            {
                continue;
            }

            // Track if any mutations occur
            bool hasMutated = false;
            foreach (JsonNode layoutObject in layoutArray)
            {
                foreach (TextIdMutation mutation in keyMutations)
                {
                    hasMutated |= UpdateKeyInLayoutObject(layoutObject, mutation);
                }
            }

            if (hasMutated)
            {
                await files.SaveLayout(layoutSetName, layoutName, layout);
                updatedFiles.Add($"App/ui/{layoutSetName}/{layoutName}.json");
            }
        }
        return updatedFiles.Count > 0 ? ["App/ui/layouts"] : [];
    }

    private static bool UpdateKeyInLayoutObject(JsonNode layoutObject, TextIdMutation mutation)
    {
        bool mutated = false;

        if (layoutObject["textResourceBindings"] is JsonObject)
        {
            mutated |= UpdateTextResourceKeys(layoutObject["textResourceBindings"], mutation);
        }

        if (layoutObject["options"] is JsonArray optionsArray)
        {
            List<Option> options = optionsArray.Deserialize<List<Option>>();
            if (options != null && UpdateOptionListKeys(options, mutation))
            {
                layoutObject["options"] = JsonSerializer.SerializeToNode(options);
                mutated = true;
            }
        }

        if (layoutObject["source"] is JsonObject)
        {
            mutated |= UpdateSourceKeys(layoutObject["source"], mutation);
        }

        return mutated;
    }

    private static bool UpdateSourceKeys(JsonNode source, TextIdMutation mutation)
    {
        JsonElement jsonElement = source["label"].AsValue().GetValue<JsonElement>();
        if (
            jsonElement.ValueKind == JsonValueKind.String
            && jsonElement.GetString() == mutation.OldId
            && mutation.NewId.HasValue
        )
        {
            source["label"] = mutation.NewId.Value;
            return true;
        }
        return false;
    }

    private async Task<List<string>> UpdateKeysInOptionLists(IAppFiles files, List<TextIdMutation> keyMutations)
    {
        string[] optionListIds = _optionsService.GetOptionsListIds(
            files.EditingContext.Org,
            files.EditingContext.Repo,
            files.EditingContext.Developer
        );
        List<string> updatedFiles = [];
        foreach (string optionListId in optionListIds)
        {
            List<Option> options = await _optionsService.GetOptionsList(
                files.EditingContext.Org,
                files.EditingContext.Repo,
                files.EditingContext.Developer,
                optionListId
            );
            bool hasMutated = false;
            foreach (TextIdMutation mutation in keyMutations)
            {
                hasMutated |= UpdateOptionListKeys(options, mutation);
            }

            if (hasMutated)
            {
                await _optionsService.CreateOrOverwriteOptionsList(files, optionListId, options);
                updatedFiles.Add($"App/options/{optionListId}.json");
            }
        }
        return updatedFiles;
    }

    private static bool UpdateOptionListKeys(List<Option> options, TextIdMutation keyMutation)
    {
        if (!keyMutation.NewId.HasValue)
        {
            return false;
        }

        bool mutated = false;
        foreach (Option option in options)
        {
            if (option.Label == keyMutation.OldId)
            {
                option.Label = keyMutation.NewId.Value;
                mutated = true;
            }
            if (option.Description == keyMutation.OldId)
            {
                option.Description = keyMutation.NewId.Value;
                mutated = true;
            }
            if (option.HelpText == keyMutation.OldId)
            {
                option.HelpText = keyMutation.NewId.Value;
                mutated = true;
            }
        }

        return mutated;
    }

    private static bool UpdateTextResourceKeys(JsonNode textResourceBindings, TextIdMutation keyMutation)
    {
        if (textResourceBindings is not JsonObject textBindings)
        {
            throw new ArgumentException("Expected textResourceBindings to be a JsonObject.");
        }

        List<string> keysToUpdate = [];
        foreach ((string key, JsonNode value) in textBindings)
        {
            if (value is null or JsonArray)
            {
                continue;
            }

            JsonElement valueElement = value.AsValue().GetValue<JsonElement>();
            if (valueElement.ValueKind == JsonValueKind.String && valueElement.GetString() == keyMutation.OldId)
            {
                keysToUpdate.Add(key);
            }
        }

        foreach (string key in keysToUpdate)
        {
            if (keyMutation.NewId.HasValue)
            {
                textBindings[key] = keyMutation.NewId.Value;
            }
            else
            {
                textBindings.Remove(key);
            }
        }

        return keysToUpdate.Count > 0;
    }

    /// <summary>
    /// Replacing inline markdown from text-values in texts object
    /// with a reference to a .md file and stores content in that file.
    /// </summary>
    /// <param name="languageCode">Language identifier</param>
    /// <param name="texts">Texts object with inline markdown</param>
    /// <returns>Tuple of dictionary with keys and texts that
    /// should be stored as markdown and the original texts objects
    /// where inline markdown is replaced with the filename.</returns>
    /// <remarks>Autosave in FE results in old md files that never
    /// will be overwritten when client change ID.</remarks>
    private static (Dictionary<string, string> TextsWithMd, Dictionary<string, string> Texts) ExtractMarkdown(
        string languageCode,
        Dictionary<string, string> texts
    )
    {
        Dictionary<string, string> textsWithMarkdown = new();
        foreach (KeyValuePair<string, string> text in texts.Where(text => text.Value.Contains('\n')))
        {
            textsWithMarkdown[text.Key] = text.Value;
            string fileName = $"{text.Key}.{languageCode}.texts.md";
            texts[text.Key] = "${{md::" + fileName + "}}";
        }

        return (textsWithMarkdown, texts);
    }
}
