import { useEffect, useState } from 'react';

export type Route =
  | { page: 'overview' }
  | { page: 'runs' }
  | { page: 'run'; runId: number }
  | { page: 'app'; appId: string };

export const hrefs = {
  overview: '#/',
  runs: '#/kjoringer',
  run: (runId: number) => `#/kjoringer/${runId}`,
  app: (appId: string) => `#/apper/${appId}`,
};

function routeOf(hash: string): Route {
  const path = hash.replace(/^#/, '');
  const run = /^\/kjoringer\/(\d+)$/.exec(path);
  if (run) {
    return { page: 'run', runId: Number(run[1]) };
  }
  const app = /^\/apper\/([^/]+\/[^/]+)$/.exec(path);
  if (app) {
    return { page: 'app', appId: decodeURIComponent(app[1]) };
  }
  return path === '/kjoringer' ? { page: 'runs' } : { page: 'overview' };
}

/** The page in the address, after the #, so that the lab serves one HTML page for all of them. */
export function useRoute(): Route {
  const [route, setRoute] = useState(() => routeOf(window.location.hash));
  useEffect(() => {
    const onChange = () => {
      setRoute(routeOf(window.location.hash));
      window.scrollTo(0, 0);
    };
    window.addEventListener('hashchange', onChange);
    return () => window.removeEventListener('hashchange', onChange);
  }, []);
  return route;
}

export const navigate = (href: string) => {
  window.location.hash = href.replace(/^#/, '');
};
