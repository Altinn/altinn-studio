/** A file to upload, with the bytes as base64 so it can be passed into the browser and built there with `new File`. */
export interface TestFile {
  name: string;
  /** The `type` of the `File`, which app-frontend sends as the upload's Content-Type. */
  mimeType: string;
  base64: string;
}

const text = (content: string) => btoa(content);

const EMPTY_ZIP = 'UEsFBgAAAAAAAAAAAAAAAAAAAAAAAA==';

// The backend accepts an upload only when the file ending maps to the Content-Type it was sent with, so each sample
// has the ending that the backend's MimeTypeMap gives its type. The content is the smallest that is still valid.
const SAMPLES: Record<string, { ending: string; base64: string }> = {
  'application/pdf': {
    ending: 'pdf',
    base64: text(
      '%PDF-1.4\n1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj 2 0 obj<</Type/Pages/Kids[3 0 R]/Count 1>>endobj 3 0 obj<</Type/Page/MediaBox[0 0 200 200]/Parent 2 0 R>>endobj\ntrailer<</Root 1 0 R>>\n%%EOF\n',
    ),
  },
  'image/png': {
    ending: 'png',
    base64:
      'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=',
  },
  'image/gif': { ending: 'gif', base64: 'R0lGODlhAQABAIAAAP///wAAACwAAAAAAQABAAACAkQBADs=' },
  'text/plain': { ending: 'txt', base64: text('testvedlegg\n') },
  'text/csv': { ending: 'csv', base64: text('a,b\n1,2\n') },
  'application/json': { ending: 'json', base64: text('{}\n') },
  'application/xml': { ending: 'xml', base64: text('<?xml version="1.0"?><testvedlegg/>\n') },
  'text/xml': { ending: 'xml', base64: text('<?xml version="1.0"?><testvedlegg/>\n') }, // An empty ZIP archive. An .xlsx is a ZIP archive too, and the backend checks only the ending and the Content-Type
  // unless the app analyses the content itself.
  'application/zip': { ending: 'zip', base64: EMPTY_ZIP },
  'application/x-zip-compressed': { ending: 'zip', base64: EMPTY_ZIP },
  'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet': {
    ending: 'xlsx',
    base64: EMPTY_ZIP,
  },
};

const PREFERRED = 'application/pdf';

const endingOf = (ending: string) => ending.trim().replace(/^\./, '').toLowerCase();

/**
 * A file the data type accepts, with the content type it expects: a PDF when it accepts any type or PDF, otherwise
 * the first allowed type the test has a sample of. `validFileEndings` is the FileUpload component's, when it limits
 * them, since app-frontend refuses other endings before they reach the backend. Undefined when no sample fits.
 */
export function testFileFor(
  allowedContentTypes: string[],
  validFileEndings?: string[],
): TestFile | undefined {
  const allowed = allowedContentTypes.map((type) => type.toLowerCase());
  const anyType = allowed.length === 0 || allowed.includes('application/octet-stream');
  const candidates = anyType
    ? [PREFERRED, ...Object.keys(SAMPLES)]
    : [PREFERRED, ...allowed].filter((type) => allowed.includes(type));
  const endings = validFileEndings?.map(endingOf);
  const mimeType = candidates.find(
    (type) => SAMPLES[type] && (!endings || endings.includes(SAMPLES[type].ending)),
  );
  if (!mimeType) {
    return undefined;
  }
  const { ending, base64 } = SAMPLES[mimeType];
  return { name: `testvedlegg.${ending}`, mimeType, base64 };
}
