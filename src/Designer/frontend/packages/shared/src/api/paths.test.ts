import { describe, expect, test } from 'vitest';
import { appPolicyRulePath, processEditorDataTypePath, repoDownloadPath } from './paths';
import { app, org } from '@designer/testing/testids';

describe('paths', () => {
  test('Params works as intended', () => {
    const url = repoDownloadPath(org, app, true);
    expect(url.endsWith('full=true')).toBeTruthy();
  });

  describe('processEditorDataTypePath', () => {
    // The backend requires one query key per content type to bind the List<string> parameter.
    test('repeats the query key for each allowed content type', () => {
      const url = processEditorDataTypePath(org, app, 'signatures-pdf-1234', {
        taskId: 'task_1',
        allowedContentTypes: ['application/pdf', 'application/json'],
      });
      expect(url).toContain('allowedContentTypes=application%2Fpdf&allowedContentTypes=application%2Fjson');
    });

    test('omits the content type query parameter when no types are specified', () => {
      const url = processEditorDataTypePath(org, app, 'signatures-pdf-1234', { taskId: 'task_1' });
      expect(url).toBe(`/designer/api/${org}/${app}/process-modelling/data-type/signatures-pdf-1234?taskId=task_1`);
    });

    test('adds the minimum count and required actions', () => {
      const url = processEditorDataTypePath(org, app, 'signatures-1234', {
        taskId: 'task_1',
        minCount: 1,
        actionRequiredToRead: 'signature-access',
        actionRequiredToWrite: 'signature-access',
      });
      expect(url).toBe(`/designer/api/${org}/${app}/process-modelling/data-type/signatures-1234?taskId=task_1&minCount=1&actionRequiredToRead=signature-access&actionRequiredToWrite=signature-access`);
    });
  });

  test('appPolicyRulePath encodes the rule id as a query parameter', () => {
    const url = appPolicyRulePath(org, app, 'urn:altinn:resource:app_ttd_app:policyid:1:ruleid:Task_1');
    expect(url).toBe(`/designer/api/${org}/${app}/policy/rules?ruleId=urn%3Aaltinn%3Aresource%3Aapp_ttd_app%3Apolicyid%3A1%3Aruleid%3ATask_1`);
  });
});
