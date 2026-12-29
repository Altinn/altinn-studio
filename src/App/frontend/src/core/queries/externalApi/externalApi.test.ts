import { QueryClient } from '@tanstack/react-query';
import { waitFor } from '@testing-library/react';

import { createExternalApiQueries } from 'src/core/queries/externalApi/externalApi.queries';
import { setupFakeApp } from 'src/test/renderWithProviders';

it('keeps snapshot identity stable until external API data or fetch state changes', () => {
  const client = new QueryClient({ defaultOptions: { queries: { gcTime: Infinity } } });
  const queries = createExternalApiQueries(client, setupFakeApp().queries);
  const key = ['fetchExternalApi', '123/instance', 'example'];
  const snapshot = () => queries.getSnapshot('123/instance', 'example');
  expect(snapshot()).toBeUndefined();

  client.setQueryData(key, { value: 'first' });
  const first = snapshot();
  expect(first).toBeDefined();
  expect(snapshot()).toBe(first);
  expect(first).not.toHaveProperty('fetchStatus');

  client.getQueryCache().find({ queryKey: key })!.setState({ fetchStatus: 'fetching' });
  const fetching = snapshot();
  expect(fetching).not.toBe(first);
  expect(snapshot()).toBe(fetching);

  client.setQueryData(key, { value: 'second' });
  expect(snapshot()).not.toBe(fetching);
  expect(queries.getCached('123/instance', ['example']).data.example).toEqual({ value: 'second' });

  client.removeQueries({ queryKey: key });
  expect(snapshot()).toBeUndefined();
});

it('does not ask an external API again after it has failed', async () => {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const fetchExternalApi = vi.fn().mockRejectedValue(new Error('The API is down'));
  const queries = createExternalApiQueries(client, { fetchExternalApi });
  queries.ensureLoaded('123/instance', ['example']);
  await waitFor(() => expect(queries.getCached('123/instance', ['example']).errors).toHaveProperty('example'));

  queries.ensureLoaded('123/instance', ['example']);

  expect(fetchExternalApi).toHaveBeenCalledTimes(1);
});
