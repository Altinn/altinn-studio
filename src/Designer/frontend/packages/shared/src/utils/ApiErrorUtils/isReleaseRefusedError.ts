import type { ApiError } from 'app-shared/types/api/ApiError';
import type { HttpError } from 'app-shared/utils/networking';
import { isHttpError } from 'app-shared/utils/networking';
import { ApiErrorCodes } from 'app-shared/enums/ApiErrorCodes';

const releaseRefusedCodes: (string | undefined)[] = [
  ApiErrorCodes.AppSpecInvalid,
  ApiErrorCodes.AppStatusInvalid,
  ApiErrorCodes.AppStatusMissing,
  ApiErrorCodes.DockerfileMissing,
  ApiErrorCodes.RuntimeVersionUnclear,
];

/** Whether Studio refused to create a release for what is in the app's files, and listed why. */
export const isReleaseRefusedError = (error: unknown): error is HttpError<ApiError> =>
  isHttpError<ApiError>(error) && releaseRefusedCodes.includes(error.response?.data?.errorCode);
