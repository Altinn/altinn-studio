using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Authorization.ABAC.Xacml;
using Altinn.Studio.Designer.Helpers;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.TypedHttpClients.AltinnAuthorization;
using Altinn.Studio.PolicyAdmin;
using Altinn.Studio.PolicyAdmin.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PolicyAdmin.Models;

namespace Altinn.Studio.Designer.Controllers;

[ApiController]
[Route("/designer/api/{org}/{app:regex(^(?!datamodels$)[[a-z]][[a-z0-9-]]{{1,28}}[[a-z0-9]]$)}/policy")]
public class PolicyController : ControllerBase
{
    private readonly IRepository _repository;
    private readonly IPolicyOptions _policyOptions;

    public PolicyController(IRepository repository, IPolicyOptions policyOptions)
    {
        _repository = repository;
        _policyOptions = policyOptions;
    }

    /// <summary>
    /// Gets the application policy, url Get "/designer/api/org/app/
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <returns>The updated application metadata</returns>
    [HttpGet]
    [Route("")]
    public ActionResult GetAppPolicy(string org, string app)
    {
        XacmlPolicy xacmlPolicy = _repository.GetPolicy(org, app, null);

        if (xacmlPolicy == null)
        {
            return Ok(new ResourcePolicy());
        }

        ResourcePolicy resourcePolicy = PolicyConverter.ConvertPolicy(xacmlPolicy);

        return Ok(resourcePolicy);
    }

    /// <summary>
    /// Gets the resource policy, url GET "/designer/api/org/app/{resourceid}.
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="resourceid">The resource Id for the connected policy</param>
    /// <returns>The updated application metadata</returns>
    [HttpGet]
    [Authorize]
    [Route("{resourceid}")]
    public ActionResult GetResourcePolicy(string org, string app, string resourceid)
    {
        string resourceFileStructureName = ResourceAdminHelper.GetResourceFileStructureName(resourceid);
        XacmlPolicy xacmlPolicy = _repository.GetPolicy(org, app, resourceFileStructureName);

        if (xacmlPolicy == null)
        {
            return Ok(new ResourcePolicy());
        }

        ResourcePolicy resourcePolicy = PolicyConverter.ConvertPolicy(xacmlPolicy);

        return Ok(resourcePolicy);
    }

    /// <summary>
    /// Puts the application policy, url PUT "/designer/api/org/app/apppolicy
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="applicationPolicy">The application metadata</param>
    /// <returns>The updated application metadata</returns>
    [HttpPut]
    [HttpPost]
    [Route("")]
    public async Task<ActionResult> UpdateApplicationPolicy(
        string org,
        string app,
        [FromBody] ResourcePolicy applicationPolicy
    )
    {
        XacmlPolicy xacmlPolicy = PolicyConverter.ConvertPolicy(applicationPolicy);

        await _repository.SavePolicy(org, app, null, xacmlPolicy);

        return Ok(applicationPolicy);
    }

    /// <summary>
    /// Adds a rule to the application policy, unless the policy already has a rule with the same id. Unlike saving the
    /// whole policy, this keeps the other rules' effects and conditions.
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="rule">The rule to add</param>
    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    [Route("rules")]
    public async Task<ActionResult> AddApplicationPolicyRule(string org, string app, [FromBody] PolicyRule rule)
    {
        if (!IsScopedToApp(rule, org, app))
        {
            return BadRequest(
                "The rule needs an id, at least one subject and action, and resources that all name this app."
            );
        }

        if (!System.IO.File.Exists(_repository.GetPolicyPath(org, app, null)))
        {
            return NotFound();
        }

        await _repository.AddPolicyRule(org, app, rule);
        return Ok();
    }

    /// <summary>
    /// Removes the Permit rules with the given id from the application policy. Deny rules are kept, since removing one
    /// would grant more, and the other rules keep their effects and conditions.
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="ruleId">The id of the rule to remove</param>
    [HttpDelete]
    [Authorize]
    [ValidateAntiForgeryToken]
    [Route("rules")]
    public async Task<ActionResult> RemoveApplicationPolicyRule(string org, string app, [FromQuery] string ruleId)
    {
        if (string.IsNullOrWhiteSpace(ruleId))
        {
            return BadRequest("The rule id is missing.");
        }

        if (!System.IO.File.Exists(_repository.GetPolicyPath(org, app, null)))
        {
            return NotFound();
        }

        await _repository.RemovePolicyRule(org, app, ruleId);
        return Ok();
    }

    private static bool IsScopedToApp(PolicyRule rule, string org, string app) =>
        !string.IsNullOrWhiteSpace(rule.RuleId)
        && HasValues(rule.Subject)
        && HasValues(rule.Actions)
        && rule.Resources is { Count: > 0 }
        && rule.Resources.TrueForAll(resource =>
            resource is not null
            && resource.Exists(value => NamesThis(value, "urn:altinn:org:", org, "[ORG]"))
            && resource.Exists(value => NamesThis(value, "urn:altinn:app:", app, "[APP]"))
        );

    private static bool HasValues(List<string>? values) =>
        values is { Count: > 0 } && values.TrueForAll(value => !string.IsNullOrWhiteSpace(value));

    // Deploying the policy replaces the placeholders with the app's org and name, as in the app template.
    private static bool NamesThis(string value, string prefix, string name, string placeholder) =>
        value == prefix + name || string.Equals(value, prefix + placeholder, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Puts the resource policy, url PUT "/designer/api/org/app/apppolicy
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="applicationPolicy">The application metadata</param>
    /// <param name="resourceid">The resource Id for the connected policy</param>
    /// <returns>The updated application metadata</returns>
    [HttpPut]
    [HttpPost]
    [Authorize]
    [Route("{resourceid}")]
    public async Task<ActionResult> UpdateResourcePolicy(
        string org,
        string app,
        string resourceid,
        [FromBody] ResourcePolicy applicationPolicy
    )
    {
        XacmlPolicy xacmlPolicy = PolicyConverter.ConvertPolicy(applicationPolicy);

        string resourceFileStructureName = ResourceAdminHelper.GetResourceFileStructureName(resourceid);
        await _repository.SavePolicy(org, app, resourceFileStructureName, xacmlPolicy);

        return Ok(applicationPolicy);
    }

    [HttpGet]
    [Route("validate")]
    public ActionResult ValidateAppPolicy(string org, string app)
    {
        XacmlPolicy xacmlPolicy = _repository.GetPolicy(org, app, null);

        ResourcePolicy resourcePolicy = PolicyConverter.ConvertPolicy(xacmlPolicy);
        ValidationProblemDetails vpd = ValidatePolicy(resourcePolicy);
        if (vpd.Errors.Count == 0)
        {
            vpd.Status = 200;
        }
        return Ok(vpd);
    }

    [HttpGet]
    [Route("validate/{resourceid}")]
    public ActionResult ValidateResourcePolicy(string org, string app, string resourceid)
    {
        string resourceFileStructureName = ResourceAdminHelper.GetResourceFileStructureName(resourceid);
        XacmlPolicy xacmlPolicy = _repository.GetPolicy(org, app, resourceFileStructureName);
        if (xacmlPolicy == null)
        {
            ModelState.AddModelError("policy", "policyerror.missingpolicy");
            ValidationProblemDetails missigPolicyValidation = ProblemDetailsFactory.CreateValidationProblemDetails(
                HttpContext,
                ModelState
            );
            missigPolicyValidation.Status = 404;

            return Ok(missigPolicyValidation);
        }

        ResourcePolicy resourcePolicy = PolicyConverter.ConvertPolicy(xacmlPolicy);
        ValidationProblemDetails vpd = ValidatePolicy(resourcePolicy);
        if (vpd.Errors.Count == 0)
        {
            vpd.Status = 200;
        }
        return Ok(vpd);
    }

    [HttpGet]
    [Route("subjectoptions")]
    public async Task<ActionResult> GetSubjectOptions(string org, string app, CancellationToken cancellationToken)
    {
        List<SubjectOption> subjectOptions = await _policyOptions.GetSubjectOptions(cancellationToken);
        return Ok(subjectOptions);
    }

    [HttpGet]
    [Route("accesspackageoptions")]
    public async Task<ActionResult> GetAccessPackageOptions(string org, string app, CancellationToken cancellationToken)
    {
        List<AccessPackageAreaGroup> accessPackageOptions = await _policyOptions.GetAccessPackageOptions(
            cancellationToken
        );
        return Ok(accessPackageOptions);
    }

    private ValidationProblemDetails ValidatePolicy(ResourcePolicy policy)
    {
        if (policy.Rules == null || policy.Rules.Count == 0)
        {
            ModelState.AddModelError("policy.rules", "policyerror.norules");
        }

        int ruleIndex = 0;
        foreach (PolicyRule rule in policy.Rules!)
        {
            if (
                (rule.Subject == null || rule.Subject.Count == 0)
                && (rule.AccessPackages == null || rule.AccessPackages.Count == 0)
            )
            {
                ModelState.AddModelError($"policy.rules[{ruleIndex}]", "policyerror.missingsubject");
            }

            if (rule.Actions == null || rule.Actions.Count == 0)
            {
                ModelState.AddModelError($"policy.rules[{ruleIndex}]", "policyerror.missingaction");
            }

            if (rule.Resources == null || rule.Resources.Count == 0)
            {
                ModelState.AddModelError($"policy.rules[{ruleIndex}]", "policyerror.missingresource");
            }

            ruleIndex++;
        }

        ValidationProblemDetails details = ProblemDetailsFactory.CreateValidationProblemDetails(
            HttpContext,
            ModelState
        );

        return details;
    }
}
