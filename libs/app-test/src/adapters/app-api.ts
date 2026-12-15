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
  data: { id: string; dataType: string; tags?: string[] | null }[];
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

/**
 * The app's own HTTP API, called with the logged-in user's cookies. A call may take up to `timeout` ms: on a busy
 * localtest a v9 app's call that runs a workflow can take longer than Playwright's default of 30 seconds.
 */
export function appApi(
  request: APIRequestContext,
  baseUrl: string,
  appId: string,
  timeout?: number,
) {
  const get = <T>(path: string) =>
    request.get(`${baseUrl}${path}`, { headers: JSON_HEADERS, timeout }).then(json<T>);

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
    /** The ids of the data elements of the type that have no tag, such as attachments a user has not tagged yet. */
    async untaggedDataElements(route: InstanceRoute, dataType: string): Promise<string[]> {
      const instance = await get<Instance>(instanceApiPath(route));
      return instance.data
        .filter((element) => element.dataType === dataType && (element.tags ?? []).length === 0)
        .map((element) => element.id);
    },

    /**
     * Tags a data element as app-frontend does after a FileUploadWithTag upload: with PUT and the list of tags, or on an
     * older backend that has no PUT, with POST and one tag.
     */
    async tagDataElement(route: InstanceRoute, dataElementId: string, tag: string): Promise<void> {
      const path = `${baseUrl}${instanceApiPath(route)}/data/${dataElementId}/tags`;
      const headers = {
        ...JSON_HEADERS,
        'Content-Type': 'application/json',
        ...(await xsrfHeader()),
      };
      let response = await request.put(path, {
        headers,
        data: JSON.stringify({ tags: [tag] }),
        timeout,
      });
      if (response.status() === 404 || response.status() === 405) {
        response = await request.post(path, { headers, data: JSON.stringify(tag), timeout });
      }
      if (!response.ok()) {
        throw new Error(
          `The app did not tag the attachment: ${response.status()} ${(await response.text()).slice(0, 300)}`,
        );
      }
    },

    /** The data type of each data element in the instance, by the element's id. */
    async dataTypesById(route: InstanceRoute): Promise<Record<string, string>> {
      const instance = await get<Instance>(instanceApiPath(route));
      return Object.fromEntries(instance.data.map((element) => [element.id, element.dataType]));
    },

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
        timeout,
      });
      if (!response.ok()) {
        throw new Error(
          `The app did not save the data: ${response.status()} ${(await response.text()).slice(0, 300)}`,
        );
      }
    },

    /** Adds a data element of the type with the data, as app-frontend adds an entry to a subform. */
    async addDataElement(route: InstanceRoute, dataType: string, data: unknown): Promise<void> {
      const path = `${instanceApiPath(route)}/data/type/${encodeURIComponent(dataType)}`;
      const response = await request.post(`${baseUrl}${path}`, {
        headers: { ...JSON_HEADERS, 'Content-Type': 'application/json', ...(await xsrfHeader()) },
        data: JSON.stringify(data),
        timeout,
      });
      if (!response.ok()) {
        throw new Error(
          `The app did not add the ${dataType} entry: ${response.status()} ${(await response.text()).slice(0, 300)}`,
        );
      }
    },

    /**
     * The app's own validation of the instance, as the backend runs it before the process moves on: each issue with
     * the data model field it is on, when it is on one.
     */
    validationIssues: (route: InstanceRoute, language: string) =>
      get<ValidationIssue[]>(`${instanceApiPath(route)}/validate?language=${language}`),

    frontendSettings: () => get<Record<string, unknown>>(`/${appId}/api/v1/applicationsettings`),

    /**
     * The options the app gives for the id, with the query parameters the component sends. With an instance, the
     * options are the secure ones the app gives only for that instance.
     */
    options: (
      optionsId: string,
      language: string,
      query: Record<string, string> = {},
      route?: InstanceRoute,
    ) =>
      get<{ value: unknown; label: string }[]>(
        `${route ? `${instanceApiPath(route)}/options` : `/${appId}/api/options`}/${encodeURIComponent(optionsId)}?${new URLSearchParams({ language, ...query })}`,
      ),

    texts: (language: string) =>
      get<{ resources: TextResource[] }>(`/${appId}/api/v1/texts/${language}`).then(
        (texts) => texts.resources,
      ),
  };
}

export type AppApi = ReturnType<typeof appApi>;

/** One issue in the app's validation. The backend writes `severity` as a number, where 1 is an error. */
export interface ValidationIssue {
  field?: string | null;
  /** The data element the issue is in, such as a subform's entry. */
  dataElementId?: string | null;
  severity: number | string;
  description?: string | null;
}
