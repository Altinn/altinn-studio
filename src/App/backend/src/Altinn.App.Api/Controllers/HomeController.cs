using System.Text.Json;
using System.Text.Json.Serialization;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Extensions;
using Altinn.App.Core.Features.Auth;
using Altinn.App.Core.Features.Bootstrap;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Models;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Immutable = Altinn.App.Core.Models.Immutable;

namespace Altinn.App.Api.Controllers;

/// <summary>
/// Provides access to the default home view.
/// </summary>
[Route("{org}/{app}")]
internal class HomeController : Controller
{
    private readonly IAntiforgery _antiforgery;
    private readonly IOptionsMonitor<PlatformFrontendSettings> _platformFrontendSettings;
    private readonly IWebHostEnvironment _env;
    private readonly AppSettings _appSettings;
    private readonly IAppResources _appResources;
    private readonly IAppFiles _appFiles;
    private readonly AppIdentifier _appId;
    private readonly ILogger<HomeController> _logger;
    private readonly List<string> _onEntryWithInstance = new List<string> { "new-instance", "select-instance" };
    private readonly BootstrapGlobalService _bootstrapGlobalService;
    private readonly IIndexPageGenerator _indexPageGenerator;
    private readonly IAuthenticationContext _authenticationContext;

    /// <summary>
    /// Initialize a new instance of the <see cref="HomeController"/> class.
    /// </summary>
    /// <param name="serviceProvider">The serviceProvider service used to inject internal services.</param>
    /// <param name="antiforgery">The anti forgery service.</param>
    /// <param name="env">The current environment.</param>
    /// <param name="appSettings">The application settings.</param>
    /// <param name="appResources">The application resources service.</param>
    /// <param name="appFiles">The app files.</param>
    /// <param name="appId">The configured AppId</param>
    /// <param name="logger">The logger for the controller.</param>
    public HomeController(
        IServiceProvider serviceProvider,
        IAntiforgery antiforgery,
        IWebHostEnvironment env,
        IOptions<AppSettings> appSettings,
        IAppResources appResources,
        IAppFiles appFiles,
        AppIdentifier appId,
        ILogger<HomeController> logger
    )
    {
        _antiforgery = antiforgery;
        _env = env;
        _appSettings = appSettings.Value;
        _appResources = appResources;
        _appFiles = appFiles;
        _appId = appId;
        _bootstrapGlobalService = serviceProvider.GetRequiredService<BootstrapGlobalService>();
        _indexPageGenerator = serviceProvider.GetRequiredService<IIndexPageGenerator>();
        _authenticationContext = serviceProvider.GetRequiredService<IAuthenticationContext>();
        _platformFrontendSettings = serviceProvider.GetRequiredService<IOptionsMonitor<PlatformFrontendSettings>>();
        _logger = logger;
    }

    /// <summary>
    /// Returns the index view with references to the React app.
    /// </summary>
    /// <param name="dontChooseReportee">Parameter to indicate disabling of reportee selection in Altinn Portal.</param>
    /// <param name="returnUrl">Custom returnUrl param that will be verified</param>
    /// <param name="lang">The chosen language to use for default text resources</param>
    [HttpGet]
    [Route("")]
    [Route("instance-selection")]
    [Route("party-selection")]
    [Route("party-selection/{errorCode}")]
    [Route("{pageName:int}")]
    [Route("instance/{partyId}/{instanceGuid}")]
    [Route("instance/{partyId}/{instanceGuid}/{*rest}")]
    public async Task<IActionResult> Index(
        [FromQuery] bool dontChooseReportee,
        [FromQuery] string? returnUrl,
        [FromQuery] string? lang = null
    )
    {
        // See comments in the configuration of Antiforgery in MvcConfiguration.cs.
        var tokens = _antiforgery.GetAndStoreTokens(HttpContext);
        if (tokens.RequestToken != null)
        {
            HttpContext.Response.Cookies.Append(
                "XSRF-TOKEN",
                tokens.RequestToken,
                new CookieOptions
                {
                    HttpOnly = false, // Make this cookie readable by Javascript.
                }
            );
        }

        if (await ShouldShowAppView())
        {
            var partyRedirect = await GetPartySelectionRedirect();
            if (partyRedirect is not null)
            {
                return partyRedirect;
            }

            if (_indexPageGenerator.HasLegacyIndexCshtml)
            {
                ViewBag.org = _appId.Org;
                ViewBag.app = _appId.App;
                return PartialView("Index");
            }

            string? frontendVersion = Request.Query[FrontendVersionOverride.QueryParameterName].FirstOrDefault();
            string? appFrontendAssetBaseUrlOverride =
                FrontendVersionOverride.GetAssetBaseUrl(frontendVersion, AltinnEnvironments.GetHostingEnvironment(_env))
                ?? (
                    _env.IsDevelopment() && !string.IsNullOrWhiteSpace(_appSettings.AppFrontendAssetBaseUrl)
                        ? _appSettings.AppFrontendAssetBaseUrl.Trim().TrimEnd('/')
                        : null
                );

            var appGlobalState = await _bootstrapGlobalService.GetGlobalState(_appId.Org, _appId.App, returnUrl, lang);
            var html = await _indexPageGenerator.Generate(
                _appId.Org,
                _appId.App,
                appGlobalState,
                appFrontendAssetBaseUrlOverride
            );
            return Content(html, "text/html; charset=utf-8");
        }

        string scheme = _env.IsDevelopment() ? "http" : "https";
        string redirectUrl = LoginUrl($"{scheme}://{Request.Host}/{_appId.Org}/{_appId.App}");

        if (!string.IsNullOrEmpty(_appSettings.AppOidcProvider))
        {
            redirectUrl += QuerySeparator(redirectUrl) + "iss=" + _appSettings.AppOidcProvider;
        }

        if (dontChooseReportee)
        {
            redirectUrl += QuerySeparator(redirectUrl) + "DontChooseReportee=true";
        }

        return Redirect(redirectUrl);
    }

    /// <summary>
    ///
    /// </summary>
    /// <param name="DataModelName"></param>
    /// <param name="AppId"></param>
    /// <param name="PrefillFields"></param>
    public record QueryParamInit(
        [property: JsonPropertyName("dataModelName")] string DataModelName,
        [property: JsonPropertyName("appId")] string AppId,
        [property: JsonPropertyName("prefillFields")] Dictionary<string, string> PrefillFields
    );

    /// <summary>
    /// Sets query parameters in frontend session storage for later use in prefill of stateless apps
    /// </summary>
    /// <remarks>
    /// Only parameters specified in [dataTypeId].prefill.json will be accepted.
    /// Returns an HTML document with a small javascript that will set session variables in frontend and redirect to the app.
    /// </remarks>
    [HttpGet]
    [ProducesResponseType(typeof(string), StatusCodes.Status200OK, "text/html")]
    [ProducesResponseType(typeof(string), StatusCodes.Status400BadRequest, "text/plain")]
    [Route("set-query-params")]
    public async Task<IActionResult> SetQueryParams()
    {
        Immutable.ApplicationMetadata application = _appFiles.ApplicationMetadata;
        if (!IsStatelessApp(application))
        {
            return BadRequest("You can only use query params with a stateless task.");
        }

        var prefillData = new List<QueryParamInit>();

        foreach (var dataTypeId in application.DataTypes.Keys)
        {
            var prefillJson = _appResources.GetPrefillJson(dataTypeId);
            if (prefillJson is null)
                continue;
            using var jsonDoc = JsonDocument.Parse(prefillJson, AppFileJson.DocumentOptions);
            if (!jsonDoc.RootElement.TryGetProperty("QueryParameters", out var allowedQueryParams))
                continue;
            if (allowedQueryParams.ValueKind != JsonValueKind.Object)
                throw new Exception($"Invalid {dataTypeId}.prefill.json, \"QueryParameters\" must be an object.");

            var prefillForType = allowedQueryParams
                .EnumerateObject()
                .Where(param => Request.Query.ContainsKey(param.Name))
                .ToDictionary(param => param.Value.ToString(), param => Request.Query[param.Name].ToString());

            if (prefillForType.Count > 0)
            {
                prefillData.Add(new QueryParamInit(dataTypeId, application.Id, prefillForType));
            }
        }

        if (prefillData.Count == 0)
        {
            return BadRequest("Found no valid query params.");
        }

        string nonce = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));

        var htmlContent = $$"""
            <!DOCTYPE html>
            <html lang='en'>
            <head>
                <meta charset='UTF-8'>
                <meta name='viewport' content='width=device-width, initial-scale=1.0'>
                <title>Set Query Params</title>
            </head>
            <body>
                <script nonce='{{nonce}}'>
                  const prefillData = {{JsonSerializer.Serialize(prefillData)}}.map(entry => ({
                            ...entry,
                            created: new Date().toISOString()
                        }));
                    sessionStorage.setItem('queryParams', JSON.stringify(prefillData));
                    window.location.href = `${window.location.origin}/{{application.AppIdentifier.Org}}/{{application.AppIdentifier.App}}`;
                </script>
            </body>
            </html>
            """;

        Response.Headers["Content-Security-Policy"] = $"default-src 'self'; script-src 'nonce-{nonce}';";

        return Content(htmlContent, "text/html");
    }

    /// <summary>
    /// The login page, which returns the user to <paramref name="goTo"/>. It is the address the user's browser opens,
    /// so it comes from <c>PlatformFrontendSettings:LoginUrl</c>, never from an endpoint the app calls itself, which
    /// can point inside the runtime cluster.
    /// </summary>
    private string LoginUrl(string goTo)
    {
        string? template = _platformFrontendSettings.CurrentValue.LoginUrl;
        if (string.IsNullOrWhiteSpace(template))
        {
            throw new InvalidOperationException(
                "PlatformFrontendSettings:LoginUrl is not set, so the app cannot send the user to log in."
            );
        }

        return template.Replace("{goTo}", Uri.EscapeDataString(goTo), StringComparison.Ordinal);
    }

    private static string QuerySeparator(string url) => url.Contains('?', StringComparison.Ordinal) ? "&" : "?";

    private async Task<IActionResult?> GetPartySelectionRedirect()
    {
        // Only redirect for authenticated users
        if (_authenticationContext.Current is not Authenticated.User user)
        {
            return null;
        }

        // Don't redirect if the user is already on a party-selection or instance route
        var path = HttpContext.Request.Path.Value ?? "";
        if (
            path.Contains("/party-selection/", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith("/party-selection", StringComparison.OrdinalIgnoreCase)
            || path.Contains("/instance/", StringComparison.OrdinalIgnoreCase)
        )
        {
            return null;
        }

        Immutable.ApplicationMetadata application = _appFiles.ApplicationMetadata;

        if (IsStatelessApp(application))
        {
            Immutable.DataType? dataType = GetStatelessDataType(application);
            if (dataType?.AppLogic?.AllowAnonymousOnStateless == true)
            {
                return null;
            }
        }

        Authenticated.User.Details details;
        try
        {
            details = await user.LoadDetails(validateSelectedParty: true);
        }
        catch (AuthenticationContextException)
        {
            // Selected party doesn't exist or couldn't be loaded - redirect to party selection with error
            return Redirect($"/{_appId.Org}/{_appId.App}/party-selection/403");
        }

        // If the selected party is not valid, redirect to party-selection/403
        if (details.CanRepresent is null or false)
        {
            return Redirect($"/{_appId.Org}/{_appId.App}/party-selection/403");
        }

        // If no valid parties, redirect to party-selection error
        if (details.PartiesAllowedToInstantiate.Count == 0)
        {
            return Redirect($"/{_appId.Org}/{_appId.App}/party-selection/403");
        }

        // If only one valid party, no need to prompt
        if (details.PartiesAllowedToInstantiate.Count == 1)
        {
            return null;
        }

        // If promptForParty is "always", always redirect regardless of user preference
        if (string.Equals(application.PromptForParty, "always", StringComparison.OrdinalIgnoreCase))
        {
            return Redirect($"/{_appId.Org}/{_appId.App}/party-selection/explained");
        }

        // If promptForParty is "never", skip party selection
        if (string.Equals(application.PromptForParty, "never", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (details.Profile.ProfileSettingPreference?.DoNotPromptForParty == true)
        {
            return null;
        }

        // Default behavior with multiple parties: redirect to party selection
        return Redirect($"/{_appId.Org}/{_appId.App}/party-selection/explained");
    }

    private async Task<bool> ShouldShowAppView()
    {
        if (User?.Identity?.IsAuthenticated == true)
        {
            return true;
        }

        Immutable.ApplicationMetadata application = _appFiles.ApplicationMetadata;
        if (!IsStatelessApp(application))
        {
            return false;
        }

        Immutable.DataType? dataType = GetStatelessDataType(application);

        if (dataType?.AppLogic?.AllowAnonymousOnStateless == true)
        {
            return true;
        }

        return false;
    }

    private bool IsStatelessApp(Immutable.ApplicationMetadata application)
    {
        if (application.OnEntry?.Show is not { } show)
        {
            return false;
        }

        return !_onEntryWithInstance.Contains(show);
    }

    private Immutable.DataType? GetStatelessDataType(Immutable.ApplicationMetadata application)
    {
        var ui = _appResources.GetUiConfiguration();
        if (ui is null)
        {
            return null;
        }

        var onEntryFolderId = application.OnEntry?.Show;
        if (onEntryFolderId is null || !ui.Folders.TryGetValue(onEntryFolderId, out var layoutSettings))
        {
            return null;
        }

        if (
            layoutSettings.DefaultDataType is { } defaultDataType
            && application.DataTypes.TryGetValue(defaultDataType, out var dataType)
        )
        {
            return dataType;
        }

        return application.DataTypes.FirstOrDefault(d =>
                d.IsBoundToTask(onEntryFolderId) && d.AppLogic?.ClassRef is not null
            ) ?? application.DataTypes.FirstOrDefault(d => d.AppLogic?.ClassRef is not null);
    }
}
