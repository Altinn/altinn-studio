import type { APIRequestContext, APIResponse } from '@playwright/test';

import type { InstanceFacts, TaskFacts, TextResource } from '../domain/expressions/facts.ts';
import { type InstanceRoute, instanceApiPath } from './routes.ts';

interface Instance {
  id: string;
  appId: string;
  instanceOwner: {
    partyId: string;
    personNumber?: string | null;
    organisationNumber?: string | null;
    username?: string | null;
  };
  data: { id: string; dataType: string }[];
  process?: { currentTask?: { elementId: string }; ended?: string | null };
}

interface ProcessState {
  currentTask?: {
    elementId: string;
    read?: boolean;
    write?: boolean;
    actions?: Record<string, boolean>;
  };
  ended?: string | null;
}

const XSRF_COOKIE = 'XSRF-TOKEN';
const JSON_HEADERS = { Accept: 'application/json' };

async function json<T>(response: APIResponse): Promise<T> {
  if (!response.ok()) {
    throw new Error(
      `${response.status()} from ${response.url()}: ${(await response.text()).slice(0, 300)}`,
    );
  }
  return (await response.json()) as T;
}

const partyTypeOf = ({
  organisationNumber,
  personNumber,
  username,
}: Instance['instanceOwner']): InstanceFacts['partyType'] =>
  organisationNumber ? 'org' : personNumber ? 'person' : username ? 'selfIdentified' : 'unknown';

/** The app's own HTTP API, called with the logged-in user's cookies. */
export function appApi(request: APIRequestContext, baseUrl: string, appId: string) {
  const get = <T>(path: string) =>
    request.get(`${baseUrl}${path}`, { headers: JSON_HEADERS }).then(json<T>);

  async function xsrfHeader(): Promise<Record<string, string>> {
    const cookies = await request.storageState();
    const token = cookies.cookies.find((cookie) => cookie.name === XSRF_COOKIE)?.value;
    return token ? { 'X-XSRF-TOKEN': token } : {};
  }

  async function dataElementId(route: InstanceRoute, dataType: string): Promise<string> {
    const instance = await get<Instance>(instanceApiPath(route));
    const element = instance.data.find((candidate) => candidate.dataType === dataType);
    if (!element) {
      throw new Error(`The instance has no data element of type ${dataType}`);
    }
    return element.id;
  }

  return {
    async instance(
      route: InstanceRoute,
    ): Promise<{ facts: InstanceFacts; taskId?: string; ended: boolean }> {
      const instance = await get<Instance>(instanceApiPath(route));
      return {
        facts: {
          id: instance.id,
          appId: instance.appId,
          partyId: instance.instanceOwner.partyId,
          partyType: partyTypeOf(instance.instanceOwner),
          dataTypes: instance.data.map((element) => element.dataType),
        },
        taskId: instance.process?.currentTask?.elementId,
        ended: Boolean(instance.process?.ended),
      };
    },

    async task(route: InstanceRoute): Promise<TaskFacts | undefined> {
      const { currentTask } = await get<ProcessState>(`${instanceApiPath(route)}/process`);
      return (
        currentTask && {
          taskId: currentTask.elementId,
          read: Boolean(currentTask.read),
          write: Boolean(currentTask.write),
          actions: currentTask.actions ?? {},
        }
      );
    },

    async formData(route: InstanceRoute, dataType: string): Promise<unknown> {
      return get(`${instanceApiPath(route)}/data/${await dataElementId(route, dataType)}`);
    },

    async replaceFormData(route: InstanceRoute, dataType: string, data: unknown): Promise<void> {
      const path = `${instanceApiPath(route)}/data/${await dataElementId(route, dataType)}`;
      const response = await request.put(`${baseUrl}${path}`, {
        headers: { ...JSON_HEADERS, 'Content-Type': 'application/json', ...(await xsrfHeader()) },
        data: JSON.stringify(data),
      });
      if (!response.ok()) {
        throw new Error(
          `The app did not save the data: ${response.status()} ${(await response.text()).slice(0, 300)}`,
        );
      }
    },

    frontendSettings: () => get<Record<string, unknown>>(`/${appId}/api/v1/applicationsettings`),

    options: (optionsId: string, language: string) =>
      get<{ value: unknown; label: string }[]>(
        `/${appId}/api/options/${encodeURIComponent(optionsId)}?language=${language}`,
      ),

    texts: (language: string) =>
      get<{ resources: TextResource[] }>(`/${appId}/api/v1/texts/${language}`).then(
        (texts) => texts.resources,
      ),
  };
}

export type AppApi = ReturnType<typeof appApi>;
