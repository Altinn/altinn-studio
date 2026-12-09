import type { Option, TextResource } from '../expressions/facts.ts';

/** The configuration files of an app, read but not interpreted. The app map is built from these. */
export interface AppFiles {
  metadata: ApplicationMetadata;
  layoutSets: RawLayoutSet[];
  policyXml?: string;
  textResources: Record<string, TextResource[]>;
  /** Code lists from App/options, by options id. */
  codeLists: Record<string, Option[]>;
}

export interface ApplicationMetadata {
  id: string;
  partyTypesAllowed?: Record<string, boolean>;
  onEntry?: { show?: string };
  dataTypes?: {
    id: string;
    appLogic?: object | null;
    taskId?: string | null;
    taskIds?: string[] | null;
  }[];
}

export interface RawLayoutSet {
  id: string;
  /** The data type a v8 app names in layout-sets.json. A v9 app names it in Settings.json. */
  dataType?: string;
  tasks: string[];
  settings: {
    pages?: { order?: string[]; groups?: { order?: string[] }[] };
    defaultDataType?: string;
  };
  /** The layout files by page name, as `{ data: { layout, hidden } }`. */
  layouts: Record<string, unknown>;
  legacyRules?: { configuration: unknown; handlerSource: string };
}
