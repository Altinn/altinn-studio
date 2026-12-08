import type { ApiError, ApiProblem } from 'app-shared/types/api/ApiError';
import { HttpError } from 'app-shared/utils/networking';
import { failedRequestMock } from './httpErrorMock';

export const createApiErrorMock = (
  status?: number,
  errorCode?: string,
  customErrorMessages?: string[],
  problems?: ApiProblem[],
): HttpError<ApiError> =>
  new HttpError<ApiError>(failedRequestMock, {
    status,
    data: { errorCode, customErrorMessages, problems },
    headers: new Headers(),
  });
