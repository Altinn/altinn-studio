import type { ApplicationMetadata } from './app-files.ts';

/** Form data that is sent with the request that creates the instance, as a part named after its data type. */
export interface InstantiationPart {
  dataType: string;
  /** The form data, empty, as XML that the app's model class reads. */
  xml: string;
}

/** The first task of the process: the one the start event leads to. */
export function firstTaskIn(processXml: string): string | undefined {
  const start = /<(?:\w+:)?startEvent\b[^>]*>([\s\S]*?)<\/(?:\w+:)?startEvent>/.exec(
    processXml,
  )?.[1];
  const flow = start && /<(?:\w+:)?outgoing>\s*([^<\s]+)\s*</.exec(start)?.[1];
  if (!flow) {
    return undefined;
  }
  const sequenceFlow = new RegExp(`<(?:\\w+:)?sequenceFlow\\b[^>]*\\bid="${flow}"[^>]*>`).exec(
    processXml,
  )?.[0];
  return sequenceFlow && /\btargetRef="([^"]+)"/.exec(sequenceFlow)?.[1];
}

interface XmlRoot {
  name: string;
  namespace?: string;
}

/** The XML root of each model class, by class name, from `[XmlRoot(...)]` in the C# code. */
export function xmlRootsIn(code: string[]): Record<string, XmlRoot> {
  const roots: Record<string, XmlRoot> = {};
  const pattern =
    /\[XmlRoot\(([^)]*)\)\]\s*(?:\[[^\]]*\]\s*)*public\s+(?:sealed\s+|partial\s+)*class\s+(\w+)/g;
  for (const file of code) {
    for (const [, args, className] of file.matchAll(pattern)) {
      const name =
        /ElementName\s*=\s*"([^"]*)"/.exec(args)?.[1] ??
        /^\s*"([^"]*)"/.exec(args)?.[1] ??
        className;
      const namespace = /Namespace\s*=\s*"([^"]*)"/.exec(args)?.[1];
      roots[className] = { name, ...(namespace ? { namespace } : {}) };
    }
  }
  return roots;
}

const escapeXml = (text: string) =>
  text.replaceAll('&', '&amp;').replaceAll('"', '&quot;').replaceAll('<', '&lt;');

/**
 * The form data an app expects with the request that creates an instance: that of each data type of the first task
 * that the app does not create itself (`autoCreate: false`), such as when the service owner creates the instance with
 * the data. Sent with the request, the app's IInstantiationProcessor runs on it, as when the service owner sends it.
 */
export function formDataAtInstantiation(
  metadata: ApplicationMetadata,
  firstTask: string | undefined,
  xmlRoots: Record<string, XmlRoot>,
): InstantiationPart[] {
  if (!firstTask) {
    return [];
  }
  return (metadata.dataTypes ?? []).flatMap((type) => {
    const appLogic = type.appLogic as
      { classRef?: string; autoCreate?: boolean } | null | undefined;
    const tasks = [...(type.taskIds ?? []), ...(type.taskId ? [type.taskId] : [])];
    if (!appLogic?.classRef || appLogic.autoCreate !== false || !tasks.includes(firstTask)) {
      return [];
    }
    const className = appLogic.classRef.split('.').at(-1)!;
    const root = xmlRoots[className] ?? { name: className };
    const namespace = root.namespace ? ` xmlns="${escapeXml(root.namespace)}"` : '';
    return [
      {
        dataType: type.id,
        xml: `<?xml version="1.0" encoding="utf-8"?>\n<${root.name}${namespace} />`,
      },
    ];
  });
}
