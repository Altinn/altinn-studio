import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { ReactNode } from 'react';
import { renderHook, screen, waitFor } from '@testing-library/react';
import type { ServicesContextProps } from './ServicesContext';
import { ServicesContextProvider, useServicesContext } from './ServicesContext';
import { queriesMock } from 'app-shared/mocks/queriesMock';
import { useQuery } from '@tanstack/react-query';
import { textMock } from '@designer/testing/mocks/i18nMock';
import { createApiErrorMock } from 'app-shared/mocks/apiErrorMock';
import { ApiErrorCodes } from 'app-shared/enums/ApiErrorCodes';
import type { KeyValuePairs } from 'app-shared/types/KeyValuePairs';
import { userLogoutAfterPath } from 'app-shared/api/paths';

const unknownErrorCode = 'unknownErrorCode';
// Mocks:
vi.mock('react-i18next', () => ({
  useTranslation: () => ({
    t: (key: string, variables?: KeyValuePairs<string>) => textMock(key, variables),
    i18n: {
      exists: (key: string) =>
        key !== `api_errors.${unknownErrorCode}` ? textMock(key) : undefined,
    },
  }),
  Trans: ({ i18nKey }: { i18nKey: any }) => textMock(i18nKey),
}));

vi.useFakeTimers();

const wrapper = ({
  children,
  queries = {},
}: {
  children: ReactNode;
  queries?: Partial<ServicesContextProps>;
}) => {
  const allQueries: ServicesContextProps = {
    ...queriesMock,
    ...queries,
  };
  return <ServicesContextProvider {...allQueries}>{children}</ServicesContextProvider>;
};

describe('ServicesContext', () => {
  const originalLocation = window.location;

  beforeEach(() => {
    Object.defineProperty(window, 'location', {
      configurable: true,
      value: { ...originalLocation, assign: vi.fn() },
    });
  });

  afterEach(() => {
    Object.defineProperty(window, 'location', {
      configurable: true,
      value: originalLocation,
    });
  });

  it('logs errors that are not HTTP errors to the console', async () => {
    const mockConsoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    renderHook(
      () =>
        useQuery({
          queryKey: ['fetchData'],
          queryFn: () => Promise.reject(),
          retry: false,
        }),
      {
        wrapper: ({ children }) => {
          return wrapper({ children });
        },
      },
    );

    await waitFor(() => expect(mockConsoleError).toHaveBeenCalled());
    mockConsoleError.mockRestore();
  });

  it('redirects to the logout page when the api returns 401 with SessionExpired error code', async () => {
    renderHook(
      () =>
        useQuery({
          queryKey: ['fetchData'],
          queryFn: () => Promise.reject(createApiErrorMock(401, ApiErrorCodes.SessionExpired)),
          retry: false,
        }),
      {
        wrapper: ({ children }) => {
          return wrapper({ children });
        },
      },
    );

    await waitFor(() => {
      expect(window.location.assign).toHaveBeenCalledWith(userLogoutAfterPath());
    });
  });

  it('does not display an error toast when the session is expired', async () => {
    renderHook(
      () =>
        useQuery({
          queryKey: ['fetchData'],
          queryFn: () => Promise.reject(createApiErrorMock(401, ApiErrorCodes.SessionExpired)),
          retry: false,
        }),
      {
        wrapper: ({ children }) => {
          return wrapper({ children });
        },
      },
    );

    await waitFor(() => expect(window.location.assign).toHaveBeenCalled());
    expect(screen.queryByText(textMock('api_errors.SessionExpired'))).not.toBeInTheDocument();
  });

  it('does not redirect when the api returns a plain 401 with no error code', async () => {
    const { result } = renderHook(
      () =>
        useQuery({
          queryKey: ['fetchData'],
          queryFn: () => Promise.reject(createApiErrorMock(401)),
          retry: false,
        }),
      {
        wrapper: ({ children }) => {
          return wrapper({ children });
        },
      },
    );

    await waitFor(() => expect(result.current.isError).toBe(true));
    expect(window.location.assign).not.toHaveBeenCalled();
  });

  it('Displays a toast message for "GT_01" error code', async () => {
    const errorCode = 'GT_01';
    const { result } = renderHook(
      () =>
        useQuery({
          queryKey: ['fetchData'],
          queryFn: () => Promise.reject(createApiErrorMock(409, errorCode)),
          retry: false,
        }),
      { wrapper },
    );

    await waitFor(() => expect(result.current.isError).toBe(true));
    const errorMessage = await screen.findByText(textMock('api_errors.GT_01'));
    expect(errorMessage).toBeInTheDocument();
  });

  it('lists each problem the API returns, by its text with its values', async () => {
    const problems = [
      {
        kind: 'MinAboveMax',
        path: '/spec/scaling/horizontal/autoscaling',
        values: { min: 5, max: 3 },
      },
      {
        kind: 'NotOneOf',
        path: '/spec/scaling/horizontal',
        values: { choices: ['fixed', 'autoscaling', 'single'] },
      },
    ];
    const { result } = renderHook(
      () =>
        useQuery({
          queryKey: ['fetchData'],
          queryFn: () =>
            Promise.reject(createApiErrorMock(400, 'AppSpecInvalid', undefined, problems)),
          retry: false,
        }),
      { wrapper },
    );

    await waitFor(() => expect(result.current.isError).toBe(true));
    expect(await screen.findByText(textMock('api_errors.AppSpecInvalid'))).toBeInTheDocument();
    expect(screen.getByText('/spec/scaling/horizontal/autoscaling')).toBeInTheDocument();
    expect(
      screen.getByText(
        String(
          textMock('api_errors.problems.MinAboveMax', {
            min: 5,
            max: 3,
            interpolation: { escapeValue: false },
          } as never),
        ),
        { exact: false },
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        String(
          textMock('api_errors.problems.NotOneOf', {
            choices: 'fixed, autoscaling, single',
            interpolation: { escapeValue: false },
          } as never),
        ),
        { exact: false },
      ),
    ).toBeInTheDocument();
  });

  it('asks for the empty-list variant of a text when a list is empty', async () => {
    const problem = {
      kind: 'UnknownField',
      path: '/spec/scaling/horizontal/single/replicas',
      values: { name: 'replicas', known: [] },
    };
    const { result } = renderHook(
      () =>
        useQuery({
          queryKey: ['fetchData'],
          queryFn: () =>
            Promise.reject(createApiErrorMock(400, 'AppSpecInvalid', undefined, [problem])),
          retry: false,
        }),
      { wrapper },
    );

    await waitFor(() => expect(result.current.isError).toBe(true));
    expect(
      await screen.findByText(
        String(
          textMock('api_errors.problems.UnknownField', {
            name: 'replicas',
            known: '',
            context: 'empty',
            interpolation: { escapeValue: false },
          } as never),
        ),
        { exact: false },
      ),
    ).toBeInTheDocument();
  });

  it('displays a specific error message if API returns error code DM_01', async () => {
    const { result } = renderHook(
      () =>
        useQuery({
          queryKey: ['fetchData'],
          queryFn: () => Promise.reject(createApiErrorMock(422, 'DM_01')),
          retry: false,
        }),
      { wrapper },
    );

    await waitFor(() => expect(result.current.isError).toBe(true));
    const errorMessage = await screen.findByText(textMock('api_errors.DM_01'));
    expect(errorMessage).toBeInTheDocument();
  });

  it('displays a specific error message if API returns error code DM_03', async () => {
    const { result } = renderHook(
      () =>
        useQuery({
          queryKey: ['fetchData'],
          queryFn: () => Promise.reject(createApiErrorMock(422, 'DM_03')),
          retry: false,
        }),
      { wrapper },
    );

    await waitFor(() => expect(result.current.isError).toBe(true));
    const errorMessage = await screen.findByText(textMock('api_errors.DM_03'));
    expect(errorMessage).toBeInTheDocument();
  });

  it('displays a specific error message if API returns error code DM_05', async () => {
    const { result } = renderHook(
      () =>
        useQuery({
          queryKey: ['fetchData'],
          queryFn: () => Promise.reject(createApiErrorMock(400, 'DM_05')),
          retry: false,
        }),
      { wrapper },
    );

    await waitFor(() => expect(result.current.isError).toBe(true));
    const errorMessage = await screen.findByText(textMock('api_errors.DM_05'));
    expect(errorMessage).toBeInTheDocument();
  });

  it('displays a default error message if API returns an error code but the error message does not exist', async () => {
    const { result } = renderHook(
      () =>
        useQuery({
          queryKey: ['fetchData'],
          queryFn: () => Promise.reject(createApiErrorMock(500, unknownErrorCode)),
          retry: false,
        }),
      { wrapper },
    );

    await waitFor(() => expect(result.current.isError).toBe(true));
    const errorMessage = await screen.findByText((content) =>
      content.includes(textMock('general.error_message')),
    );
    expect(errorMessage).toBeInTheDocument();
  });

  it('displays a default error message if an API call fails', async () => {
    const { result } = renderHook(
      () =>
        useQuery({
          queryKey: ['fetchData'],
          queryFn: () => Promise.reject(createApiErrorMock()),
          retry: false,
        }),
      { wrapper },
    );

    await waitFor(() => expect(result.current.isError).toBe(true));
    const errorMessage = await screen.findByText(textMock('general.error_message'));
    expect(errorMessage).toBeInTheDocument();
  });

  it('Throws an error if used outside a ServiceContextProvider', () => {
    const renderHookFn = () => renderHook(() => useServicesContext());
    vi.spyOn(console, 'error').mockImplementation(() => undefined);
    expect(renderHookFn).toThrow(
      'useServicesContext must be used within a ServicesContextProvider.',
    );
  });

  it('does not display error toast when request is cancelled', async () => {
    const cancelledError = new DOMException('Request cancelled', 'AbortError');

    const { result } = renderHook(
      () =>
        useQuery({
          queryKey: ['fetchCancelled'],
          queryFn: () => Promise.reject(cancelledError),
          retry: false,
        }),
      { wrapper },
    );

    await waitFor(() => expect(result.current.isError).toBe(true));

    const toastElements = screen.queryAllByRole('alert');
    expect(toastElements).toHaveLength(0);
  });
});
