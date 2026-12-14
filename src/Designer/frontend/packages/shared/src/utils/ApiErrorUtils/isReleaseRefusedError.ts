import type { ApiError } from 'app-shared/types/api/ApiError';
import type { HttpError } from 'app-shared/utils/networking';
import { isHttpError } from 'app-shared/utils/networking';
import { ApiErrorCodes } from 'app-shared/enums/ApiErrorCodes';

/** Whether Studio refused to create a release for what is in the app's files, and listed why. */
export const isReleaseRefusedError = (error: unknown): error is HttpError<ApiError> =>
  isHttpError<ApiError>(error) &&
  (error.response?.data?.errorCode === ApiErrorCodes.AppSpecInvalid ||
    error.response?.data?.errorCode === ApiErrorCodes.RuntimeVersionUnclear);
