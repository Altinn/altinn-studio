// What the runtime gives a deployed app on runtime version 9, read from the app contract
// (src/common/app-contract/runtime-versions/9.json): its startup values and its runtime directory. The values the
// runtime fills in, such as each platform address, are placeholders, since the smoke test only starts the app.
import { chmodSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { here } from '../images.mjs';

export const setup = JSON.parse(
  readFileSync(
    join(here, '..', '..', 'common', 'app-contract', 'runtime-versions', '9.json'),
    'utf8',
  ),
);

/**
 * Every startup value of a deploy as environment variables, which the deploy's placeholders, such as {environment},
 * fill in.
 */
export function startupValues(deploy) {
  return Object.fromEntries(
    setup.startupValues.map((entry) => [entry.name, deployedValue(entry, deploy)]),
  );
}

function deployedValue({ name, deployed }, deploy) {
  const fill = (format) =>
    format.replace(/\{(\w+)\}/g, (placeholder, key) => {
      if (deploy[key] === undefined)
        throw new Error(`The deploy has no ${placeholder} for ${name}`);
      return deploy[key];
    });
  if ('value' in deployed) return deployed.value;
  if ('format' in deployed) return fill(deployed.format);
  if ('byEnvironment' in deployed)
    return deployed.byEnvironment.values[deploy.environment] ?? deployed.byEnvironment.otherwise;
  if ('attributes' in deployed)
    return deployed.attributes
      .map((attribute) => `${attribute.name}=${fill(attribute.value)}`)
      .join(',');
  throw new Error(`The smoke test can't give ${name}: ${JSON.stringify(deployed)}`);
}

/**
 * The keys of runtime configuration the runtime gives a deploy in the environment, with a placeholder value each: a
 * name for a key that names something, such as a cookie or a host, and an address for every other key.
 */
export function runtimeConfiguration(environment) {
  const keys = { ...setup.runtimeConfiguration, ...setup.formsApp.runtimeConfiguration };
  return Object.entries(keys)
    .filter(([, key]) => key.deployed && !key.unavailableIn?.includes(environment))
    .map(([name, key]) => ({
      name,
      common: key.deployed === 'common',
      value: /Name$/.test(name) ? 'smoke.invalid' : 'http://smoke.invalid/',
    }));
}

/**
 * Writes the runtime directory the runtime mounts in a deploy to the environment: its runtime configuration, an
 * empty app secrets file, and the provisioned secrets the contract lists, from the contents given by section, such as
 * AppCodes. Every directory and file is readable by others, so that the container's user can read them whatever the
 * umask.
 */
export function writeRuntimeDirectory(directory, environment, sections) {
  const { runtimeConfiguration: config, appSecrets, provisionedSecrets } = setup.runtimeDirectory;
  const [commonFile, environmentFile] = config.files;
  const files = { [commonFile.name]: {}, [environmentFile.name]: {} };
  for (const { name, common, value } of runtimeConfiguration(environment))
    setNested(files[common ? commonFile.name : environmentFile.name], name.split(':'), value);

  const provisioned = {};
  for (const file of provisionedSecrets.files) {
    const section = setup.formsApp.provisionedSecrets[file.name].section;
    if (sections[section]) provisioned[file.name] = { [section]: sections[section] };
    else if (!file.optional) throw new Error(`The smoke test has no ${section} for ${file.name}`);
  }

  write(directory, config.name, files);
  write(
    directory,
    appSecrets.name,
    Object.fromEntries(appSecrets.files.map((file) => [file.name, {}])),
  );
  write(directory, provisionedSecrets.name, provisioned);
  chmodSync(directory, 0o755);
}

/** The file of the runtime directory's provisioned secrets that holds the section. */
export function provisionedFile(section) {
  const file = Object.entries(setup.formsApp.provisionedSecrets).find(
    ([, secret]) => secret.section === section,
  )?.[0];
  if (!file) throw new Error(`Runtime version 9 provisions no ${section}`);
  return file;
}

function write(directory, name, files) {
  const folder = join(directory, name);
  mkdirSync(folder, { recursive: true });
  chmodSync(folder, 0o755);
  for (const [file, contents] of Object.entries(files)) {
    writeFileSync(join(folder, file), JSON.stringify(contents));
    chmodSync(join(folder, file), 0o644);
  }
}

function setNested(target, path, value) {
  for (const segment of path.slice(0, -1)) target = target[segment] ??= {};
  target[path.at(-1)] = value;
}
