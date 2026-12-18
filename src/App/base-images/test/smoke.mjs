// Checks every tag's images as build.mjs built them, with the security settings the app chart gives an app on runtime
// version 9 (charts/app/templates/deployment.yaml): the image's user, the globalization and time zone data, and that
// the v9 app template, built with the tag's app.Dockerfile, answers when it gets what the runtime gives a deployed app
// (deployed.mjs).
import { execFileSync } from 'node:child_process';
import { generateKeyPairSync } from 'node:crypto';
import {
  chmodSync,
  copyFileSync,
  mkdirSync,
  mkdtempSync,
  readFileSync,
  rmSync,
  writeFileSync,
} from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { here, run } from '../images.mjs';
import {
  provisionedFile,
  runtimeConfiguration,
  setup,
  startupValues,
  writeRuntimeDirectory,
} from './deployed.mjs';

const user = '1654';
const locked = [
  '--user',
  `${user}:${user}`,
  '--read-only',
  '--tmpfs',
  '/tmp',
  '--cap-drop',
  'ALL',
  '--security-opt',
  'no-new-privileges',
];
const built = JSON.parse(readFileSync(join(here, 'images.json'), 'utf8'));
const work = mkdtempSync(join(tmpdir(), 'forms-app-smoke-'));
const suffix = `${process.pid}-${Date.now()}`;
const check = `forms-app-smoke-check-${suffix}`;
const app = `forms-app-smoke-app-${suffix}`;

try {
  for (const tag of new Set(built.map((image) => image.tag))) {
    const runtime = immutable(tag, 'forms-app-dotnet');
    const configured = run(['image', 'inspect', '--format', '{{.Config.User}}', runtime], {
      capture: true,
    });
    if (configured !== user)
      throw new Error(`${runtime} runs as '${configured}', and the app chart runs apps as ${user}`);
    run([
      'build',
      '--tag',
      check,
      '--build-arg',
      `BUILD_IMAGE=${immutable(tag, 'forms-app-dotnet-build')}`,
      '--build-arg',
      `RUNTIME_IMAGE=${runtime}`,
      '--build-arg',
      `TARGET_FRAMEWORK=net${tag.split('-')[1]}`,
      join(here, 'test', 'check'),
    ]);
    run(['run', '--rm', ...locked, check]);
  }

  copyTemplate(join(work, 'app'));
  const dockerfile = defaultWithBuiltImages(join(work, 'default'));
  run(['build', '--tag', app, '--file', dockerfile, join(work, 'app')]);

  // The app's image has the labels of the base image it was built on, which the deploy reads.
  const labels = JSON.parse(
    readFileSync(join(here, '..', '..', 'common', 'app-contract', 'app-contract.json'), 'utf8'),
  ).imageLabels;
  const appLabels = labelsOf(app);
  const baseLabels = labelsOf(
    immutable(appLabels[labels.formsAppBaseImageLine], 'forms-app-dotnet'),
  );
  for (const label of [
    labels.formsAppBaseImage,
    labels.formsAppBaseImageLine,
    labels.formsAppBaseImageRevision,
  ]) {
    if (!baseLabels[label] || appLabels[label] !== baseLabels[label])
      throw new Error(
        `The template app has ${label}=${appLabels[label]}, and its base image ${baseLabels[label]}`,
      );
  }

  // What the app libraries read at startup, which the runtime gives a deployed app: runtime version 9's setup, from
  // the contract.
  const deploy = {
    environment: 'production',
    org: 'ttd',
    app: 'smoke-app',
    appVersion: 'smoke',
    instanceId: 'smoke',
    runtimeVersion: '9',
  };
  const runtimeDirectory = join(work, 'runtime');
  writeRuntimeDirectory(runtimeDirectory, deploy.environment, {
    // A deployed app does not start without its Maskinporten client.
    MaskinportenSettings: {
      Authority: 'https://smoke.invalid/',
      ClientId: 'smoke',
      Jwk: {
        ...generateKeyPairSync('rsa', { modulusLength: 2048 }).privateKey.export({ format: 'jwk' }),
        kid: 'smoke',
        alg: 'RS256',
        use: 'sig',
      },
    },
    AppCodes: {
      WorkflowEngineCallback: [
        {
          Id: 'smoke',
          Code: 'smoke-test-code-that-is-long-enough-to-sign',
          IssuedAt: '2026-01-01T00:00:00Z',
          ExpiresAt: '2100-01-01T00:00:00Z',
        },
      ],
    },
  });
  chmodSync(work, 0o755);
  const environment = startupValues(deploy);
  const mounted = environment.ALTINN_RUNTIME_DIRECTORY;

  // The setup of the libraries before 9.0.0-preview.19, which have no runtime version: the provisioned secrets in the
  // directory RUNTIME_APP_SECRETS_DIR names, and the runtime configuration as environment variables. Remove it once
  // the template is on 9.0.0-preview.19 or later.
  Object.assign(environment, {
    RUNTIME_APP_SECRETS_DIR: `${mounted}/${setup.runtimeDirectory.provisionedSecrets.name}`,
    RUNTIME_APP_SECRETS_MASKINPORTEN_FILENAME: provisionedFile('MaskinportenSettings'),
    RUNTIME_APP_SECRETS_APPCODES_FILENAME: provisionedFile('AppCodes'),
  });
  for (const { name, value } of runtimeConfiguration(deploy.environment))
    environment[name.replaceAll(':', '__')] = value;
  // The libraries before 9.0.0-rc.1 answer the health checks only on /health. Remove it with the setup above.
  const startupPath = /"Altinn\.App\.Api" Version="9\.0\.0-preview\./.test(
    readFileSync(join(work, 'app', 'App', 'App.csproj'), 'utf8'),
  )
    ? '/health'
    : setup.health.startup.path;

  const port = setup.ports.find((candidate) => candidate.name === 'http').port;
  run(
    [
      'run',
      '--detach',
      '--name',
      app,
      ...locked,
      '--tmpfs',
      `${environment.ALTINN_KEYS_DIRECTORY}:mode=0777`,
      // z relabels the folder where SELinux enforces, so that the container can read it.
      '--volume',
      `${runtimeDirectory}:${mounted}:ro,z`,
      ...Object.entries(environment).flatMap(([name, value]) => ['--env', `${name}=${value}`]),
      '--publish',
      `127.0.0.1::${port}`,
      app,
    ],
    { capture: true },
  );
  const published = run(['port', app, `${port}/tcp`], { capture: true })
    .split('\n')[0]
    .split(':')
    .at(-1);
  if (!(await answers(`http://127.0.0.1:${published}${startupPath}`))) {
    run(['logs', app], { check: false });
    throw new Error(`The template app did not answer ${startupPath}.`);
  }
  const log = run(['logs', app], { capture: true });
  if (log.includes('Overriding'))
    throw new Error(`Kestrel warned about the address the template app listens on:\n${log}`);
  console.log(
    `The template app answers ${startupPath} on the base images, without a warning from Kestrel.`,
  );
} finally {
  run(['rm', '--force', app], { capture: true, check: false });
  run(['rmi', '--force', check, app], { capture: true, check: false });
  rmSync(work, { recursive: true, force: true });
}

/** The image's labels. */
function labelsOf(image) {
  return (
    JSON.parse(
      run(['image', 'inspect', '--format', '{{json .Config.Labels}}', image], { capture: true }),
    ) ?? {}
  );
}

/** The immutable reference build.mjs built for the tag and image. */
function immutable(tag, name) {
  const image = built.find((candidate) => candidate.tag === tag && candidate.name === name);
  if (!image) throw new Error(`build.mjs built no ${name} for ${tag}`);
  return image.immutable;
}

/** Copies the v9 template as Designer copies it into a new app: its files in git, less those .releaseignore lists. */
function copyTemplate(target) {
  const template = join(here, '..', 'template', 'v9', 'src');
  const ignored = readFileSync(join(template, '.releaseignore'), 'utf8')
    .split(/\r?\n/)
    .filter(Boolean);
  const files = execFileSync('git', ['ls-files', '-z'], { cwd: template, encoding: 'utf8' })
    .split('\0')
    .filter(Boolean);
  for (const file of files) {
    if (ignored.some((entry) => (entry.endsWith('/') ? file.startsWith(entry) : file === entry)))
      continue;
    mkdirSync(dirname(join(target, file)), { recursive: true });
    copyFileSync(join(template, file), join(target, file));
  }
}

/**
 * The Dockerfile the build gives an app without one: the app.Dockerfile of the tag for the template's .NET
 * version, with its .dockerignore beside it. It names the tags apps name, so the copy names the images just built
 * instead.
 */
function defaultWithBuiltImages(target) {
  const project = readFileSync(
    join(here, '..', 'template', 'v9', 'src', 'App', 'App.csproj'),
    'utf8',
  );
  const dotnet = project.match(/<TargetFramework>net(\d+\.\d+)<\/TargetFramework>/)?.[1];
  const tag = [...new Set(built.map((image) => image.tag))].find((candidate) =>
    candidate.endsWith(`-${dotnet}`),
  );
  if (!tag) throw new Error(`build.mjs built no tag for the template's .NET ${dotnet}`);
  mkdirSync(target);
  const dockerfile = join(target, 'app.Dockerfile');
  writeFileSync(
    dockerfile,
    withBuiltImages(readFileSync(join(here, tag, 'app.Dockerfile'), 'utf8')),
  );
  copyFileSync(join(here, tag, 'app.Dockerfile.dockerignore'), `${dockerfile}.dockerignore`);
  return dockerfile;
}

/** Replaces each tag apps name with the image build.mjs built for it, and fails on one it didn't build. */
function withBuiltImages(dockerfile) {
  return dockerfile.replace(/^FROM (ghcr\.io\/altinn\/altinn-studio\/\S+)/gm, (line, reference) => {
    const image = built.find((candidate) => candidate.moving === reference);
    if (!image) throw new Error(`build.mjs built no ${reference}`);
    return `FROM ${image.immutable}`;
  });
}

/** Waits up to a minute for the app to answer, and gives up early once its container has stopped. */
async function answers(url) {
  const deadline = Date.now() + 60_000;
  while (Date.now() < deadline) {
    try {
      if ((await fetch(url, { signal: AbortSignal.timeout(2000) })).ok) return true;
    } catch {
      // Not listening yet.
    }
    if (
      run(['inspect', '--format', '{{.State.Running}}', app], { capture: true, check: false }) !==
      'true'
    )
      return false;
    await new Promise((resolve) => setTimeout(resolve, 1000));
  }
  return false;
}
