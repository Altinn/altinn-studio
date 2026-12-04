// Renders the app chart the way a deploy does: the steps of deploy-app.yaml build the HelmRelease from the app's
// deployment/values*.yaml, and helm template renders the chart with the HelmRelease's values.
import { execFileSync, spawnSync } from 'node:child_process';
import {
  cpSync,
  existsSync,
  mkdirSync,
  mkdtempSync,
  readFileSync,
  rmSync,
  writeFileSync,
} from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

export const chartDir = fileURLToPath(new URL('..', import.meta.url));
const operatorDir = fileURLToPath(new URL('../../../src/Runtime/operator', import.meta.url));
const contractDir = fileURLToPath(new URL('../../../src/common/app-contract', import.meta.url));
export const deployPipeline = fileURLToPath(
  new URL('../../../src/App/azure-pipelines/deploy-app.yaml', import.meta.url),
);

// The steps that turn an app's files into its HelmRelease, in pipeline order. Steps that call Azure, Gitea or
// the container registry are left out; their outputs are the fixed inputs below.
const STEPS = [
  'Set STUDIO_ENVIRONMENT based on ALTINN_STUDIO_HOSTNAME',
  'Create lowercase release name ',
  'Process custom IngressRoute for staf org',
  'Fail if unsupported templates directory exists',
  'Set environment variables (ALTINN_HOST) based on APP_ENVIRONMENT',
  'Create flux artifact directory',
  'Generate helmrelease template file without values',
  'Generate overrides file.',
  'Generate final helmrelease with merged values from values and overrides file',
];

const pipelineCache = new Map();

function loadPipeline(path) {
  if (!pipelineCache.has(path)) {
    pipelineCache.set(
      path,
      JSON.parse(execFileSync('yq', ['-o=json', '.', path], { encoding: 'utf8' })),
    );
  }
  return pipelineCache.get(path);
}

// Azure Pipelines replaces $(NAME) macros of defined variables before a script runs, and leaves anything else,
// such as bash command substitution, as it is.
function expandMacros(text, env) {
  return text.replace(/\$\(([A-Za-z_][A-Za-z0-9_]*)\)/g, (match, name) =>
    Object.hasOwn(env, name) ? env[name] : match,
  );
}

// Evaluates the few condition forms deploy-app.yaml uses, so the harness runs the same steps a deploy does.
function conditionHolds(condition, env) {
  if (!condition) return true;
  const value = (name) => env[name] ?? '';
  const checks = [...condition.matchAll(/\b(eq|ne)\(variables\['([A-Z_]+)'\], '([^']*)'\)/g)];
  return checks.every(([, op, name, expected]) => (op === 'eq') === (value(name) === expected));
}

/**
 * Builds the HelmRelease a deploy of the app would publish.
 * @param {{appDir: string, org: string, app: string, environment: string, pipeline?: string}} input
 *   appDir holds the app's deployment/ folder. environment is the deploy's APP_ENVIRONMENT, such as tt02.
 */
export function buildHelmRelease({ appDir, org, app, environment, pipeline = deployPipeline }) {
  const definition = loadPipeline(pipeline);
  const root = mkdtempSync(join(tmpdir(), 'app-chart-render-'));
  try {
    const commit = 'app-commit';
    mkdirSync(join(root, commit));
    if (existsSync(join(appDir, 'deployment'))) {
      cpSync(join(appDir, 'deployment'), join(root, commit, 'deployment'), { recursive: true });
    }
    const env = {
      ...Object.fromEntries(
        Object.entries(definition.variables).map(([name, value]) => [name, String(value ?? '')]),
      ),
      APP_OWNER: org,
      APP_REPO: app,
      APP_ENVIRONMENT: environment,
      ALTINN_STUDIO_HOSTNAME: 'altinn.studio',
      APP_COMMIT_ID: commit,
      TAGNAME: 'release-tag',
      DEPLOYMENT_ID: 'deployment-id',
      BUILD_BUILDID: '1',
      SUBSCRIPTION_KEY: 'subscription-key',
      APP_MASKINPORTEN_SCOPES_JSON: '[]',
    };
    for (const displayName of STEPS) {
      const step = definition.steps.find((candidate) => candidate.displayName === displayName);
      if (!step) throw new Error(`deploy-app.yaml has no step named '${displayName}'`);
      if (!conditionHolds(step.condition, env)) continue;
      const cwd = join(root, expandMacros(step.inputs.workingDirectory ?? '.', env));
      const result = spawnSync('bash', ['-e', '-c', expandMacros(step.inputs.script, env)], {
        cwd,
        encoding: 'utf8',
        env: { ...process.env, ...env },
      });
      if (result.status !== 0) {
        throw new Error(`step '${displayName}' failed:\n${result.stdout}${result.stderr}`);
      }
      for (const [, name, value] of result.stdout.matchAll(
        /##vso\[task\.setvariable variable=([A-Za-z_]+);\](.*)/g,
      )) {
        env[name] = value;
      }
    }
    const file = join(root, env.FLUX_ARTIFACT_DIR, env.HELMRELEASE_FILE);
    return JSON.parse(execFileSync('yq', ['-o=json', '.', file], { encoding: 'utf8' }));
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
}

/** Renders a chart with a HelmRelease's release name, namespace and values, as helm-controller installs it. */
export function renderHelmRelease(helmRelease, chart = chartDir) {
  const root = mkdtempSync(join(tmpdir(), 'app-chart-values-'));
  try {
    const values = join(root, 'values.json');
    writeFileSync(values, JSON.stringify(helmRelease.spec.values ?? {}));
    return execFileSync(
      'helm',
      [
        'template',
        helmRelease.spec.releaseName,
        chart,
        '--namespace',
        helmRelease.spec.targetNamespace ?? 'default',
        '--values',
        values,
      ],
      { encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'] },
    );
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
}

/** Reads a fixture's case.yaml: the org, app and environments to deploy it to. */
export function readCase(dir) {
  return JSON.parse(
    execFileSync('yq', ['-o=json', '.', join(dir, 'case.yaml')], { encoding: 'utf8' }),
  );
}

export function readText(path) {
  return readFileSync(path, 'utf8');
}

let renderer;

/**
 * Builds the HelmRelease a deploy of a release with a runtime version would publish, with the renderer the deploy
 * runs (src/Runtime/operator/cmd/apprelease).
 * @param {{appDir: string, org: string, app: string, environment: string, runtimeVersion: number}} input
 */
export function buildRuntimeHelmRelease({ appDir, org, app, environment, runtimeVersion }) {
  if (!renderer) {
    renderer = join(mkdtempSync(join(tmpdir(), 'apprelease-')), 'apprelease');
    execFileSync('go', ['build', '-o', renderer, './cmd/apprelease'], {
      cwd: operatorDir,
      stdio: 'inherit',
    });
  }
  const out = mkdtempSync(join(tmpdir(), 'app-chart-release-'));
  try {
    execFileSync(
      renderer,
      [
        'render',
        ...[
          '--contract',
          contractDir,
          '--app-file',
          join(appDir, 'deployment', 'app.yaml'),
          '--out',
          out,
        ],
        ...[
          '--org',
          org,
          '--app',
          app,
          '--environment',
          environment,
          '--studio-environment',
          'prod',
        ],
        ...[
          '--image-repository',
          `${org}altinnregistry01.azurecr.io/${`${org}-${app}`.toLowerCase()}`,
        ],
        ...['--image-tag', 'release-tag', '--deployment-id', 'deployment-id', '--build-id', '1'],
        ...['--runtime-version', String(runtimeVersion)],
      ],
      { stdio: ['ignore', 'ignore', 'pipe'] },
    );
    return JSON.parse(
      execFileSync('yq', ['-o=json', '.', join(out, 'helmrelease.yaml')], { encoding: 'utf8' }),
    );
  } finally {
    rmSync(out, { recursive: true, force: true });
  }
}
