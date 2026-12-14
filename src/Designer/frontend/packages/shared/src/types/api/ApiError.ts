export interface ApiError {
  detail?: string;
  instance?: string;
  status?: number;
  title?: string;
  type?: string;
  errorCode?: string;
  customErrorMessages?: string[];
  problems?: ApiProblem[];
}

/**
 * One reason the request was refused. The frontend has a text for each kind, `api_errors.problems.{kind}`, and fills
 * in the values.
 */
export interface ApiProblem {
  kind: string;
  path?: string | null;
  values?: Record<string, string | number | string[]>;
}
