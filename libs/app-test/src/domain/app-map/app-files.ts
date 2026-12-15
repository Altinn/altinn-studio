import type { Option, TextResource } from '../expressions/facts.ts';

/** The configuration files of an app, read but not interpreted. The app map is built from these. */
export type BusinessRegister = 'production' | 'test';

export interface AppFiles {
  metadata: ApplicationMetadata;
  layoutSets: RawLayoutSet[];
  policyXml?: string;
  textResources: Record<string, TextResource[]>;
  /** Code lists from App/options, by options id. */
  codeLists: Record<string, Option[]>;
  /** The JSON Schemas of the data models in App/models, by file name without `.schema.json`. */
  dataModelSchemas?: Record<string, unknown>;
  /** The expression validations in App/models, by data type: the file name without `.validation.json`. */
  expressionValidations?: Record<string, unknown>;
  /**
   * The Business Register (Enhetsregisteret) the app looks organisation numbers up in when it runs locally: the
   * production one at data.brreg.no, or the test one at data.ppe.brreg.no, which has only synthetic organizations.
   */
  businessRegister?: BusinessRegister;
  /** The process, App/config/process/process.bpmn. */
  processXml?: string;
  /** The C# files of the app, without build output, for what only the code says, such as the XML roots of models. */
  code?: string[];
  /** The major version of Altinn.App the app uses, from App.csproj. v8 apps run app-frontend v4, which routes with `#/`. */
  altinnAppMajor?: number;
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
    allowedContentTypes?: string[] | null;
    /** How many data elements of the type the instance must have, such as entries of a subform. */
    minCount?: number | null;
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
