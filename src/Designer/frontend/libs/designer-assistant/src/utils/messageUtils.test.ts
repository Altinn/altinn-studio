import { describe, expect, it } from 'vitest';
import {
  createAssistantMessage,
  createUserMessage,
  formatFileSize,
  filterCriticalFileNames,
  isUrlSafe,
} from './messageUtils';
import { MessageAuthor } from '../types/MessageAuthor';

describe('messageUtils', () => {
  describe('createAssistantMessage', () => {
    it('should create an assistant message with the provided content', () => {
      const content = 'Hello, how can I help you?';
      const message = createAssistantMessage(content);

      expect(message.role).toBe(MessageAuthor.Assistant);
      expect(message.content).toBe(content);
      expect(message.createdAt).toEqual(expect.any(String));
    });
  });

  describe('createUserMessage', () => {
    it('should create a user message with the provided content, allowAppChanges flag and attachments', () => {
      const content = 'This is a user message';
      const allowAppChanges = true;
      const attachments = [
        {
          name: 'design.pdf',
          mimeType: 'application/pdf',
          size: 1234,
          dataBase64: 'BASE64',
        },
      ];
      const message = createUserMessage(content, allowAppChanges, attachments);

      expect(message.role).toBe(MessageAuthor.User);
      expect(message.content).toBe(content);
      expect(message.allowAppChanges).toBe(allowAppChanges);
      expect(message.createdAt).toEqual(expect.any(String));
      expect(message.attachments).toEqual(attachments);
    });
  });

  describe('filterCriticalFileNames', () => {
    const policyPath = 'App/config/authorization/policy.xml';
    const appMetaDataPath = 'App/config/applicationmetadata.json';
    const projectPath = 'App/App.csproj';
    const packageJsonPath = 'App/ui/package.json';
    const layoutPath = 'App/ui/layouts/layout.json';

    it('returns only files defined as critical', () => {
      const changedFiles = [policyPath, appMetaDataPath, projectPath, packageJsonPath, layoutPath];
      expect(filterCriticalFileNames(changedFiles)).toEqual([
        policyPath,
        appMetaDataPath,
        projectPath,
        packageJsonPath,
      ]);
    });

    it.each([
      'Dockerfile',
      '.dockerignore',
      'deployment/values.yaml',
      'Directory.Build.props',
      'NuGet.config',
    ])('returns the build and deployment file %s as critical', (filePath) => {
      expect(filterCriticalFileNames([filePath])).toEqual([filePath]);
    });

    it('does not return values.yaml files outside the deployment folder', () => {
      expect(filterCriticalFileNames(['App/values.yaml'])).toEqual([]);
    });

    it('returns an empty array when no critical files are changed', () => {
      expect(filterCriticalFileNames([layoutPath])).toEqual([]);
    });

    it('matches critical file names case-insensitively', () => {
      const changedFiles = ['App/config/authorization/Policy.XML'];
      expect(filterCriticalFileNames(changedFiles)).toEqual(changedFiles);
    });
  });

  describe('formatFileSize', () => {
    it.each([
      { bytes: 0, expected: '0 B' },
      { bytes: 500, expected: '500 B' },
      { bytes: 1023, expected: '1023 B' },
      { bytes: 1024, expected: '1.0 KB' },
      { bytes: 1536, expected: '1.5 KB' },
      { bytes: 1024 * 1024, expected: '1.0 MB' },
      { bytes: 5 * 1024 * 1024, expected: '5.0 MB' },
    ])('formats $bytes bytes as "$expected"', ({ bytes, expected }) => {
      expect(formatFileSize(bytes)).toBe(expected);
    });
  });

  describe('isUrlSafe', () => {
    it.each([
      { url: 'https://example.com', expected: true },
      { url: 'http://example.com/path?query=1', expected: true },
      { url: 'javascript:alert(1)', expected: false },
      { url: 'data:text/html,<script>', expected: false },
      { url: 'ftp://example.com', expected: false },
      { url: 'file:///etc/passwd', expected: false },
      { url: 'not a url', expected: false },
      { url: '', expected: false },
    ])('returns $expected for "$url"', ({ url, expected }) => {
      expect(isUrlSafe(url)).toBe(expected);
    });
  });
});
