using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Internal.Language;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Models.Layout;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.Logging;

namespace Altinn.App.Core.Internal.Texts;

/// <summary>
/// Translation service
/// </summary>
internal sealed class TranslationService : ITranslationService
{
    private readonly string _org;
    private readonly string _app;
    private readonly IAppResources _appResources;
    private readonly AppFilesAccessor _appFiles;
    private readonly IAppMetadata? _appMetadata;
    private readonly ILogger<TranslationService> _logger;
    private volatile CachedTexts? _cached;

    public TranslationService(
        AppIdentifier appIdentifier,
        IAppResources appResources,
        AppFilesAccessor appFiles,
        ILogger<TranslationService> logger,
        IAppMetadata? appMetadata = null
    )
    {
        _org = appIdentifier.Org;
        _app = appIdentifier.App;
        _appResources = appResources;
        _appFiles = appFiles;
        _logger = logger;
        _appMetadata = appMetadata;
    }

    /// <summary>
    /// Get the translated value of a text resource
    /// </summary>
    /// <param name="key">Id of the text resource</param>
    /// <param name="language">Language for the text. If omitted, 'nb' will be used</param>
    /// <param name="customTextParameters">Dictionary of extra parameters for rendering this text <see cref="ValidationIssue.CustomTextParameters"/></param>
    /// <returns>The value of the text resource in the specified language</returns>
    public async Task<string?> TranslateTextKey(
        string key,
        string? language,
        Dictionary<string, string>? customTextParameters = null
    )
    {
        return await Translate(key, language, state: null, context: null, customTextParameters, openTexts: []);
    }

    public async Task<string?> TranslateTextKey(
        string key,
        IInstanceDataAccessor instanceDataAccessor,
        ComponentContext? context = null,
        Dictionary<string, string>? customTextParameters = null
    )
    {
        return await Translate(
            key,
            instanceDataAccessor.Language,
            instanceDataAccessor.GetLayoutEvaluatorState(),
            context,
            customTextParameters,
            openTexts: []
        );
    }

    private readonly Regex _cleanPathRegex = new(@"\[\{\d+\}\]", RegexOptions.Compiled, TimeSpan.FromMilliseconds(10));

    /// <summary>
    /// Translates the app's text resource for the key, or the built-in default text when the app has none.
    /// </summary>
    /// <param name="key">Id of the text resource</param>
    /// <param name="language">Language for the text</param>
    /// <param name="state">State for variables that look something up in the instance</param>
    /// <param name="context">The component that shows the text</param>
    /// <param name="customTextParameters">Extra parameters for the text</param>
    /// <param name="openTexts">The texts that this one is a variable in</param>
    private async Task<string?> Translate(
        string key,
        string? language,
        LayoutEvaluatorState? state,
        ComponentContext? context,
        Dictionary<string, string>? customTextParameters,
        ImmutableStack<string> openTexts
    )
    {
        openTexts = openTexts.Push(key);
        if (key == "appName")
        {
            return await GetAppName(language, state, context, customTextParameters, openTexts);
        }

        var resourceElement = await GetTextResourceElement(key, language);
        if (resourceElement is null)
        {
            // Built-in texts have nb, nn and en. Any other language gets the en text, while its variables are
            // still translated in the requested language.
            language ??= LanguageConst.Nb;
            var textLanguage = language is LanguageConst.Nb or LanguageConst.Nn ? language : LanguageConst.En;
            if (BuiltInTextResources.Find(key, textLanguage) is { } template)
            {
                return await ApplyTemplate(key, template, language, state, context, customTextParameters, openTexts);
            }
        }

        return await ReplaceVariables(resourceElement, state, context, customTextParameters, language, openTexts);
    }

    /// <summary>
    /// The first of the app's names that is not blank, in the same order as in the frontend: the text appName, the text
    /// ServiceName that earlier apps have, the title in the application metadata, and the title in bokmål. A text can be
    /// blank only because a variable in it is.
    /// </summary>
    private async Task<string> GetAppName(
        string? language,
        LayoutEvaluatorState? state,
        ComponentContext? context,
        Dictionary<string, string>? customTextParameters,
        ImmutableStack<string> openTexts
    )
    {
        foreach (string key in new[] { "appName", "ServiceName" })
        {
            var resourceElement = await GetTextResourceElement(key, language);
            var name = await ReplaceVariables(
                resourceElement,
                state,
                context,
                customTextParameters,
                language,
                openTexts.Push(key)
            );
            if (!string.IsNullOrWhiteSpace(name))
            {
                return name;
            }
        }

        Dictionary<string, string> title = _appMetadata?.ApplicationMetadata?.Title ?? [];
        string?[] titles =
        [
            title.GetValueOrDefault(language ?? LanguageConst.Nb),
            title.GetValueOrDefault(LanguageConst.Nb),
            .. title.Values,
        ];
        return Array.Find(titles, name => !string.IsNullOrWhiteSpace(name)) ?? _app;
    }

    /// <summary>
    /// Resolves the template's variables and fills them in.
    /// </summary>
    private async Task<string> ApplyTemplate(
        string key,
        TextTemplate template,
        string language,
        LayoutEvaluatorState? state,
        ComponentContext? context,
        Dictionary<string, string>? customTextParameters,
        ImmutableStack<string> openTexts
    )
    {
        var values = new string[template.Variables.Length];
        for (var i = 0; i < values.Length; i++)
        {
            var source = template.Variables[i];
            values[i] =
                await EvaluateSource(key, source, state, language, context, customTextParameters, openTexts)
                ?? source.DefaultValue
                ?? KeyAsWritten(source);
        }

        return template.Apply(values);
    }

    private async Task<string?> EvaluateSource(
        string textResourceId,
        TextVariableSource source,
        LayoutEvaluatorState? state,
        string language,
        ComponentContext? context,
        Dictionary<string, string>? customTextParameters,
        ImmutableStack<string> openTexts
    ) =>
        source switch
        {
            TextVariableSource.CustomTextParameter parameter => customTextParameters?.GetValueOrDefault(parameter.Name),
            TextVariableSource.Text text => await EvaluateText(
                textResourceId,
                text.TextKey,
                state,
                language,
                context,
                customTextParameters,
                openTexts
            ),
            TextVariableSource.DataModel dataModel => await EvaluateDataModel(
                textResourceId,
                dataModel.DataType ?? "default",
                dataModel.Field,
                state,
                context
            ),
            TextVariableSource.InstanceContext instanceContext => await EvaluateInstanceContext(
                textResourceId,
                InstanceContextKeyName(instanceContext.Key),
                state
            ),
            TextVariableSource.ApplicationSetting setting => EvaluateApplicationSetting(
                textResourceId,
                setting.Key,
                state
            ),
            TextVariableSource.Unsupported unsupported => LogUnsupportedDataSource(
                textResourceId,
                unsupported.DataSource
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(source), source, "Unknown text variable source"),
        };

    /// <summary>
    /// The variable's key as it would be written in a text resource, shown when it has no value and no default value.
    /// </summary>
    private static string KeyAsWritten(TextVariableSource source) =>
        source switch
        {
            TextVariableSource.CustomTextParameter parameter => parameter.Name,
            TextVariableSource.Text text => text.TextKey,
            TextVariableSource.DataModel dataModel => dataModel.Field,
            TextVariableSource.InstanceContext instanceContext => InstanceContextKeyName(instanceContext.Key),
            TextVariableSource.ApplicationSetting setting => setting.Key,
            TextVariableSource.Unsupported unsupported => unsupported.Key,
            _ => throw new ArgumentOutOfRangeException(nameof(source), source, "Unknown text variable source"),
        };

    private static string InstanceContextKeyName(InstanceContextKey key) =>
        key switch
        {
            InstanceContextKey.InstanceOwnerPartyId => "instanceOwnerPartyId",
            InstanceContextKey.AppId => "appId",
            InstanceContextKey.InstanceId => "instanceId",
            InstanceContextKey.InstanceOwnerPartyType => "instanceOwnerPartyType",
            _ => throw new ArgumentOutOfRangeException(nameof(key), key, "Unknown instance context key"),
        };

    private async Task<string?> ReplaceVariables(
        TextResourceElement? resourceElement,
        LayoutEvaluatorState? state,
        ComponentContext? context,
        Dictionary<string, string>? customTextParameters,
        string? language, // language is also available in state, but we pass it explicitly for cases where state is null
        ImmutableStack<string> openTexts
    )
    {
        var value = resourceElement?.Value;
        if (value is not null && resourceElement?.Variables?.Count > 0)
        {
            var index = 0;
            foreach (var variable in resourceElement.Variables)
            {
                var replacement =
                    await EvaluateTextVariable(
                        resourceElement.Id,
                        variable.DataSource,
                        variable.Key,
                        state,
                        language,
                        context,
                        customTextParameters,
                        openTexts
                    ) ?? variable.DefaultValue;
                value = value.Replace("{" + index + "}", replacement ?? variable.Key);
                index++;
            }
        }

        return value;
    }

    private async Task<string?> EvaluateTextVariable(
        string textResourceId,
        string dataSource,
        string variableKey,
        LayoutEvaluatorState? state,
        string? language,
        ComponentContext? context,
        Dictionary<string, string>? customTextParameters,
        ImmutableStack<string> openTexts
    )
    {
        if (dataSource.StartsWith("dataModel.", StringComparison.Ordinal))
        {
            return await EvaluateDataModel(
                textResourceId,
                dataSource.Substring("dataModel.".Length),
                variableKey,
                state,
                context
            );
        }

        return dataSource switch
        {
            "instanceContext" => await EvaluateInstanceContext(textResourceId, variableKey, state),
            "applicationSettings" => EvaluateApplicationSetting(textResourceId, variableKey, state),
            "customTextParameters" => customTextParameters?.GetValueOrDefault(variableKey),
            "text" => await EvaluateText(
                textResourceId,
                variableKey,
                state,
                language,
                context,
                customTextParameters,
                openTexts
            ),
            _ => LogUnsupportedDataSource(textResourceId, dataSource),
        };
    }

    private async Task<string?> EvaluateDataModel(
        string textResourceId,
        string dataModelName,
        string path,
        LayoutEvaluatorState? state,
        ComponentContext? context
    )
    {
        var dataSource = $"dataModel.{dataModelName}";
        if (state == null)
        {
            return LogNotSupportedInContext(textResourceId, dataSource);
        }

        // For compatibility with docs, we allow {[0]} indexes in the path, even though we don't need them
        // when we know what part of the path is a list.
        var cleanPath = _cleanPathRegex.Replace(path, "");

        ModelBinding binding;
        if (dataModelName != "default")
        {
            binding = new ModelBinding() { DataType = dataModelName, Field = cleanPath };
        }
        else if (context is { Component: not null, DataElementIdentifier: not null })
        {
            // A component reads "default" in the data element of its folder, such as the subform it is in, like the
            // frontend does
            binding = new ModelBinding() { Field = cleanPath };
        }
        else
        {
            // Without a component, "default" is the data type of the layout-set. If there's no layout-set (e.g., some
            // service tasks), GetDefaultDataType() returns null.
            var defaultDataType =
                state.GetDefaultDataType()?.Id
                ?? throw new InvalidOperationException(
                    $"Text resource '{textResourceId}' uses 'dataModel.default' but no layout-set is available to determine the default data type. "
                        + "Use an explicit data type name instead (e.g., 'dataModel.MyDataType')."
                );
            binding = new ModelBinding() { DataType = defaultDataType, Field = cleanPath };
        }

        try
        {
            var fieldValue = ExpressionValue.FromObject(await state.LookUpModelData(binding, context));

            return fieldValue.ToStringForText();
        }
        catch (Exception e)
        {
            // Errors getting data from the data model should not break text resource rendering
            _logger.LogWarning(
                e,
                "Error getting value for text resource variable with dataSource "
                    + "'{altinn.text_resource.variable.data_source}' and key '{altinn.text_resource.variable.key}'. "
                    + "In text resource with id = {altinn.text_resource.id}",
                dataSource,
                path,
                textResourceId
            );
            return null;
        }
    }

    private async Task<string?> EvaluateInstanceContext(
        string textResourceId,
        string key,
        LayoutEvaluatorState? state
    ) =>
        state == null
            ? LogNotSupportedInContext(textResourceId, "instanceContext")
            : await state.FindInstanceContext(key);

    private string? EvaluateApplicationSetting(string textResourceId, string key, LayoutEvaluatorState? state) =>
        state == null ? LogNotSupportedInContext(textResourceId, "applicationSettings") : state.GetFrontendSetting(key);

    private async Task<string?> EvaluateText(
        string textResourceId,
        string textKey,
        LayoutEvaluatorState? state,
        string? language,
        ComponentContext? context,
        Dictionary<string, string>? customTextParameters,
        ImmutableStack<string> openTexts
    )
    {
        if (openTexts.Contains(textKey))
        {
            _logger.LogWarning(
                "Text resource variable with dataSource 'text' cannot reference a text that it is part of. In text "
                    + "resource with id = {altinn.text_resource.id}",
                textResourceId
            );
            return null;
        }
        return await Translate(
            textKey,
            state is null ? language : state.GetLanguage(),
            state,
            context,
            customTextParameters,
            openTexts
        );
    }

    private string? LogNotSupportedInContext(string textResourceId, string dataSource)
    {
        _logger.LogWarning(
            "Text resource variable with dataSource '{altinn.text_resource.variable.data_source}' is not supported in "
                + "this context. In text resource with id = {altinn.text_resource.id}",
            dataSource,
            textResourceId
        );
        return null;
    }

    private string? LogUnsupportedDataSource(string textResourceId, string dataSource)
    {
        _logger.LogWarning(
            "Text resource variable with dataSource '{altinn.text_resource.variable.data_source}' is not supported. "
                + "Only 'dataModel.*', instanceContext, applicationSettings, text and customTextParameters is "
                + "supported. In text resource with id = {altinn.text_resource.id}",
            dataSource,
            textResourceId
        );
        return null;
    }

    private async Task<TextResourceElement?> GetTextResourceElement(string key, string? language)
    {
        language ??= LanguageConst.Nb;
        var texts = await GetTextsByKey(language);

        if (texts is null && language != LanguageConst.Nb)
        {
            texts = await GetTextsByKey(LanguageConst.Nb);
        }
        return texts?.GetValueOrDefault(key);
    }

    /// <summary>
    /// The app's texts in the language by key, or null when it has none. Cached until the app files are reloaded.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, TextResourceElement>?> GetTextsByKey(string language)
    {
        // Read before the texts: if the files are reloaded in between, the texts are cached for the old snapshot and
        // read again
        AppFiles files = _appFiles.Current;
        CachedTexts? cached = _cached;
        if (cached is null || !ReferenceEquals(cached.Source, files))
        {
            _cached = cached = new CachedTexts(files, new(StringComparer.Ordinal));
        }

        if (cached.ByLanguage.TryGetValue(language, out var texts))
        {
            return texts;
        }

        TextResource? textResource = await _appResources.GetTexts(_org, _app, language);
        if (textResource is null)
        {
            // Not cached, since the language comes from the request and could be anything
            return null;
        }

        var textsByKey = new Dictionary<string, TextResourceElement>(StringComparer.Ordinal);
        foreach (var element in textResource.Resources)
        {
            // Some apps have the same key twice, and the frontend shows the last one
            if (element?.Id is not null)
            {
                textsByKey[element.Id] = element;
            }
        }

        cached.ByLanguage[language] = textsByKey;
        return textsByKey;
    }

    private sealed record CachedTexts(
        AppFiles Source,
        ConcurrentDictionary<string, IReadOnlyDictionary<string, TextResourceElement>> ByLanguage
    );

    /// <summary>
    /// Get the translated value of a text resource
    /// </summary>
    /// <param name="key">Id of the text resource. If null, returns null.</param>
    /// <param name="language">Language for the text. If omitted, 'nb' will be used</param>
    /// <returns>The value of the text resource in the specified language or null</returns>
    /// <exception cref="ArgumentException">If the text resource with the specified key does not exist</exception>
    public async Task<string?> TranslateTextKeyLenient(string? key, string? language)
    {
        if (string.IsNullOrEmpty(key))
        {
            return null;
        }

        return await TranslateTextKey(key, language, null);
    }
}
