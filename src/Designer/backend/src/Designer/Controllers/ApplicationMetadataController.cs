using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Filters;
using Altinn.Studio.Designer.Helpers;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.App;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Services.Interfaces.Checkouts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Altinn.Studio.Designer.Controllers;

/// <summary>
/// Controller for serving/editing the application metadata json file
/// </summary>
[ApiController]
[Authorize]
[AutoValidateAntiforgeryToken]
[Route("/designer/api/{org}/{app:regex(^(?!datamodels$)[[a-z]][[a-z0-9-]]{{1,28}}[[a-z0-9]]$)}/metadata")]
public class ApplicationMetadataController : ControllerBase
{
    private readonly IApplicationMetadataService _applicationMetadataService;
    private readonly IRepoCheckout _checkout;

    /// <summary>
    /// Initializes a new instance of the <see cref="ApplicationMetadataController"/> class.
    /// </summary>
    /// <param name="applicationMetadataService">The application metadata service</param>
    /// <param name="checkout">Holds the lock on the checkout while its files change.</param>
    public ApplicationMetadataController(IApplicationMetadataService applicationMetadataService, IRepoCheckout checkout)
    {
        _applicationMetadataService = applicationMetadataService;
        _checkout = checkout;
    }

    /// <summary>
    /// Gets the application metadata, url GET "/designer/api/org/app/metadata"
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <returns>The application metadata</returns>
    [HttpGet]
    [UseSystemTextJson]
    public async Task<ActionResult> GetApplicationMetadata(string org, string app)
    {
        ApplicationMetadata application = await _applicationMetadataService.GetApplicationMetadataFromRepository(
            org,
            app
        );
        if (application == null)
        {
            return NotFound();
        }

        return Ok(application);
    }

    /// <summary>
    /// Puts the application metadata, url PUT "/designer/api/org/app/metadata
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="applicationMetadata">The application metadata</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>The updated application metadata</returns>
    [HttpPut]
    [UseSystemTextJson]
    public async Task<ActionResult> UpdateApplicationMetadata(
        string org,
        string app,
        [FromBody] ApplicationMetadata applicationMetadata,
        CancellationToken cancellationToken = default
    )
    {
        await using IRepoEdit<IAppFiles> edit = await Edit(org, app, cancellationToken);
        await _applicationMetadataService.UpdateApplicationMetaDataLocally(edit.Files, applicationMetadata);
        ApplicationMetadata updatedApplicationMetadata =
            await _applicationMetadataService.GetApplicationMetadataFromRepository(org, app);
        return Ok(updatedApplicationMetadata);
    }

    /// <summary>
    /// Create an application metadata, url POST "/designer/api/org/app/metadata"
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>The created application metadata</returns>
    [HttpPost]
    [UseSystemTextJson]
    public async Task<ActionResult> CreateApplicationMetadata(
        string org,
        string app,
        CancellationToken cancellationToken = default
    )
    {
        await using IRepoEdit<IAppFiles> edit = await Edit(org, app, cancellationToken);
        bool applicationMetadataAlreadyExists = _applicationMetadataService.ApplicationMetadataExistsInRepository(
            org,
            app
        );
        if (applicationMetadataAlreadyExists)
        {
            return Conflict("ApplicationMetadata already exists.");
        }

        await _applicationMetadataService.CreateApplicationMetadata(edit.Files, app);
        ApplicationMetadata createdApplication = await _applicationMetadataService.GetApplicationMetadataFromRepository(
            org,
            app
        );
        if (createdApplication == null)
        {
            return StatusCode(500);
        }

        return Created($"/designer/api/{org}/{app}", createdApplication);
    }

    /// <summary>
    /// Adds the metadata for attachment
    /// </summary>
    /// <param name="applicationMetadata">the application meta data to be updated</param>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns></returns>
    [HttpPost]
    [Route("attachment-component")]
    public async Task<ActionResult> AddMetadataForAttachment(
        [FromBody] dynamic applicationMetadata,
        string org,
        string app,
        CancellationToken cancellationToken = default
    )
    {
        try
        {
            await using IRepoEdit<IAppFiles> edit = await Edit(org, app, cancellationToken);
            await _applicationMetadataService.AddMetadataForAttachment(edit.Files, applicationMetadata.ToString());
            return Ok("Metadata saved");
        }
        catch (IOException)
        {
            return BadRequest("Could not save metadata");
        }
    }

    /// <summary>
    /// Updates the metadata when changing the properties for attachment component
    /// </summary>
    /// <param name="applicationMetadata">the application meta data to be updated</param>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns></returns>
    [HttpPut]
    [Route("attachment-component")]
    public async Task<ActionResult> UpdateMetadataForAttachment(
        [FromBody] dynamic applicationMetadata,
        string org,
        string app,
        CancellationToken cancellationToken = default
    )
    {
        try
        {
            await using IRepoEdit<IAppFiles> edit = await Edit(org, app, cancellationToken);
            await _applicationMetadataService.UpdateMetadataForAttachment(edit.Files, applicationMetadata.ToString());
            return Ok("Metadata updated");
        }
        catch (IOException)
        {
            return BadRequest("Could not update metadata");
        }
    }

    /// <summary>
    /// Deletes the metadata for attachment
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="id">the id of the component</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns></returns>
    [HttpDelete]
    [Route("attachment-component")]
    public async Task<ActionResult> DeleteMetadataForAttachment(
        string org,
        string app,
        [FromBody] string id,
        CancellationToken cancellationToken = default
    )
    {
        try
        {
            await using IRepoEdit<IAppFiles> edit = await Edit(org, app, cancellationToken);
            await _applicationMetadataService.DeleteMetadataForAttachment(edit.Files, id);
            return Ok("Metadata deleted");
        }
        catch (IOException)
        {
            return BadRequest("Could not delete metadata");
        }
    }

    private Task<IRepoEdit<IAppFiles>> Edit(string org, string app, CancellationToken cancellationToken) =>
        _checkout.Edit<IAppFiles>(
            AltinnRepoEditingContext.FromOrgRepoDeveloper(
                org,
                app,
                AuthenticationHelper.GetDeveloperUserName(HttpContext)
            ),
            cancellationToken
        );
}
