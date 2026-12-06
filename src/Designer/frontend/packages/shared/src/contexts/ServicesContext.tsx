import type { ReactNode } from 'react';
import { createContext, useContext, useState } from 'react';
import type { MutationMeta, QueryClientConfig, QueryMeta } from '@tanstack/react-query';
import { MutationCache, QueryCache, QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type * as queries from '../api/queries';
import type * as mutations from '../api/mutations';
import { ReactQueryDevtools } from '@tanstack/react-query-devtools';
import type { ToastOptions } from 'react-toastify';
import { ToastContainer, Slide, toast } from 'react-toastify';
import type { HttpError } from 'app-shared/utils/networking';
import { isHttpError, isRequestCancelled } from 'app-shared/utils/networking';
import type { i18n, TFunction } from 'i18next';
import { Trans, useTranslation } from 'react-i18next';
import type { ApiError, ApiProblem } from 'app-shared/types/api/ApiError';

import 'app-shared/styles/toast.css';
import { userLogoutAfterPath } from 'app-shared/api/paths';
import { ServerCodes } from 'app-shared/enums/ServerCodes';
import { ApiErrorCodes } from 'app-shared/enums/ApiErrorCodes';
import { StudioLink } from '@designer/components';

export type ServicesContextProps = typeof queries & typeof mutations;
export type ServicesContextProviderProps = ServicesContextProps & {
  children?: ReactNode;
  client?: QueryClient; // TODO : #10913 should probably be removed to force the use of QueryCache and MutationCache
  clientConfig?: QueryClientConfig;
};

const ServicesContext = createContext<ServicesContextProps>(undefined);

const handleError = (
  error: HttpError<ApiError>,
  t: TFunction,
  i18n: i18n,
  meta: QueryMeta | MutationMeta,
): void => {
  if (isRequestCancelled(error)) {
    return;
  }

  if (!isHttpError(error)) {
    console.error(error);
  }

  const renderToast = (
    key: string,
    detail?: string,
    problems: ApiProblem[] = [],
    options: ToastOptions = {},
  ) => {
    const errorMessageKey = `api_errors.${key}`;
    if (i18n.exists(errorMessageKey)) {
      // One element, since the toast lays its children out in a row.
      const message = (
        <div>
          {t(errorMessageKey)}{' '}
          {detail && (
            <>
              <br />
              {`${t('app_error.details')}: ${detail}`}
            </>
          )}
          {problems.length > 0 && (
            <ul>
              {problems.map((problem, index) => (
                <li key={`${index}-${problem.kind}`}>
                  {problem.path && (
                    <>
                      <code>{problem.path}</code>:{' '}
                    </>
                  )}
                  {problemText(problem, t)}
                </li>
              ))}
            </ul>
          )}
        </div>
      );
      toast.error(message, {
        toastId: errorMessageKey,
        ...options,
      });
    } else {
      renderDefaultToast();
    }
  };

  const errorCode = error?.response?.data?.errorCode;
  const detail = error?.response?.data?.detail;
  const problems = error?.response?.data?.problems ?? [];
  const isSessionExpiredError =
    error?.response?.status === ServerCodes.Unauthorized &&
    errorCode === ApiErrorCodes.SessionExpired;

  if (isSessionExpiredError) {
    window.location.assign(userLogoutAfterPath());
    return;
  }

  if (
    meta?.hideDefaultError === true ||
    (meta?.hideDefaultError instanceof Function && meta?.hideDefaultError?.(error))
  )
    return;

  if (errorCode) {
    return renderToast(errorCode, detail, problems);
  }

  renderDefaultToast();
};

// A list is joined for the text, and a text can have a variant for an empty list, `{kind}_empty`.
const problemText = (problem: ApiProblem, t: TFunction): string => {
  const values: Record<string, string | number> = {};
  let hasEmptyList = false;
  for (const [name, value] of Object.entries(problem.values ?? {})) {
    if (Array.isArray(value)) {
      hasEmptyList ||= value.length === 0;
      values[name] = value.join(', ');
    } else {
      values[name] = value;
    }
  }
  return t(`api_errors.problems.${problem.kind}`, {
    ...values,
    context: hasEmptyList ? 'empty' : undefined,
    // React escapes the text, and paths and versions have characters that i18next would escape again.
    interpolation: { escapeValue: false },
  });
};

const renderDefaultToast = () => {
  toast.error(
    () => (
      <div>
        <Trans
          i18nKey={'general.error_message'}
          components={{
            a: <StudioLink href='/info/contact'> </StudioLink>,
          }}
        />
      </div>
    ),
    { toastId: 'default' },
  );
};

export const ServicesContextProvider = ({
  children,
  client,
  clientConfig,
  ...queries
}: ServicesContextProviderProps) => {
  const { t, i18n } = useTranslation();

  const [queryClient] = useState(
    () =>
      client ||
      new QueryClient({
        ...clientConfig,
        queryCache: new QueryCache({
          onError: (error: HttpError<ApiError>, query) =>
            handleError(error, t, i18n, query.options?.meta),
        }),
        mutationCache: new MutationCache({
          onError: (error: HttpError<ApiError>, variables, context, mutation) =>
            handleError(error, t, i18n, mutation.options?.meta),
        }),
      }),
  );

  return (
    <>
      <ToastContainer position='top-center' theme='colored' transition={Slide} draggable={false} />
      <QueryClientProvider client={queryClient}>
        <ServicesContext.Provider value={{ ...queries }}>{children}</ServicesContext.Provider>
        <ReactQueryDevtools initialIsOpen={false} />
      </QueryClientProvider>
    </>
  );
};

export const useServicesContext = function (): ServicesContextProps {
  const context = useContext(ServicesContext);
  if (context === undefined) {
    throw new Error('useServicesContext must be used within a ServicesContextProvider.');
  }
  return context;
};
