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
  range?: ApiTextRange | null;
  values?: Record<string, string | number | string[]>;
}

/** A part of a file's text, from `start` up to `end`, which is the place after its last character. */
export interface ApiTextRange {
  start: ApiTextPosition;
  end: ApiTextPosition;
}

/** A place in a file's text. Lines and columns count from 1. */
export interface ApiTextPosition {
  line: number;
  column: number;
}
