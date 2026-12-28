# Gitea

The image for Studio's Git server, with our configuration, templates and locales. Designer reaches it through the
[gitea-proxy](../gitea-proxy), and [deploy-repositories.yaml](../../.github/workflows/deploy-repositories.yaml) builds
and deploys both. Locally, run `docker compose up -d --build studio_repositories` in `src/Designer` to apply a change.

## Personal access tokens

On the public proxy listener, `/api/v1/users/{username}/tokens` and its child routes require a Designer browser
session. Studio API keys, native Gitea tokens, and standalone Basic authentication cannot create, list, or delete
personal access tokens. This prevents a token from issuing another credential with an independent lifetime.
Token authentication remains available for other permitted Git and API operations.

## Deleting repositories

The settings page of an organization's repository has no button for deleting it, so that a repository that is no
longer needed gets archived instead, and an app deployed from it keeps its source. Users' own repositories keep the
button, since apps are only deployed from organizations. Gitea has no setting for this:
[options.tmpl](files/custom/templates/repo/settings/options.tmpl) is Gitea's template with the button and its
confirmation dialog shown only when a user owns the repository. It only hides the button. Deleting through the API, or
by sending the settings form by hand, still works with the same permissions as before, and site administrators can
still delete from Gitea's admin pages.

## Git hooks

Repositories must not contain symbolic links, since the tools that check them out, such as app builds, would follow
them out of the repository. [app.ini](files/conf/app.ini) points git's `core.hooksPath` at `/etc/gitea/git-hooks`,
where the [Dockerfile](Dockerfile) installs [the hook script](files/git-hooks/hook) under each hook name that Gitea
uses, so it runs for every repository, including ones created later. As `pre-receive`, it rejects a push that adds or
changes a symbolic link in any commit, or that pushes a tag pointing at a tree holding one. Symbolic links that a
repository already holds can stay until someone changes them. For every hook, it then runs the repository's own hook,
which Gitea generates and needs for its push handling.

The hook only sees pushes, which include Gitea's own changes such as edits in the web editor, merges and repositories
generated from a template. Migrations and pull mirrors fetch without running receive hooks, so they can still bring in
symbolic links.

## Upgrading Gitea

The [upgrade routine](https://github.com/Altinn/altinnpedia/blob/main/content/altinn-3/ops/patching/containers/_index.md#gitea)
is in Norwegian. In short:

- Wait for a maintenance release before upgrading to a new release series.
- Our configuration, templates and locales can break between releases. Compare
  [app.ini](files/conf/app.ini) with Gitea's `custom/conf/app.example.ini`, and [templates](files/custom/templates)
  with Gitea's `templates`, at the version you upgrade to.
- Check that the [Dockerfile](Dockerfile) installs the hook script under every hook name that Gitea generates in a
  repository's `hooks` folder. Gitea's push handling breaks for a hook missing from `/etc/gitea/git-hooks`.
- [files/locale/base](files/locale/base) holds Gitea's Norwegian translation. Update it from
  [Crowdin](https://crowdin.com/project/gitea/no) when you upgrade, checking that the keys match the new version, since
  Crowdin only has the latest. The [Dockerfile](Dockerfile) takes the English locale from the Gitea image.
- Do not edit the base translation, since the next upgrade overwrites it. Submit a change to Crowdin, or add it to
  our own locales in [files/locale/custom](files/locale/custom). Check that their keys are still in use.
