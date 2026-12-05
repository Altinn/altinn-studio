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

// Evaluates an Azure Pipelines condition, so the harness runs the steps a deploy runs. It knows only the functions
// deploy-app.yaml uses, and throws on anything else rather than guess.
export function conditionHolds(condition, env) {
  if (!condition) return true;
  const text = String(condition).trim();
  let position = 0;
  const fail = (what) => {
    throw new Error(`unsupported condition at ${position}, ${what}: ${text}`);
  };
  const skipSpace = () => {
    while (/\s/.test(text[position] ?? '')) position++;
  };
  const expect = (token) => {
    skipSpace();
    if (!text.startsWith(token, position)) fail(`expected ${token}`);
    position += token.length;
  };
  const string = () => {
    expect("'");
    const end = text.indexOf("'", position);
    if (end < 0) fail('unterminated string');
    const value = text.slice(position, end);
    position = end + 1;
    return value;
  };
  const expression = () => {
    skipSpace();
    if (text[position] === "'") return string();
    const name = /^[A-Za-z]+/.exec(text.slice(position))?.[0];
    if (!name) fail('expected a function, a variable or a string');
    position += name.length;
    if (name === 'variables') {
      expect('[');
      const variable = string();
      expect(']');
      return env[variable] ?? '';
    }
    expect('(');
    const args = [];
    skipSpace();
    if (text[position] !== ')') {
      args.push(expression());
      for (skipSpace(); text[position] === ','; skipSpace()) {
        position++;
        args.push(expression());
      }
    }
    expect(')');
    const same = (left, right) => String(left).toLowerCase() === String(right).toLowerCase();
    switch (name) {
      case 'succeeded':
        if (args.length !== 0) fail('succeeded() takes no arguments');
        return true;
      case 'and':
        return args.every(Boolean);
      case 'or':
        return args.some(Boolean);
      case 'not':
        if (args.length !== 1) fail('not() takes one argument');
        return !args[0];
      case 'eq':
      case 'ne':
        if (args.length !== 2) fail(`${name}() takes two arguments`);
        return same(args[0], args[1]) === (name === 'eq');
      default:
        return fail(`unknown function ${name}`);
    }
  };
  const result = expression();
  skipSpace();
  if (position !== text.length) fail('unexpected text after the condition');
  if (typeof result !== 'boolean') fail('the condition is not a boolean');
  return result;
}

// Runs a step's script as the Bash@3 task does: without -e, failing on a non-zero exit, and on any output to stderr
// when the step sets failOnStderr.
function runStep(step, cwd, env) {
  const result = spawnSync(
    'bash',
    ['--noprofile', '--norc', '-c', expandMacros(step.inputs.script, env)],
    {
      cwd,
      encoding: 'utf8',
      env: { ...process.env, ...env },
    },
  );
  const failOnStderr = String(step.inputs.failOnStderr ?? false) === 'true';
  if (result.status !== 0 || (failOnStderr && result.stderr.trim() !== '')) {
    throw new Error(`step '${step.displayName}' failed:\n${result.stdout}${result.stderr}`);
  }
  return result;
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
      const result = runStep(step, cwd, env);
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
