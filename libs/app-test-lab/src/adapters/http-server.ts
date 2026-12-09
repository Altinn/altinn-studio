import { existsSync, readFileSync, statSync } from 'node:fs';
import { type IncomingMessage, type Server, type ServerResponse, createServer } from 'node:http';
import { extname, join, resolve, sep } from 'node:path';

import { type Lab, LabError } from '../application/lab.ts';
import { isSelection } from '../domain/selection.ts';

const HOST = '127.0.0.1';
const MAX_BODY_BYTES = 64 * 1024;
const HEARTBEAT_MS = 30_000;

const CONTENT_TYPES: Record<string, string> = {
  '.html': 'text/html; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.svg': 'image/svg+xml',
  '.woff2': 'font/woff2',
  '.json': 'application/json',
};

const STATUS_OF_ERROR: Record<LabError['reason'], number> = {
  'environment-down': 409,
  'nothing-selected': 400,
  'not-found': 404,
};

type Handler = (request: IncomingMessage, params: string[]) => Promise<unknown> | unknown;

interface Route {
  method: 'GET' | 'POST';
  path: RegExp;
  handle: Handler;
}

class BadRequest extends Error {}

function sendJson(response: ServerResponse, status: number, body: unknown) {
  response.writeHead(status, { 'content-type': 'application/json; charset=utf-8' });
  response.end(JSON.stringify(body));
}

/** Errors as RFC 9457 problem details. */
function sendProblem(response: ServerResponse, status: number, detail: string) {
  response.writeHead(status, { 'content-type': 'application/problem+json; charset=utf-8' });
  response.end(JSON.stringify({ type: 'about:blank', status, detail }));
}

async function readJson(request: IncomingMessage): Promise<Record<string, unknown>> {
  if (!request.headers['content-type']?.startsWith('application/json')) {
    throw new BadRequest('Send JSON med Content-Type application/json.');
  }
  let body = '';
  for await (const chunk of request) {
    body += chunk;
    if (body.length > MAX_BODY_BYTES) {
      throw new BadRequest('Forespørselen er for stor.');
    }
  }
  try {
    return body ? JSON.parse(body) : {};
  } catch {
    throw new BadRequest('Forespørselen er ikke gyldig JSON.');
  }
}

function concurrencyFrom(value: unknown): number | undefined {
  if (value === undefined) {
    return undefined;
  }
  if (!Number.isInteger(value) || (value as number) < 1) {
    throw new BadRequest('concurrency må være et heltall på 1 eller mer.');
  }
  return value as number;
}

function routesOf(lab: Lab): Route[] {
  return [
    { method: 'GET', path: /^\/api\/overview$/, handle: () => lab.overview() },
    { method: 'GET', path: /^\/api\/apps$/, handle: () => lab.standings() },
    { method: 'GET', path: /^\/api\/apps\/([^/]+\/[^/]+)$/, handle: (_, [id]) => lab.app(id) },
    { method: 'GET', path: /^\/api\/runs$/, handle: () => lab.runs() },
    { method: 'GET', path: /^\/api\/runs\/(\d+)$/, handle: (_, [id]) => lab.run(Number(id)) },
    {
      method: 'POST',
      path: /^\/api\/runs$/,
      handle: async (request) => {
        const { selection, concurrency } = await readJson(request);
        if (!isSelection(selection)) {
          throw new BadRequest('selection mangler eller er ukjent.');
        }
        return lab.startRun(selection, concurrencyFrom(concurrency));
      },
    },
    {
      method: 'POST',
      path: /^\/api\/runs\/(\d+)\/cancel$/,
      handle: (_, [id]) => lab.cancelRun(Number(id)),
    },
  ];
}

function streamEvents(lab: Lab, request: IncomingMessage, response: ServerResponse) {
  response.writeHead(200, {
    'content-type': 'text/event-stream',
    'cache-control': 'no-cache',
    connection: 'keep-alive',
  });
  response.write(': connected\n\n');
  const unsubscribe = lab.subscribe((event) =>
    response.write(`data: ${JSON.stringify(event)}\n\n`),
  );
  const heartbeat = setInterval(() => response.write(': heartbeat\n\n'), HEARTBEAT_MS);
  request.on('close', () => {
    clearInterval(heartbeat);
    unsubscribe();
  });
}

function serveFile(uiDir: string, pathname: string, response: ServerResponse) {
  const requested = resolve(uiDir, `.${decodeURIComponent(pathname)}`);
  const isInside = requested === uiDir || requested.startsWith(uiDir + sep);
  const file =
    isInside && existsSync(requested) && statSync(requested).isFile()
      ? requested
      : join(uiDir, 'index.html');
  if (!existsSync(file)) {
    response.writeHead(503, { 'content-type': 'text/plain; charset=utf-8' });
    response.end('Brukergrensesnittet er ikke bygget. Kjør «yarn build» i libs/app-test-lab.');
    return;
  }
  response.writeHead(200, {
    'content-type': CONTENT_TYPES[extname(file)] ?? 'application/octet-stream',
  });
  response.end(readFileSync(file));
}

/** Only pages served by the lab itself may call it, so that a web page in the browser cannot rebind a name to it. */
const isOwnHost = (request: IncomingMessage, port: number) =>
  request.headers.host === `${HOST}:${port}` || request.headers.host === `localhost:${port}`;

async function handleApi(
  route: Route,
  params: string[],
  request: IncomingMessage,
  response: ServerResponse,
) {
  try {
    const body = await route.handle(request, params);
    if (body === undefined) {
      response.writeHead(204).end();
    } else {
      sendJson(response, route.method === 'POST' ? 201 : 200, body);
    }
  } catch (error) {
    if (error instanceof LabError) {
      sendProblem(response, STATUS_OF_ERROR[error.reason], error.message);
    } else if (error instanceof BadRequest) {
      sendProblem(response, 400, error.message);
    } else {
      console.error(error);
      sendProblem(response, 500, 'Noe gikk galt i labben. Se loggen i terminalen.');
    }
  }
}

/** The lab's JSON API, its live events and its built UI, on the loopback interface only. */
export function startHttpServer(lab: Lab, uiDir: string, port: number): Promise<Server> {
  const routes = routesOf(lab);
  const server = createServer((request, response) => {
    if (!isOwnHost(request, port)) {
      sendProblem(response, 421, 'Bruk adressen labben skrev ut.');
      return;
    }
    const { pathname } = new URL(request.url ?? '/', `http://${HOST}`);
    if (request.method === 'GET' && pathname === '/api/events') {
      streamEvents(lab, request, response);
      return;
    }
    for (const route of routes) {
      const match = route.method === request.method && route.path.exec(pathname);
      if (match) {
        void handleApi(route, match.slice(1).map(decodeURIComponent), request, response);
        return;
      }
    }
    if (pathname.startsWith('/api/')) {
      sendProblem(response, 404, `Fant ikke ${request.method} ${pathname}.`);
      return;
    }
    serveFile(uiDir, pathname, response);
  });
  return new Promise((resolveServer, reject) => {
    server.once('error', reject);
    server.listen(port, HOST, () => resolveServer(server));
  });
}
