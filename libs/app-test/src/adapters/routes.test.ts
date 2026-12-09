import { describe, expect, it } from 'vitest';

import { pageUrl, parseInstanceRoute } from './routes.ts';

const appId = 'ttd/app';
const guid = 'b3a2c1d0-0000-4000-8000-000000000001';

describe('instance routes', () => {
  it('reads and builds hash routes of app-frontend v4', () => {
    const route = parseInstanceRoute(
      `http://local.altinn.cloud/ttd/app/#/instance/501337/${guid}/Task_1/Side%201`,
      appId,
    );
    expect(route).toEqual({
      appId,
      partyId: '501337',
      instanceGuid: guid,
      taskId: 'Task_1',
      page: 'Side 1',
      hashRouting: true,
    });
    expect(pageUrl(route!, 'Task_1', 'Neste side')).toBe(
      `/ttd/app/#/instance/501337/${guid}/Task_1/Neste%20side`,
    );
  });

  it('reads and builds path routes of app-frontend v9', () => {
    const route = parseInstanceRoute(
      `http://local.altinn.cloud/ttd/app/instance/501337/${guid}/Task_1?pdf=1`,
      appId,
    );
    expect(route).toMatchObject({ taskId: 'Task_1', page: undefined, hashRouting: false });
    expect(pageUrl(route!, 'Task_1', 'start')).toBe(
      `/ttd/app/instance/501337/${guid}/Task_1/start`,
    );
  });

  it('is undefined outside an instance, such as on party selection', () => {
    expect(
      parseInstanceRoute('http://local.altinn.cloud/ttd/app/party-selection/explained', appId),
    ).toBeUndefined();
  });
});
