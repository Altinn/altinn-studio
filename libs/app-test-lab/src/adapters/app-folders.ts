import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { basename, join } from 'node:path';

import type { AppFolder } from '../domain/catalog.ts';

const BYTE_ORDER_MARK = /^\uFEFF/;

const readOptionalText = (file: string) =>
  existsSync(file) ? readFileSync(file, 'utf8').replace(BYTE_ORDER_MARK, '') : undefined;

function metadataIdIn(appDir: string): string | undefined {
  const metadata = readOptionalText(join(appDir, 'App', 'config', 'applicationmetadata.json'));
  try {
    return metadata ? (JSON.parse(metadata) as { id?: string }).id : undefined;
  } catch {
    return undefined;
  }
}

function readAppFolder(dir: string): AppFolder {
  return {
    dir,
    folderName: basename(dir),
    metadataId: metadataIdIn(dir),
    projectFile: readOptionalText(join(dir, 'App', 'App.csproj')),
  };
}

const isAppFolder = (dir: string) => existsSync(join(dir, 'App'));

/** The app folders in a folder, which is itself an app folder or holds one per app. */
function appFoldersIn(root: string): AppFolder[] {
  if (isAppFolder(root)) {
    return [readAppFolder(root)];
  }
  return readdirSync(root, { withFileTypes: true })
    .filter((entry) => entry.isDirectory())
    .map((entry) => join(root, entry.name))
    .filter(isAppFolder)
    .map(readAppFolder);
}

export const scanAppFolders = (roots: readonly string[]): AppFolder[] =>
  roots.filter((root) => existsSync(root)).flatMap(appFoldersIn);
