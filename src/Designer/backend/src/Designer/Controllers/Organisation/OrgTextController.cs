using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Helpers;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Services.Interfaces.Checkouts;
using Altinn.Studio.Designer.Services.Interfaces.Organisation;
using LibGit2Sharp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Altinn.Studio.Designer.Controllers.Organisation;

/// <summary>
/// Controller for text resources on organization level
/// </summary>
[ApiController]
[Authorize]
[AutoValidateAntiforgeryToken]
[Route("designer/api/{org}/text")]
public class OrgTextController : ControllerBase
{
    private readonly IOrgTextsService _orgTextsService;
    private readonly IRepoCheckout _checkout;

    /// <summary>
    /// Initializes a new instance of the <see cref="OrgTextController"/> class.
    /// </summary>
    /// <param name="orgTextsService">The texts service.</param>
    /// <param name="checkout">Holds the lock on the checkout while its files change.</param>
    public OrgTextController(IOrgTextsService orgTextsService, IRepoCheckout checkout)
    {
        _orgTextsService = orgTextsService;
        _checkout = checkout;
    }

    /// <summary>
    /// Returns a JSON resource file for the given language code
    /// </summary>
    /// <param name="org">Unique identifier of the organization.</param>
    /// <param name="languageCode">The resource language id (for example <code>nb, en</code>)</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>The JSON config</returns>
    [HttpGet]
    [Route("language/{languageCode}")]
    public async Task<ActionResult<TextResource>> GetResources(
        string org,
        string languageCode,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);
        try
        {
            TextResource textResource = await _orgTextsService.GetText(org, developer, languageCode, cancellationToken);
            return Ok(textResource);
        }
        catch (NotFoundException)
        {
            return NoContent();
        }
    }

    /// <summary>
    /// Save a resource file
    /// </summary>
    /// <param name="jsonData">The JSON Data</param>
    /// <param name="languageCode">The resource language id (for example <code>nb, en</code> )</param>
    /// <param name="org">Unique identifier of the organization.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>The updated resource file</returns>
    [HttpPost]
    [Route("language/{languageCode}")]
    public async Task<ActionResult<TextResource>> CreateResource(
        [FromBody] TextResource jsonData,
        string languageCode,
        string org,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);

        try
        {
            await using IRepoEdit<IContentFiles> edit = await _checkout.Edit<IContentFiles>(
                AltinnRepoEditingContext.FromOrgRepoDeveloper(org, RepositoryNames.Content(org), developer),
                cancellationToken
            );
            await _orgTextsService.SaveText(edit.Files, jsonData, languageCode, cancellationToken);
            TextResource textResource = await _orgTextsService.GetText(org, developer, languageCode, cancellationToken);
            return Ok(textResource);
        }
        catch (ArgumentException e)
        {
            return BadRequest(e.Message);
        }
    }

    /// <summary>
    /// Method to update multiple texts for given keys and a given
    /// language in the text resource files.
    /// Non-existing keys will be added.
    /// </summary>
    /// <param name="org">Unique identifier of the organization.</param>
    /// <param name="keysTexts">List of Key/Value pairs that should be updated or added if not present.</param>
    /// <param name="languageCode">The languageCode for the text resource file that is being edited.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>The updated resource file</returns>
    [HttpPatch]
    [Route("language/{languageCode}")]
    public async Task<ActionResult<TextResource>> UpdateResource(
        string org,
        [FromBody] Dictionary<string, string> keysTexts,
        string languageCode,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);

        try
        {
            await using IRepoEdit<IContentFiles> edit = await _checkout.Edit<IContentFiles>(
                AltinnRepoEditingContext.FromOrgRepoDeveloper(org, RepositoryNames.Content(org), developer),
                cancellationToken
            );
            await _orgTextsService.UpdateTextsForKeys(edit.Files, keysTexts, languageCode, cancellationToken);
            TextResource textResource = await _orgTextsService.GetText(org, developer, languageCode, cancellationToken);
            return Ok(textResource);
        }
        catch (ArgumentException exception)
        {
            return BadRequest(exception.Message);
        }
        catch (NotFoundException)
        {
            return BadRequest($"The text resource, resource.{languageCode}.json, could not be updated.");
        }
    }

    /// <summary>
    /// Gets all languages available for the given organization.
    /// </summary>
    /// <param name="org">The organization name</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>List of language codes</returns>
    [HttpGet]
    [Route("languages")]
    public ActionResult<List<string>> GetLanguages(string org, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);

        List<string> languages = _orgTextsService.GetLanguages(org, developer, cancellationToken);

        if (languages.Count > 0)
        {
            return Ok(languages);
        }
        return NoContent();
    }
}
