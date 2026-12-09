import { type DataReference, readField, transpose } from '../layout/data-reference.ts';
import type { Facts, InstanceFacts, TextVariable } from './facts.ts';
import { Unknown, unknownWithout } from './values.ts';

/** The values `instanceContext` and text variables can read, by app-frontend's names. */
export function instanceContextValues(instance: InstanceFacts): Record<string, string | undefined> {
  return {
    instanceId: instance.id,
    appId: instance.appId,
    instanceOwnerPartyId: instance.partyId,
    instanceOwnerPartyType: instance.partyType,
    instanceOwnerName: instance.ownerName,
  };
}

/**
 * A text by key: the app's text resource with its variables filled in, else app-frontend's own text, else the key.
 * A resource whose value is the key of another resource resolves to that one, as Likert texts rely on.
 */
export function resolveText(key: string, facts: Facts): string | Unknown {
  if (!facts.textResources) {
    return unknownWithout('The text resources');
  }
  const fromResources = resolveResource(key, facts, new Set());
  if (fromResources instanceof Unknown || fromResources !== key) {
    return fromResources;
  }
  if (!facts.builtInTexts) {
    return unknownWithout("app-frontend's own texts");
  }
  const builtIn = facts.builtInTexts[key];
  return typeof builtIn === 'string' ? builtIn : key;
}

function resolveResource(key: string, facts: Facts, visited: Set<string>): string | Unknown {
  const resource = facts.textResources?.find((candidate) => candidate.id === key);
  if (!resource || visited.has(key)) {
    return key;
  }
  const value = resource.variables
    ? fillVariables(resource.value, resource.variables, facts)
    : resource.value;
  if (value instanceof Unknown || value === key) {
    return value;
  }
  return resolveResource(value, facts, new Set([...visited, key]));
}

function fillVariables(text: string, variables: TextVariable[], facts: Facts): string | Unknown {
  let filled = text;
  for (const [index, variable] of variables.entries()) {
    const value = variableValue(variable, facts);
    if (value instanceof Unknown) {
      return value;
    }
    const withDefault = value === variable.key ? (variable.defaultValue ?? value) : value;
    filled = filled.replaceAll(`{${index}}`, withDefault);
  }
  return filled;
}

function variableValue(variable: TextVariable, facts: Facts): string | Unknown {
  if (variable.dataSource.startsWith('dataModel')) {
    return dataModelVariable(variable, facts);
  }
  if (variable.dataSource === 'instanceContext') {
    if (facts.instance === undefined) {
      return unknownWithout('The instance');
    }
    return (facts.instance && instanceContextValues(facts.instance)[variable.key]) ?? variable.key;
  }
  if (variable.dataSource === 'applicationSettings') {
    if (!facts.frontendSettings) {
      return unknownWithout('The frontend settings');
    }
    const setting = facts.frontendSettings[variable.key];
    return setting === undefined ? variable.key : String(setting);
  }
  return variable.key;
}

function dataModelVariable(variable: TextVariable, facts: Facts): string | Unknown {
  if (!facts.data) {
    return unknownWithout('The data');
  }
  const modelName = variable.dataSource.slice('dataModel.'.length);
  const dataType = modelName === 'default' ? facts.data.defaultDataType : modelName;
  if (dataType === undefined) {
    return variable.key;
  }
  const reference: DataReference = { dataType, field: variable.key };
  const { field } = facts.location ? transpose(reference, facts.location) : reference;
  const value = readField(facts.data.models[dataType], field);
  return ['string', 'number', 'boolean'].includes(typeof value) ? String(value) : variable.key;
}
