/** What an app's folder says about it, read from disk by an adapter. */
export interface AppFolder {
  dir: string;
  folderName: string;
  /** `org/app` from App/config/applicationmetadata.json. */
  metadataId?: string;
  /** The text of App/App.csproj. */
  projectFile?: string;
}

export interface CatalogApp {
  /** `org/app`, as the app names itself. */
  id: string;
  org: string;
  app: string;
  dir: string;
  /** The major version of Altinn.App the app runs on. */
  altinnAppVersion?: number;
  targetFramework?: string;
  runnable: boolean;
  /** Why the app cannot run on this machine. Not a failure of the app. */
  notRunnableReason?: string;
}

/** The Altinn.App versions app-test supports. */
const SUPPORTED_ALTINN_APP_VERSIONS = [8, 9];
/** An app without an Altinn.App package builds against the source in this repository, which is v9. */
const SOURCE_ALTINN_APP_VERSION = 9;

const TARGET_FRAMEWORK = /<TargetFramework>\s*([^<\s]+)\s*<\/TargetFramework>/;
const ALTINN_APP_PACKAGE =
  /<PackageReference\s+Include="Altinn\.App\.(?:Core|Api)"\s+Version="[^\d"]*(\d+)/;
const FOLDER_NAME = /^(?<org>[^-]+)-[^-]+-(?<app>.+)$/;

export const targetFrameworkOf = (projectFile: string): string | undefined =>
  TARGET_FRAMEWORK.exec(projectFile)?.[1];

export function altinnAppVersionOf(projectFile: string): number {
  const version = ALTINN_APP_PACKAGE.exec(projectFile)?.[1];
  return version ? Number(version) : SOURCE_ALTINN_APP_VERSION;
}

/** The .NET major version a target framework such as `net8.0` needs. */
export function dotnetVersionOf(targetFramework: string): number | undefined {
  const version = /^net(\d+)\./.exec(targetFramework)?.[1];
  return version ? Number(version) : undefined;
}

/** Folders fetched from Altinn Studio are named `<org>-<environment>-<app>`; other folders are named after the app. */
function idFromFolderName(folderName: string): string {
  const match = FOLDER_NAME.exec(folderName);
  return match ? `${match.groups!.org}/${match.groups!.app}` : folderName;
}

function whyNotRunnable(
  folder: AppFolder,
  targetFramework: string | undefined,
  altinnAppVersion: number | undefined,
  installedDotnetVersions: readonly number[],
): string | undefined {
  if (!folder.metadataId) {
    return 'Mangler App/config/applicationmetadata.json';
  }
  if (!targetFramework || altinnAppVersion === undefined) {
    return 'Fant ikke målrammeverket i App/App.csproj';
  }
  if (!SUPPORTED_ALTINN_APP_VERSIONS.includes(altinnAppVersion)) {
    return `Altinn.App v${altinnAppVersion} støttes ikke av app-test, bare v8 og v9`;
  }
  const dotnetVersion = dotnetVersionOf(targetFramework);
  if (dotnetVersion === undefined || !installedDotnetVersions.includes(dotnetVersion)) {
    return `${targetFramework} krever .NET ${dotnetVersion ?? '?'}, som ikke er installert her`;
  }
  return undefined;
}

export function describeApp(
  folder: AppFolder,
  installedDotnetVersions: readonly number[],
): CatalogApp {
  const id = folder.metadataId ?? idFromFolderName(folder.folderName);
  const [org, ...rest] = id.split('/');
  const targetFramework = folder.projectFile ? targetFrameworkOf(folder.projectFile) : undefined;
  const altinnAppVersion = folder.projectFile ? altinnAppVersionOf(folder.projectFile) : undefined;
  const notRunnableReason = whyNotRunnable(
    folder,
    targetFramework,
    altinnAppVersion,
    installedDotnetVersions,
  );
  return {
    id,
    org,
    app: rest.join('/'),
    dir: folder.dir,
    altinnAppVersion,
    targetFramework,
    runnable: notRunnableReason === undefined,
    notRunnableReason,
  };
}

/** One entry per app id, in id order. The first folder found wins when two hold the same app. */
export function buildCatalog(
  folders: readonly AppFolder[],
  installedDotnetVersions: readonly number[],
): CatalogApp[] {
  const byId = new Map<string, CatalogApp>();
  for (const folder of folders) {
    const app = describeApp(folder, installedDotnetVersions);
    if (!byId.has(app.id)) {
      byId.set(app.id, app);
    }
  }
  return [...byId.values()].sort((a, b) => a.id.localeCompare(b.id));
}
