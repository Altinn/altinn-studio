// Builds every tag's images for this machine's architecture, each under its immutable tag only, so that a local build
// never stands in for the published tag apps name. images.json lists what it built.
import { execFileSync } from 'node:child_process';
import { readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { here, images, repository, run, tags, variable } from './images.mjs';

const git = (args) => execFileSync('git', args, { cwd: here, encoding: 'utf8' }).trim();
const commit = process.env.COMMIT ?? git(['rev-parse', '--short=10', 'HEAD']);
// When the commit was made, in UTC as YYYYMMDDHHMMSS, such as 20261209143005. A later commit on main has a later
// time, so a machine can tell an older image of a tag from a newer one, which the commit in the immutable tag can't.
const revision = new Date(Number(git(['show', '--no-patch', '--format=%ct', commit])) * 1000)
  .toISOString()
  .replace(/\D/g, '')
  .slice(0, 14);
const labels = JSON.parse(
  readFileSync(join(here, '../../common/app-contract/app-contract.json'), 'utf8'),
).imageLabels;
const flags = (process.env.BUILD_FLAGS ?? '').split(/\s+/).filter(Boolean);

const built = [];
for (const tag of tags()) {
  const [major, dotnet] = tag.split('-');
  for (const { name, versionVariable } of images) {
    const folder = join(here, tag, name);
    const upstream = readFileSync(join(folder, 'Dockerfile'), 'utf8').match(/^FROM (\S+)/m)[1];
    run(['pull', '--quiet', upstream], { capture: true });
    const environment = JSON.parse(
      run(['image', 'inspect', '--format', '{{json .Config.Env}}', upstream], { capture: true }),
    );
    const version = variable(environment, versionVariable);
    if (!version?.startsWith(`${dotnet}.`)) {
      throw new Error(`${upstream} carries .NET ${version}, which is not the tag ${tag}`);
    }
    // The immutable tag adds the upstream version and the commit, such as 9-11.0.0-7ffe7a958a.
    const immutable = `${repository}/${name}:${major}-${version}-${commit}`;
    run([
      'build',
      ...flags,
      '--build-arg',
      `BASE_IMAGE=${immutable}`,
      '--build-arg',
      `BASE_IMAGE_LINE=${tag}`,
      '--build-arg',
      `BASE_IMAGE_REVISION=${revision}`,
      '--tag',
      immutable,
      folder,
    ]);
    const expected = {
      [labels.formsAppBaseImage]: immutable,
      [labels.formsAppBaseImageLine]: tag,
      [labels.formsAppBaseImageRevision]: revision,
    };
    const actual = JSON.parse(
      run(['image', 'inspect', '--format', '{{json .Config.Labels}}', immutable], {
        capture: true,
      }),
    );
    for (const [label, value] of Object.entries(expected)) {
      if (actual?.[label] !== value)
        throw new Error(
          `${immutable} has the label ${label}=${actual?.[label]}, not ${value}. Its Dockerfile has to name the labels as src/common/app-contract does.`,
        );
    }
    built.push({
      name,
      tag,
      moving: `${repository}/${name}:${tag}`,
      immutable,
      revision,
      upstream,
      dotnetVersion: variable(environment, 'DOTNET_VERSION'),
    });
  }
}
writeFileSync(join(here, 'images.json'), JSON.stringify(built, null, 2) + '\n');
console.log(built.map((image) => image.immutable).join('\n'));
