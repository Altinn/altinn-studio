// What the build, the smoke test and the summary share: the images, their tags and the container tool.
import { spawnSync } from 'node:child_process';
import { readdirSync } from 'node:fs';

export const here = import.meta.dirname;
export const repository = 'ghcr.io/altinn/altinn-studio';

// Each image with the variable that holds the version of Microsoft's image it wraps.
export const images = [
  { name: 'forms-app-dotnet', versionVariable: 'ASPNET_VERSION' },
  { name: 'forms-app-dotnet-build', versionVariable: 'DOTNET_SDK_VERSION' },
];

/**
 * The tags apps name, one folder each: the major of the app libraries the images are for, then the .NET version they
 * carry. A new .NET version gets a folder beside the others, so that both get patches while apps move.
 */
export function tags() {
  return readdirSync(here).filter((entry) => /^\d+-\d+\.\d+$/.test(entry));
}

const container = process.env.CONTAINER ?? 'docker';

/** Runs the container tool, and returns its output when capture is set. Throws when it fails. */
export function run(args, { capture = false, check = true } = {}) {
  const result = spawnSync(container, args, {
    stdio: capture ? ['ignore', 'pipe', 'inherit'] : 'inherit',
    encoding: 'utf8',
  });
  if (result.error) throw result.error;
  if (check && result.status !== 0)
    throw new Error(`${container} ${args[0]} exited with ${result.status}`);
  return capture ? result.stdout.trim() : '';
}

/** The value of the variable in the image's configuration. */
export function variable(environment, name) {
  return environment.find((entry) => entry.startsWith(`${name}=`))?.slice(name.length + 1);
}
