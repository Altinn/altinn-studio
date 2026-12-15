import { describe, expect, it } from 'vitest';

import { testFileFor } from './test-file.ts';

describe('testFileFor', () => {
  it('uploads a PDF when the data type accepts any type', () => {
    expect(testFileFor([])).toMatchObject({ name: 'testvedlegg.pdf', mimeType: 'application/pdf' });
    expect(testFileFor(['application/octet-stream'])?.mimeType).toBe('application/pdf');
  });

  it('prefers a PDF among the allowed types', () => {
    expect(testFileFor(['image/png', 'application/pdf'])?.mimeType).toBe('application/pdf');
  });

  it('uploads the first allowed type it has a sample of, with the ending the backend maps to it', () => {
    expect(testFileFor(['application/vnd.ms-excel', 'Text/XML'])).toMatchObject({
      name: 'testvedlegg.xml',
      mimeType: 'text/xml',
    });
  });

  it('uploads an archive or a spreadsheet when the component allows only those endings', () => {
    expect(testFileFor(['application/xml', 'application/octet-stream'], ['.zip'])).toMatchObject({
      name: 'testvedlegg.zip',
      mimeType: 'application/zip',
    });
    expect(
      testFileFor(['application/vnd.openxmlformats-officedocument.spreadsheetml.sheet'])?.name,
    ).toBe('testvedlegg.xlsx');
  });

  it('keeps to the endings the component allows', () => {
    expect(testFileFor([], ['.png', ' .txt'])?.mimeType).toBe('image/png');
    expect(testFileFor(['application/pdf', 'text/plain'], ['TXT'])?.mimeType).toBe('text/plain');
  });

  it('has no file when no sample fits', () => {
    expect(testFileFor(['application/vnd.ms-excel'])).toBeUndefined();
    expect(testFileFor(['application/pdf'], ['.docx'])).toBeUndefined();
  });

  it('carries the content as base64, so the browser can build the File', () => {
    expect(atob(testFileFor(['application/pdf'])!.base64)).toMatch(/^%PDF-1\.4/);
  });
});
