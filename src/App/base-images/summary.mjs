// Writes what a build changes, for the person who approves an update: per image, Microsoft's image it wraps and the
// .NET version, against the image apps get today. In a workflow run it goes to the run's summary page.
import { appendFileSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { here, variable } from './images.mjs';

const built = JSON.parse(readFileSync(join(here, 'images.json'), 'utf8'));
const rows = [];
const changed = new Set();
for (const image of built) {
  const published = await publishedDotnetVersion(image.moving);
  if (published !== image.dotnetVersion) changed.add(image.dotnetVersion);
  rows.push(
    `| \`${image.moving}\` | ${published ?? 'unknown'} | ${image.dotnetVersion} | \`${image.upstream}\` |`,
  );
}
const lines = [
  '| Image | .NET apps get today | .NET in this build | Wraps |',
  '| --- | --- | --- | --- |',
  ...rows,
  '',
  ...[...changed].map((version) => {
    const minor = version.split('.').slice(0, 2).join('.');
    return `.NET ${version}: [release notes](https://github.com/dotnet/core/blob/main/release-notes/${minor}/${version}/${version}.md)`;
  }),
];
const output = lines.join('\n') + '\n';
if (process.env.GITHUB_STEP_SUMMARY) appendFileSync(process.env.GITHUB_STEP_SUMMARY, output);
else console.log(output);

/**
 * The .NET version of the published image for linux/amd64, read from the registry: 'not published' before the first
 * publish, and 'unknown' when the registry doesn't answer.
 */
async function publishedDotnetVersion(reference) {
  const [path, tag] = reference.replace(/^ghcr\.io\//, '').split(':');
  const get = async (resource, accept, token) => {
    const response = await fetch(`https://ghcr.io/v2/${path}/${resource}`, {
      headers: { authorization: `Bearer ${token}`, accept },
    });
    if (response.status === 404) return undefined;
    if (!response.ok) throw new Error(`ghcr.io answered ${response.status} for ${resource}`);
    return response.json();
  };
  try {
    const tokenResponse = await fetch(`https://ghcr.io/token?scope=repository:${path}:pull`);
    // ghcr.io refuses an anonymous token for a package that doesn't exist or isn't public, which apps can't pull.
    if ([401, 403, 404].includes(tokenResponse.status)) return 'not published';
    if (!tokenResponse.ok) throw new Error(`ghcr.io answered ${tokenResponse.status} for a token`);
    const { token } = await tokenResponse.json();
    const index = await get(
      `manifests/${tag}`,
      'application/vnd.oci.image.index.v1+json, application/vnd.docker.distribution.manifest.list.v2+json',
      token,
    );
    if (!index) return 'not published';
    const amd64 = index.manifests?.find((manifest) => manifest.platform?.architecture === 'amd64');
    const manifest = await get(
      `manifests/${amd64.digest}`,
      'application/vnd.oci.image.manifest.v1+json, application/vnd.docker.distribution.manifest.v2+json',
      token,
    );
    const configuration = await get(`blobs/${manifest.config.digest}`, '*/*', token);
    return variable(configuration.config.Env, 'DOTNET_VERSION');
  } catch (error) {
    console.error(`Could not read the published ${reference}: ${error.message}`);
    return 'unknown';
  }
}
