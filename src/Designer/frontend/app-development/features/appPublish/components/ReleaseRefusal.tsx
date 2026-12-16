import type { TFunction } from 'i18next';
import { useTranslation } from 'react-i18next';
import { StudioAlert, StudioHeading, StudioList } from '@designer/components';
import type { ApiError, ApiProblem } from 'app-shared/types/api/ApiError';
import type { HttpError } from 'app-shared/utils/networking';
import classes from './ReleaseRefusal.module.css';

export type ReleaseRefusalProps = {
  error: HttpError<ApiError>;
};

/** Why Studio refused to create a release: the error code's text, then each problem with where it is. */
export function ReleaseRefusal({ error }: ReleaseRefusalProps) {
  const { t } = useTranslation();
  const { errorCode, problems = [] } = error.response?.data ?? {};
  return (
    <StudioAlert data-color='danger'>
      <StudioHeading data-size='xs'>{t(`api_errors.${errorCode}`)}</StudioHeading>
      <StudioList.Root data-size='sm'>
        <StudioList.Unordered>
          {problems.map((problem, index) => {
            const line =
              problem.range &&
              t('app_create_release.problem_line', { line: problem.range.start.line });
            return (
              <StudioList.Item key={`${index}-${problem.kind}`}>
                {line}
                {line && problem.path && ', '}
                {problem.path && <code className={classes.path}>{problem.path}</code>}
                {(line || problem.path) && ': '}
                {problemText(problem, t)}
              </StudioList.Item>
            );
          })}
        </StudioList.Unordered>
      </StudioList.Root>
    </StudioAlert>
  );
}

// A list is joined for the text. A text can have a variant for an empty list, `{kind}_empty`, and one for each
// reason, `{kind}_{reason}`. Without a variant for the reason, the text of the kind is shown.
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
  const reason = problem.values?.reason;
  return t(`api_errors.problems.${problem.kind}`, {
    ...values,
    context: hasEmptyList ? 'empty' : typeof reason === 'string' ? reason : undefined,
    // React escapes the text, and paths and versions have characters that i18next would escape again.
    interpolation: { escapeValue: false },
  });
};
