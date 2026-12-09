import type { DataReference } from '../layout/data-reference.ts';
import type { Layout } from '../layout/layout.ts';
import type { Value } from './values.ts';

export interface TextVariable {
  key: string;
  dataSource: string;
  defaultValue?: string | null;
}

export interface TextResource {
  id: string;
  value: string;
  variables?: TextVariable[];
}

export interface Option {
  value: string;
  label: string;
}

export interface InstanceFacts {
  id: string;
  appId: string;
  partyId: string;
  partyType: 'org' | 'person' | 'selfIdentified' | 'unknown';
  ownerName?: string;
  dataTypes: string[];
}

export interface TaskFacts {
  taskId: string;
  read: boolean;
  write: boolean;
  actions: Record<string, boolean>;
}

/**
 * What the oracle knows about the running app. A function that needs a fact that is left out evaluates to Unknown.
 * `instance: null` says the app is stateless, which is not the same as not knowing.
 */
export interface Facts {
  data?: { defaultDataType?: string; models: Record<string, unknown> };
  /** The repeating row an expression is evaluated in, such as `Companies[1]`. */
  location?: DataReference;
  layout?: Layout;
  currentPage?: string;
  instance?: InstanceFacts | null;
  task?: TaskFacts;
  frontendSettings?: Record<string, unknown>;
  textResources?: TextResource[];
  /** app-frontend's own texts in the current language, such as `dateTime.am`. */
  builtInTexts?: Record<string, unknown>;
  language?: string;
  options?: Record<string, Option[]>;
  externalApis?: Record<string, unknown>;
  positionalArguments?: Value[];
  valueArguments?: { data: Record<string, Value>; defaultKey?: string };
}
