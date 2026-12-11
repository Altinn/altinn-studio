import { stringify as s } from 'qs';
import { PREVIEW_MOCK_PARTY_ID, PREVIEW_MOCK_INSTANCE_GUID } from '../constants';

// Base path
const basePath = '/designer';
const apiBasePath = `${basePath}/api`;
const apiBasePathV1 = `${apiBasePath}/v1`;

// Maskinporten
export const availableMaskinportenScopesPath = (org, app) => `${apiBasePath}/${org}/${app}/app-scopes/maskinporten`; // Get
export const selectedMaskinportenScopesPath = (org, app) => `${apiBasePath}/${org}/${app}/app-scopes`; // Get, Put
export const appSettingsPath = (org, app) => `${apiBasePathV1}/${org}/${app}/app-settings`; // Get, Put

// ApplicationMetadata
export const appMetadataPath = (org, app) => `${apiBasePath}/${org}/${app}/metadata`; // Get, Put, Post
export const appMetadataAttachmentPath = (org, app) => `${apiBasePath}/${org}/${app}/metadata/attachment-component`; // Post, Put, Delete

// App version
export const appVersionPath = (org, app) => `${apiBasePath}/${org}/${app}/app-development/app-version`; // Get

// UserOrgPermissions
export const userOrgPermissionsPath = (org) => `${apiBasePath}/user/org-permissions/${org}`;

// Config
export const serviceConfigPath = (org, app) => `${apiBasePath}/${org}/${app}/config`; // Get, Post

// DataModel
export const createDataModelPath = (org, app) => `${apiBasePath}/${org}/${app}/datamodels/new`; // Post
export const dataModelPath = (org, app, modelPath, saveOnly = false) =>
  `${apiBasePath}/${org}/${app}/datamodels/datamodel?${s({
    modelPath,
    saveOnly,
  })}`; // Get, Put, Delete
export const dataModelGenerationStatusPath = (org, app, modelPath) => `${apiBasePath}/${org}/${app}/datamodels/datamodel/generation-status?${s({ modelPath })}`; // Get
export const dataTypePath = (org, app, dataModelName) => `${apiBasePath}/${org}/${app}/datamodels/datamodel/${dataModelName}/dataType`; // Get, Put
export const dataModelsJsonPath = (org, app) => `${apiBasePath}/${org}/${app}/datamodels/json`; // Get
export const dataModelsXsdPath = (org, app) => `${apiBasePath}/${org}/${app}/datamodels/xsd`; // Get
export const dataModelsUploadPath = (org, app) => `${apiBasePath}/${org}/${app}/datamodels/upload`; // Post
export const replaceDataModelXsdPath = (org, app, modelPath) => `${apiBasePath}/${org}/${app}/datamodels/datamodel/xsd?${s({ modelPath })}`; // Put
export const dataModelAddXsdFromRepoPath = (org, app, filePath) => `${apiBasePath}/${org}/${app}/datamodels/xsd-from-repo?${s({ filePath })}`; // Post
export const dataModelPrefillPath = (org, app, modelPath) => `${apiBasePath}/${org}/${app}/datamodels/prefill?${s({ modelPath })}`; // Get, Put

// Deployment
// See frontend/app-development/utils/urlHelper.ts Deployments

// Feedback form
export const submitFeedbackPath = (org, app) => `${apiBasePath}/${org}/${app}/feedbackform/submit`; // Post

// FormEditor
export const ruleHandlerPath = (org, app, layoutSetName) => `${apiBasePath}/${org}/${app}/app-development/rule-handler?${s({ layoutSetName })}`; // Get, Post
export const widgetSettingsPath = (org, app) => `${apiBasePath}/${org}/${app}/app-development/widget-settings`; // Get
export const optionListPath = (org, app, optionsListId) => `${apiBasePath}/${org}/${app}/options/${optionsListId}`; // Get, Delete
export const optionListsPath = (org, app) => `${apiBasePath}/${org}/${app}/options/option-lists`; // Get
export const optionListReferencesPath = (org, app) => `${apiBasePath}/${org}/${app}/options/usage`; // Get
export const optionListIdsPath = (org, app) => `${apiBasePath}/${org}/${app}/options`; // Get
export const optionListUpdatePath = (org, app, optionsListId) => `${apiBasePath}/${org}/${app}/options/${optionsListId}`; // Put
export const optionListIdUpdatePath = (org, app, optionsListId) => `${apiBasePath}/${org}/${app}/options/change-name/${optionsListId}`; // Put
export const optionListUploadPath = (org, app) => `${apiBasePath}/${org}/${app}/options/upload`; // Post
export const importCodeListFromOrgPath = (org, app, codeListId) => `${apiBasePath}/${org}/${app}/options/import/${codeListId}`; // Post
export const ruleConfigPath = (org, app, layoutSetName) => `${apiBasePath}/${org}/${app}/app-development/rule-config?${s({ layoutSetName })}`; // Get, Post
export const appMetadataModelIdsPath = (org, app, onlyUnReferenced) => `${apiBasePath}/${org}/${app}/app-development/model-ids?${s({ onlyUnReferenced })}`; // Get
export const dataModelMetadataPath = (org, app, layoutSetName, dataModelName) => `${apiBasePath}/${org}/${app}/app-development/model-metadata?${s({ layoutSetName })}&${s({ dataModelName })}`; // Get
export const layoutNamesPath = (org, app) => `${apiBasePath}/${org}/${app}/app-development/layout-names`; // Get
export const layoutSetsPath = (org, app) => `${apiBasePath}/${org}/${app}/ui-folders/layout-sets`; // Get
export const layoutSetsV4Path = (org, app) => `${apiBasePath}/${org}/${app}/app-development/layout-sets`; // Get
export const layoutSetsExtendedV4Path = (org, app) => `${apiBasePath}/${org}/${app}/app-development/layout-sets/extended`; // Get
export const layoutSetPath = (org, app, layoutSetIdToUpdate) => `${apiBasePath}/${org}/${app}/app-development/layout-set/${layoutSetIdToUpdate}`; // Put, Delete
export const layoutSettingsPath = (org, app, layoutSetName) => `${apiBasePath}/${org}/${app}/app-development/layout-settings?${s({ layoutSetName })}`; // Get, Post
export const validationOnNavigationLayoutSetsPath = (org, app) => `${layoutSetsV4Path(org, app)}/validation-on-navigation`; // Get
export const validateNavigationLayoutSettingsPath = (org, app) => `${apiBasePath}/${org}/${app}/app-development/layout-settings/validation-on-navigation`; // Get, Post
export const validateNavigationPageSettingsPath = (org, app) => `${apiBasePath}/${org}/${app}/app-development/layout-settings/validation-on-navigation/pages`; // Get, Post
export const formLayoutsPath = (org, app, layoutSetName) => `${apiBasePath}/${org}/${app}/app-development/form-layouts?${s({ layoutSetName })}`; // Get
export const formLayoutPath = (org, app, layout, layoutSetName) => `${apiBasePath}/${org}/${app}/app-development/form-layout/${layout}?${s({ layoutSetName })}`; // Post, Delete
export const formLayoutNamePath = (org, app, layoutName, layoutSetName) => `${apiBasePath}/${org}/${app}/app-development/form-layout-name/${layoutName}?${s({ layoutSetName })}`; // Put
export const frontEndSettingsPath = (org, app) => `${apiBasePath}/${org}/${app}/app-development/front-end-settings`; // Get
export const layoutPath = (org, app, layoutSetName) => `${apiBasePath}/${org}/${app}/layouts/layoutSet/${layoutSetName}`;
export const layoutPagesPath = (org, app, layoutSetName, pageName) => `${layoutPath(org, app, layoutSetName)}/pages/${pageName ? pageName : ''}`;
export const layoutPageGroupsPath = (org, app, layoutSetName) => `${layoutPath(org, app, layoutSetName)}/page-groups/`;
export const layoutConvertToPageGroupsPath = (org, app, layoutSetName) => `${layoutPath(org, app, layoutSetName)}/convert-to-pagegroups/`;
export const layoutConvertToPageOrderPath = (org, app, layoutSetName) => `${layoutPath(org, app, layoutSetName)}/convert-to-pageorder/`;
export const taskNavigationGroupV4Path = (org, app) => `${apiBasePath}/${org}/${app}/task-navigation`; // Get, Post, Put, Delete
export const taskNavigationGroupPath = (org, app) => `${uiFoldersPath(org, app)}/settings/task-navigation`;
export const uiFoldersPath = (org, app) => `${apiBasePath}/${org}/${app}/ui-folders`;
export const uiFoldersLayoutSetsPath = (org, app) => `${uiFoldersPath(org, app)}/layout-sets`; // Post
export const uiFoldersLayoutSetPath = (org, app, layoutSetId) => `${uiFoldersPath(org, app)}/layout-sets/${layoutSetId}`; // Put, Delete
export const validationOnNavigationPath = (org, app) => `${uiFoldersPath(org, app)}/settings/validation-on-navigation`; // Get, Post, Delete
export const layoutSetsExtendedPath = (org, app) => `${uiFoldersPath(org, app)}/layout-sets/extended`; // Get

// Gitea
export const gitCommitPath = (org, app, commitId) => `/repos/${org}/${app}/commit/${commitId}`;
export const repositoryGitPath = (org, app) => `/repos/${org}/${app}.git`;
export const repositoryPath = (org, app) => `/repos/${org}/${app}`;
export const repositoryLayoutPath = (org, app, layout) => `/repos/${org}/${app}/src/branch/master/App/ui/form/layouts/${layout}.json`;
export const publishPath = (org, app) => `/editor/${org}/${app}/deploy`;
export const repositoryOwnerPath = (org) => `/repos/${org}`;
export const repositoryBasePath = () => `/repos`;

// Home
export const userLogoutAfterPath = () => `/Home/Logout`;

// Images
export const addImagePath = (org, app) => `${apiBasePath}/${org}/${app}/images`; // Post
export const imagePath = (org, app, imageFilePath) => `${apiBasePath}/${org}/${app}/images/${encodeURIComponent(imageFilePath)}`; // Get, Delete
export const validateImageFromExternalUrlPath = (org, app, url) => `${apiBasePath}/${org}/${app}/images/validate?${s({ url })}`; // Get
export const getImageFileNamesPath = (org, app) => `${apiBasePath}/${org}/${app}/images/fileNames`; // Get

// Library - org-level
export const orgLibraryPath = (org, path, reference) => `${apiBasePath}/${org}/shared-resources?${s({ path, reference })}`; // Get
export const orgLibraryUpdatePath = (org) => `${apiBasePath}/${org}/shared-resources`; // Put
export const orgCodeListsPath = (org) => `${apiBasePath}/${org}/code-lists`; // Get
export const orgCodeListPath = (org, codeListId) => `${apiBasePath}/${org}/code-lists/${codeListId}`; // Post, Put, Delete
export const orgCodeListPublishPath = (org) => `${apiBasePath}/${org}/code-lists/new/publish`; // Post
export const orgCodeListUpdateIdPath = (org, codeListId) => `${apiBasePath}/${org}/code-lists/change-name/${codeListId}`;
export const orgCodeListUploadPath = (org) => `${apiBasePath}/${org}/code-lists/upload`; // Post
export const orgTextResourcesPath = (org, language) => `${apiBasePath}/${org}/text/language/${language}`; // Get, patch, post
export const orgTextLanguagesPath = (org) => `${apiBasePath}/${org}/text/languages`; // Get
export const availableResourcesInOrgLibraryPath = (org, contentType) => `${apiBasePath}/${org}/content?${s({ contentType })}`; // Get
export const publishedResourcesPath = (org, path) => `${apiBasePath}/${org}/shared-resources/published?${s({ path })}`; // Get

// Organizations
export const orgsListPath = () => `${apiBasePath}/orgs`; // Get

// Preview
export const previewHash = (taskId, selectedLayout, instanceId) => `#/instance/${PREVIEW_MOCK_PARTY_ID}/${instanceId}/${taskId}/${selectedLayout}`;
export const previewPage = (org, app, selectedLayoutSet, taskId, selectedLayout, instanceId = PREVIEW_MOCK_INSTANCE_GUID) => `/app-specific-preview/${org}/${app}?${s({ selectedLayoutSet })}${taskId && instanceId ? previewHash(taskId, selectedLayout, instanceId) : ''}`;
export const previewSessionsPath = (org, app) => `${apiBasePath}/${org}/${app}/preview-sessions`; // Post
export const previewSessionInstancesPath = (org, app) => `${previewSessionsPath(org, app)}/instances`; // Post
// A page of an instance in a preview session. The session's URL is the app's root on the preview service's domain.
// Without a page, the app frontend shows the task's first.
export const previewSessionPage = (sessionUrl, instanceId, taskId, selectedLayout) => `${sessionUrl}instance/${instanceId}/${taskId}${selectedLayout ? `/${selectedLayout}` : ''}`;
export const previewSessionHashPage = (sessionUrl, instanceId, taskId, selectedLayout) => `${sessionUrl}#/instance/${instanceId}/${taskId}${selectedLayout ? `/${selectedLayout}` : ''}`;

// Release and Deployment
// See frontend/app-development/utils/urlHelper.ts Releases
export const releasesPath = (org, app, sortDirection) => `${apiBasePath}/${org}/${app}/releases?${s({ sortDirection })}`; // Get, Post
export const deploymentsPath = (org, app, sortDirection) => `${apiBasePath}/${org}/${app}/deployments?${s({ sortDirection })}`; // Get, Post
export const deployPermissionsPath = (org, app) => `${apiBasePath}/${org}/${app}/deployments/permissions`; // Get
export const envConfigPath = () => `${apiBasePath}/environments`; // Get
export const undeployAppFromEnvPath = (org, app) => `${apiBasePath}/${org}/${app}/deployments/undeploy`;
export const restartAppPath = (org, app) => `${apiBasePath}/${org}/${app}/deployments/restart`; // Post
export const appValidationPath = (org, app) => `${apiBasePath}/${org}/${app}/validation`;

// Repositories
export const branchStatusPath = (org, app, branch) => `${apiBasePath}/repos/repo/${org}/${app}/branches/branch?${s({ branch })}`; // Get
export const branchPath = (org, app, branchName) => `${apiBasePath}/repos/repo/${org}/${app}/branches/${branchName}`; // Delete
export const branchesPath = (org, app) => `${apiBasePath}/repos/repo/${org}/${app}/branches`; // Get, Post
export const checkoutBranchPath = (org, app) => `${apiBasePath}/repos/repo/${org}/${app}/checkout`; // Post
export const currentBranchPath = (org, app) => `${apiBasePath}/repos/repo/${org}/${app}/current-branch`; // Get
export const discardChangesPath = (org, app) => `${apiBasePath}/repos/repo/${org}/${app}/discard-changes`; // Post
export const copyAppPath = (org, sourceRepository, targetRepository, targetOrg) =>
  `${apiBasePath}/repos/repo/${org}/copy-app?${s({
    sourceRepository,
    targetRepository,
    targetOrg,
  })}`; // Post
export const createRepoPath = () => `${apiBasePath}/repos/create-app`; // Post
export const repoCommitPath = (org, app) => `${apiBasePath}/repos/repo/${org}/${app}/commit`; // Post
export const repoCommitPushPath = (org, app) => `${apiBasePath}/repos/repo/${org}/${app}/commit-and-push`; // Post
export const repoDownloadPath = (org, app, full) => `${apiBasePath}/repos/repo/${org}/${app}/contents.zip?${s({ full })}`;
export const repoLatestCommitPath = (org, app) => `${apiBasePath}/repos/repo/${org}/${app}/latest-commit`; // Get
export const repoMetaPath = (org, app) => `${apiBasePath}/repos/repo/${org}/${app}/metadata`; // Get
export const repoPullPath = (org, app) => `${apiBasePath}/repos/repo/${org}/${app}/pull`; // Get
export const repoPushPath = (org, app) => `${apiBasePath}/repos/repo/${org}/${app}/push`; // Post
export const repoResetPath = (org, app) => `${apiBasePath}/repos/repo/${org}/${app}/reset`; // Get
export const repoSearchPath = () => `${apiBasePath}/repos/search`; // Get
export const repoStatusPath = (org, app) => `${apiBasePath}/repos/repo/${org}/${app}/status`; // Get
export const repoDiffPath = (org, app) => `${apiBasePath}/repos/repo/${org}/${app}/diff`; // Get
export const reposListPath = (org) => `${apiBasePath}/repos/org/${org}`; // Get
export const stageFilePath = (org, app, filename) => `${apiBasePath}/repos/repo/${org}/${app}/stage/${filename}`; // Get

// Text - old
export const textLanguagesPath = (org, app) => `${apiBasePath}/${org}/${app}/text/languages`; // Get
export const textResourcesPath = (org, app, langCode) => `${apiBasePath}/${org}/${app}/text/language/${langCode}`; // Get, Post, Put, Delete
export const textResourceIdsPath = (org, app) => `${apiBasePath}/${org}/${app}/text/keys`; // Put

// Text - new

// User
export const userCurrentPath = () => `${apiBasePath}/user/current`; // Get
export const userReposPath = () => `${apiBasePath}/user/repos`; // Get
export const userStarredListPath = () => `${apiBasePath}/user/starred`; // Get
export const userStarredRepoPath = (org, app) => `${apiBasePath}/user/starred/${org}/${app}`; // Put, Delete

// Policy Editor app
export const appPolicyPath = (org, app) => `${apiBasePath}/${org}/${app}/policy`; // Get, Put
export const appPolicyRulesPath = (org, app) => `${apiBasePath}/${org}/${app}/policy/rules`; // Post
export const appPolicyRulePath = (org, app, ruleId) => `${appPolicyRulesPath(org, app)}?${s({ ruleId })}`; // Delete

// Resourceadm
export const resourcePolicyPath = (org, repo, id) => `${apiBasePath}/${org}/${repo}/policy/${id}`; // Get, Put
export const resourceSubjectsPath = (org, repo) => `${apiBasePath}/${org}/${repo}/policy/subjectoptions`; // Get
export const resourceAccessPackagesPath = (org, repo) => `${apiBasePath}/${org}/${repo}/policy/accesspackageoptions`; // Get
export const resourceAccessPackageServicesPath = (accessPackageUrn, env) => `${apiBasePath}/accesspackageservices/${accessPackageUrn}/${env}`; // Get
export const resourcePublishStatusPath = (org, repo, id) => `${apiBasePath}/${org}/resources/publishstatus/${repo}/${id}`; // Get
export const resourceEnvironmentsPath = (org) => `${apiBasePath}/${org}/resources/environments`; // Get
export const resourceListPath = (org, skipGiteaFields, skipParseJson) => `${apiBasePath}/${org}/resources/resourcelist?includeEnvResources=true&skipGiteaFields=${skipGiteaFields}&skipParseJson=${skipParseJson}`; // Get
export const altinn2ResourcePoliciesPath = (org, env) => `${apiBasePath}/${org}/resources/altinn2resourcepolicies/${env}`; // Get
export const publishResourcePolicyPath = (org, repo, id, env) => `${apiBasePath}/${org}/resources/publish/${repo}/${id}/${env}/policy`; // Post
export const resourceCreatePath = (org) => `${apiBasePath}/${org}/resources/addresource`; // Post
export const resourceSinglePath = (org, repo, id) => `${apiBasePath}/${org}/resources/${repo}/${id}`; // Get
export const resourceEditPath = (org, id) => `${apiBasePath}/${org}/resources/updateresource/${id}`; // Put
export const resourceValidatePolicyPath = (org, repo, id) => `${apiBasePath}/${org}/${repo}/policy/validate/${id}`; // Get
export const resourceValidateResourcePath = (org, repo, id) => `${apiBasePath}/${org}/resources/validate/${repo}/${id}`; // Get
export const publishResourcePath = (org, repo, id, env) => `${apiBasePath}/${org}/resources/publish/${repo}/${id}/${env}`; // Get
export const altinn2LinkServicesPath = (org, env) => `${apiBasePath}/${org}/resources/altinn2linkservices/${env}`; // Get
export const importResourceFromAltinn2Path = (org, env, serviceCode, serviceEdition) => `${apiBasePath}/${org}/resources/importresource/${serviceCode}/${serviceEdition}/${env}`; // Post
export const accessListsPath = (org, env, page) => `${apiBasePath}/${env}/${org}/resources/accesslist/${page ? `?page=${page}` : ''}`; // Get
export const allAccessListsPath = (org) => `${apiBasePath}/${org}/resources/allaccesslists/`; // Get
export const importResourceFromAltinn3Path = (org, resourceId, env) => `${apiBasePath}/${org}/resources/addexistingresource/${resourceId}/${env}`; // Post
export const createAccessListsPath = (org, env) => `${apiBasePath}/${env}/${org}/resources/accesslist/`; //  Post
export const accessListPath = (org, listId, env, etag = '') => `${apiBasePath}/${env}/${org}/resources/accesslist/${listId}${etag ? `?etag=${etag}` : ''}`; // Get, Patch, Delete
export const accessListMemberPath = (org, listId, env, page) => `${apiBasePath}/${env}/${org}/resources/accesslist/${listId}/members/${page ? `?page=${page}` : ''}`; // Get, Post, Delete
export const resourceAccessListsPath = (org, resourceId, env, page) => `${apiBasePath}/${env}/${org}/resources/${resourceId}/accesslists/${page ? `?page=${page}` : ''}`; // Get
export const resourceAccessListPath = (org, resourceId, listId, env) => `${apiBasePath}/${env}/${org}/resources/${resourceId}/accesslists/${listId}`; // Post, Delete, Patch
export const altinn2DelegationsCountPath = (org, serviceCode, serviceEdition, env) => `${apiBasePath}/${org}/resources/altinn2/delegationcount/${serviceCode}/${serviceEdition}/${env}`; // Get
export const altinn2DelegationsMigrationPath = (org, env) => `${apiBasePath}/${org}/resources/altinn2/delegationmigration/${env}`; // Post
export const consentTemplatesPath = (org) => `${apiBasePath}/${org}/resources/consenttemplates/`; // Get

// Preview
export const instancesPath = (org, app) => `/${org}/${app}/instances`;
export const createInstancePath = (org, app, partyId, taskId) => `${instancesPath(org, app)}?instanceOwnerPartyId=${partyId}&taskId=${taskId}`; // Post

// Process Editor
export const processEditorPath = (org, app) => `${apiBasePath}/${org}/${app}/process-modelling/process-definition`; // Get, Put
export const processEditorDataTypesChangePath = (org, app) => `${apiBasePath}/${org}/${app}/process-modelling/data-types`; // Put
export const processTaskTypePath = (org, app, taskId) => `${apiBasePath}/${org}/${app}/process-modelling/task-type/${taskId}`; // Get
export const processEditorDataTypePath = (org, app, dataTypeId, params) => `${apiBasePath}/${org}/${app}/process-modelling/data-type/${dataTypeId}?${s(params, { arrayFormat: 'repeat' })}`; // Post, Delete
export const processEditorDataTypeRequiredActionPath = (org, app, dataTypeId, action) => `${apiBasePath}/${org}/${app}/process-modelling/data-type/${dataTypeId}/required-action?${s({ action })}`; // Put

// Env
export const envFilePath = () => `${basePath}/config/env.json`;

// Event Hubs
export const syncEventsWebSocketHub = () => '/hubs/sync';
export const syncEntityUpdateWebSocketHub = () => '/hubs/entity-updated';
export const syncAlertsUpdateWebSocketHub = () => '/hubs/alerts-updated';
export const previewWebSocketHub = () => `/hubs/preview`;
export const assistantWebSocketHub = () => '/hubs/assistant';

// Assistant Chat
export const chatThreadsPath = (org, app) => `${apiBasePath}/${org}/${app}/chat/threads`; // Get, Post
export const chatThreadPath = (org, app, threadId) => `${apiBasePath}/${org}/${app}/chat/threads/${threadId}`; // Put, Delete
export const chatMessagesPath = (org, app, threadId) => `${apiBasePath}/${org}/${app}/chat/threads/${threadId}/messages`; // Get, Post
export const chatMessagePath = (org, app, threadId, messageId) => `${apiBasePath}/${org}/${app}/chat/threads/${threadId}/messages/${messageId}`; // Delete
export const chatFeedbackPath = (org, app, traceId) => `${apiBasePath}/${org}/${app}/chat/feedback/${traceId}`; // Put, Delete
export const assistantWorkflowPath = (org, app, threadId) => `${apiBasePath}/${org}/${app}/assistant/threads/${threadId}/workflow`; // Post
export const assistantWorkflowCancelPath = (org, app, threadId) => `${apiBasePath}/${org}/${app}/assistant/threads/${threadId}/workflow/cancel`; // Post
export const assistantWorkflowPermissionPath = (org, app, threadId) => `${apiBasePath}/${org}/${app}/assistant/threads/${threadId}/workflow/permission`; // Post

// Contact
export const belongsToOrg = () => `${apiBasePath}/contact/belongs-to-org`;

// Can use feature
export const canUseFeaturePath = (org, app, featureName) => `${apiBasePath}/${org}/${app}/canUseFeature?featureName=${featureName}`;

// App Templates (the scaffold a new app is created from)
export const appTemplatesPath = () => `${apiBasePath}/apptemplates`; // GET

// Custom Templates
export const customTemplatesPath = () => `${apiBasePath}/customtemplates`; // GET

// User settings
export const userApiKeyPath = (id) => `${apiBasePath}/v1/user/api-keys/${id}`; // DELETE
export const userApiKeysPath = () => `${apiBasePath}/v1/user/api-keys`; // GET, POST
export const studioctlAuthRequestPath = (id) => `${apiBasePathV1}/studioctl/auth/requests/${id}`; // GET
export const studioctlAuthRequestConfirmPath = (id) => `${studioctlAuthRequestPath(id)}/confirm`; // POST
export const studioctlAuthRequestCancelPath = (id) => `${studioctlAuthRequestPath(id)}/cancel`; // POST

// Org settings - Contact points
export const contactPointsPath = (org) => `${apiBasePath}/v1/orgs/${org}/contact-points`; // Get, Post
export const contactPointPath = (org, id) => `${apiBasePath}/v1/orgs/${org}/contact-points/${id}`; // Put, Delete
export const contactPointActivePath = (org, id) => `${apiBasePath}/v1/orgs/${org}/contact-points/${id}/active`; // Patch

// Org settings - Bot accounts
export const botAccountsPath = (org) => `${apiBasePathV1}/orgs/${org}/bot-accounts`; // Get, Post
export const botAccountPath = (org, id) => `${apiBasePathV1}/orgs/${org}/bot-accounts/${id}`; // Get, Put
export const botAccountDeactivatePath = (org, id) => `${apiBasePathV1}/orgs/${org}/bot-accounts/${id}/deactivate`; // Post
export const botAccountApiKeysPath = (org, id) => `${apiBasePathV1}/orgs/${org}/bot-accounts/${id}/api-keys`; // Get, Post
export const botAccountApiKeyPath = (org, id, keyId) => `${apiBasePathV1}/orgs/${org}/bot-accounts/${id}/api-keys/${keyId}`; // Delete
