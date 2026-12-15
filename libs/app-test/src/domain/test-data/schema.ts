/** The part of a JSON Schema node test data is made from. Data model schemas from Altinn Studio use draft 2020-12. */
export interface SchemaNode {
  type?: string | string[];
  $ref?: string;
  properties?: Record<string, SchemaNode>;
  items?: SchemaNode;
  allOf?: SchemaNode[];
  oneOf?: SchemaNode[];
  anyOf?: SchemaNode[];
  enum?: unknown[];
  pattern?: string;
  format?: string;
  minLength?: number;
  maxLength?: number;
  minimum?: number;
  maximum?: number;
  exclusiveMinimum?: number;
  exclusiveMaximum?: number;
  totalDigits?: number;
  fractionDigits?: number;
}

const MAX_REF_DEPTH = 32;

function resolveRef(root: SchemaNode, ref: string): SchemaNode | undefined {
  if (!ref.startsWith('#/')) {
    return undefined;
  }
  let node: unknown = root;
  for (const part of ref.slice(2).split('/')) {
    node = (node as Record<string, unknown> | undefined)?.[
      part.replaceAll('~1', '/').replaceAll('~0', '~')
    ];
  }
  return node as SchemaNode | undefined;
}

/** A node with its `$ref` and `allOf` followed, and the first non-null branch of `oneOf` or `anyOf` taken. */
function flatten(
  root: SchemaNode,
  node: SchemaNode | undefined,
  depth = 0,
): SchemaNode | undefined {
  if (!node || depth > MAX_REF_DEPTH) {
    return node;
  }
  const { $ref, allOf, oneOf, anyOf, ...own } = node;
  let merged: SchemaNode = { ...own };
  if ($ref) {
    merged = { ...flatten(root, resolveRef(root, $ref), depth + 1), ...merged };
  }
  for (const part of allOf ?? []) {
    merged = { ...merged, ...flatten(root, part, depth + 1) };
  }
  const branch = (oneOf ?? anyOf)?.find((option) => {
    const flat = flatten(root, option, depth + 1);
    return flat !== undefined && flat.type !== 'null';
  });
  if (branch) {
    merged = { ...flatten(root, branch, depth + 1), ...merged };
  }
  return merged;
}

/**
 * The schema of a field in the data model, such as `Person.Adresse.Postnummer` or `Barn[0].Navn`. Undefined when the
 * schema does not describe the field.
 */
export function schemaAt(root: SchemaNode, field: string): SchemaNode | undefined {
  let node = flatten(root, root);
  for (const part of field.split('.')) {
    const name = part.replace(/\[\d+\]$/, '');
    node = flatten(root, node?.properties?.[name]);
    if (part !== name || (node && typeOf(node) === 'array')) {
      node = flatten(root, node?.items) ?? node;
    }
  }
  return node;
}

/** The node's type, without `null` when it allows null too. */
export function typeOf(node: SchemaNode): string | undefined {
  const types = Array.isArray(node.type) ? node.type : node.type ? [node.type] : [];
  return types.find((type) => type !== 'null');
}
