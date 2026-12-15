import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { basename, join } from 'node:path';

import type { AppFiles, RawLayoutSet } from '../domain/app-map/app-files.ts';
import { type AppMap, buildAppMap } from '../domain/app-map/app-map.ts';
import { businessRegisterIn } from '../domain/test-data/registers.ts';
import { parseJsonWithComments } from './jsonc.ts';
import type { Option, TextResource } from '../domain/expressions/facts.ts';

const BYTE_ORDER_MARK = /^\uFEFF/;

const readText = (file: string) => readFileSync(file, 'utf8').replace(BYTE_ORDER_MARK, '');
const readJson = <T>(file: string): T => parseJsonWithComments(readText(file)) as T;
const readOptionalText = (file: string) => (existsSync(file) ? readText(file) : undefined);

function jsonFilesByName(
  folder: string,
  accept: (name: string) => boolean = () => true,
): Record<string, unknown> {
  if (!existsSync(folder)) {
    return {};
  }
  return Object.fromEntries(
    readdirSync(folder)
      .filter((name) => name.endsWith('.json') && accept(name))
      .map((name) => [basename(name, '.json'), readJson(join(folder, name))]),
  );
}

const subfolders = (folder: string) =>
  readdirSync(folder, { withFileTypes: true })
    .filter((entry) => entry.isDirectory())
    .map((entry) => entry.name);

function legacyRulesIn(folder: string): RawLayoutSet['legacyRules'] {
  const configuration = readOptionalText(join(folder, 'RuleConfiguration.json'));
  const handlerSource = readOptionalText(join(folder, 'RuleHandler.js'));
  return configuration && handlerSource
    ? { configuration: parseJsonWithComments(configuration), handlerSource }
    : undefined;
}

function layoutSetIn(
  folder: string,
  set: Pick<RawLayoutSet, 'id' | 'dataType' | 'tasks'>,
): RawLayoutSet {
  const settingsFile = join(folder, 'Settings.json');
  return {
    ...set,
    settings: existsSync(settingsFile) ? readJson(settingsFile) : {},
    layouts: jsonFilesByName(join(folder, 'layouts')),
    legacyRules: legacyRulesIn(folder),
  };
}

interface LayoutSetsFile {
  sets: { id: string; dataType?: string; tasks?: string[] }[];
}

/**
 * v8 apps list their layout sets in layout-sets.json, or have one set directly in ui/. v9 apps have a folder in ui/
 * per process task, named after the task, and name the data type in its Settings.json.
 */
function layoutSetsIn(ui: string): RawLayoutSet[] {
  if (!existsSync(ui)) {
    return [];
  }
  const layoutSetsFile = join(ui, 'layout-sets.json');
  if (existsSync(layoutSetsFile)) {
    return readJson<LayoutSetsFile>(layoutSetsFile).sets.map((set) =>
      layoutSetIn(join(ui, set.id), { id: set.id, dataType: set.dataType, tasks: set.tasks ?? [] }),
    );
  }
  if (existsSync(join(ui, 'layouts'))) {
    return [layoutSetIn(ui, { id: 'layouts', tasks: [] })];
  }
  return subfolders(ui)
    .filter((name) => existsSync(join(ui, name, 'Settings.json')))
    .map((name) => layoutSetIn(join(ui, name), { id: name, tasks: [name] }));
}

function textResourcesIn(folder: string): Record<string, TextResource[]> {
  const files = jsonFilesByName(folder, (name) => name.startsWith('resource.'));
  return Object.fromEntries(
    Object.values(files as Record<string, { language: string; resources: TextResource[] }>).map(
      (file) => [file.language, file.resources],
    ),
  );
}

/** The C# files of the app, without build output. */
function codeIn(folder: string): string[] {
  if (!existsSync(folder)) {
    return [];
  }
  return readdirSync(folder, { withFileTypes: true }).flatMap((entry) => {
    const path = join(folder, entry.name);
    if (entry.isDirectory()) {
      return ['bin', 'obj', 'node_modules'].includes(entry.name) ? [] : codeIn(path);
    }
    return entry.name.endsWith('.cs') ? [readFileSync(path, 'utf8')] : [];
  });
}

/**
 * The Business Register the app calls when it runs locally, as studioctl runs it, in Development: the address in
 * appsettings.Development.json, else in appsettings.json, else one written in the code.
 */
const businessRegisterOf = (app: string, code: string[]) =>
  businessRegisterIn([
    readOptionalText(join(app, 'appsettings.Development.json')),
    readOptionalText(join(app, 'appsettings.json')),
    code.join('\n'),
  ]);

/** The major version of the Altinn.App packages in App.csproj. */
function altinnAppMajorOf(app: string): number | undefined {
  const csproj = readOptionalText(join(app, 'App.csproj')) ?? '';
  const major = /Altinn\.App\.(?:Core|Api)"\s+Version="\[?(\d+)/.exec(csproj)?.[1];
  return major ? Number(major) : undefined;
}

export function readAppFiles(appDir: string): AppFiles {
  const app = join(appDir, 'App');
  const code = codeIn(app);
  return {
    metadata: readJson(join(app, 'config', 'applicationmetadata.json')),
    layoutSets: layoutSetsIn(join(app, 'ui')),
    policyXml: readOptionalText(join(app, 'config', 'authorization', 'policy.xml')),
    textResources: textResourcesIn(join(app, 'config', 'texts')),
    codeLists: jsonFilesByName(join(app, 'options')) as Record<string, Option[]>,
    dataModelSchemas: Object.fromEntries(
      Object.entries(
        jsonFilesByName(join(app, 'models'), (name) => name.endsWith('.schema.json')),
      ).map(([name, schema]) => [name.replace(/\.schema$/, ''), schema]),
    ),
    businessRegister: businessRegisterOf(app, code),
    code,
    processXml: readOptionalText(join(app, 'config', 'process', 'process.bpmn')),
    altinnAppMajor: altinnAppMajorOf(app),
    expressionValidations: Object.fromEntries(
      Object.entries(
        jsonFilesByName(join(app, 'models'), (name) => name.endsWith('.validation.json')),
      ).map(([name, config]) => [name.replace(/\.validation$/, ''), config]),
    ),
  };
}

export const appMap = (appDir: string): AppMap => buildAppMap(readAppFiles(appDir));
