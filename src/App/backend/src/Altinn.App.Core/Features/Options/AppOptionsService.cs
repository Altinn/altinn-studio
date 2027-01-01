using System.Text.RegularExpressions;
using Altinn.App.Core.Features.Options.Altinn3LibraryCodeList;
using Altinn.App.Core.Models;

namespace Altinn.App.Core.Features.Options;

/// <summary>
/// Service for handling app options aka code lists.
/// </summary>
internal sealed partial class AppOptionsService : IAppOptionsService
{
    private readonly AppOptionsFactory _appOptionsFactory;
    private readonly InstanceAppOptionsFactory _instanceAppOptionsFactory;
    private readonly IAltinn3LibraryCodeListService _libraryCodeLists;
    private readonly Telemetry? _telemetry;

    /// <summary>
    /// Initializes a new instance of the <see cref="AppOptionsService"/> class.
    /// </summary>
    public AppOptionsService(
        AppOptionsFactory appOptionsFactory,
        InstanceAppOptionsFactory instanceAppOptionsFactory,
        IAltinn3LibraryCodeListService libraryCodeLists,
        Telemetry? telemetry = null
    )
    {
        _appOptionsFactory = appOptionsFactory;
        _instanceAppOptionsFactory = instanceAppOptionsFactory;
        _libraryCodeLists = libraryCodeLists;
        _telemetry = telemetry;
    }

    /// <inheritdoc/>
    public async Task<AppOptions> GetOptions(
        string optionId,
        string? language,
        Dictionary<string, string> keyValuePairs
    )
    {
        using var activity = _telemetry?.StartGetOptionsActivity();
        return LibraryReference().Match(optionId) is { Success: true } reference
            ? await _libraryCodeLists.GetAppOptions(
                reference.Groups["org"].Value,
                reference.Groups["codeListId"].Value,
                reference.Groups["version"].Value,
                language,
                CancellationToken.None
            )
            : await _appOptionsFactory.GetOptionsProvider(optionId).GetAppOptions(language, keyValuePairs);
    }

    /// <inheritdoc/>
    public async Task<AppOptions?> GetOptions(
        InstanceIdentifier instanceIdentifier,
        string optionId,
        string? language,
        Dictionary<string, string> keyValuePairs
    )
    {
        using var activity = _telemetry?.StartGetOptionsActivity(instanceIdentifier);
        var appOptionsProvider = _instanceAppOptionsFactory.GetOptionsProvider(optionId);
        if (appOptionsProvider != null)
        {
            return await appOptionsProvider.GetInstanceAppOptions(instanceIdentifier, language, keyValuePairs);
        }

        return null;
    }

    /// <inheritdoc/>
    public bool IsInstanceAppOptionsProviderRegistered(string optionId)
    {
        return _instanceAppOptionsFactory.GetOptionsProvider(optionId) != null;
    }

    [GeneratedRegex(@"^lib\*\*(?<org>[a-zA-Z0-9]+)\*\*(?<codeListId>[a-zA-Z0-9_-]+)\*\*(?<version>[a-zA-Z0-9._-]+)$")]
    private static partial Regex LibraryReference();
}
