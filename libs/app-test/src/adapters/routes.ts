/**
 * Where the app is, from its URL. app-frontend v4 (v8 apps) routes with the hash, `/org/app/#/instance/...`, and
 * v9 with the path, `/org/app/instance/...`. Tests never see the difference.
 */
export interface InstanceRoute {
  appId: string;
  partyId: string;
  instanceGuid: string;
  taskId?: string;
  page?: string;
  hashRouting: boolean;
}

export function parseInstanceRoute(url: string, appId: string): InstanceRoute | undefined {
  const { hash, pathname } = new URL(url);
  const hashRouting = hash.startsWith('#/');
  const route = hashRouting ? hash.slice(1) : pathname.slice(`/${appId}`.length);
  const [, kind, partyId, instanceGuid, taskId, page] = route.split(/[/?]/);
  if (kind !== 'instance' || !partyId || !instanceGuid) {
    return undefined;
  }
  return {
    appId,
    partyId,
    instanceGuid,
    taskId,
    page: page && decodeURIComponent(page),
    hashRouting,
  };
}

export function pageUrl(route: InstanceRoute, taskId: string, page: string): string {
  const path = `/instance/${route.partyId}/${route.instanceGuid}/${taskId}/${encodeURIComponent(page)}`;
  return route.hashRouting ? `/${route.appId}/#${path}` : `/${route.appId}${path}`;
}

export const instanceApiPath = (route: InstanceRoute) =>
  `/${route.appId}/instances/${route.partyId}/${route.instanceGuid}`;
