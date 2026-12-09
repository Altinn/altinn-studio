// Builds every tag's images for this machine's architecture, each under its immutable tag only, so that a local build
// never stands in for the published tag apps name. images.json lists what it built.
import { execFileSync } from 'node:child_process';
import { readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { here, images, repository, run, tags, variable } from './images.mjs';

const commit =
  process.env.COMMIT ??
  execFileSync('git', ['rev-parse', '--short=10', 'HEAD'], { cwd: here, encoding: 'utf8' }).trim();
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
    run(['build', ...flags, '--build-arg', `BASE_IMAGE=${immutable}`, '--tag', immutable, folder]);
    built.push({
      name,
      tag,
      moving: `${repository}/${name}:${tag}`,
      immutable,
      upstream,
      dotnetVersion: variable(environment, 'DOTNET_VERSION'),
    });
  }
}
writeFileSync(join(here, 'images.json'), JSON.stringify(built, null, 2) + '\n');
console.log(built.map((image) => image.immutable).join('\n'));
