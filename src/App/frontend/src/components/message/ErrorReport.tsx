import { createContext, useContext } from 'react';
import type { KeyboardEvent, MouseEvent, PropsWithChildren, ReactNode } from 'react';

import { Flex, FullWidthWrapper, useIsMobile } from '@app/form-component';
import { ErrorSummary } from '@digdir/designsystemet-react';
import { isHttpError } from '@studio/http-client';

import classes from 'src/components/message/ErrorReport.module.css';
import { InstantiationClosedText } from 'src/features/instantiate/containers/InstantiationClosedError';
import { isInstantiationClosedError, useInstantiationClosedReason } from 'src/features/instantiate/instantiationClosed';
import {
  InstantiationValidation,
  isInstantiationValidationResult,
} from 'src/features/instantiate/InstantiationValidation';
import { Lang, LangReference } from 'src/features/language/Lang';
import { useSelectedParty } from 'src/features/party/PartiesProvider';
import { SubmitAgainMark } from 'src/features/validation/SubmitAgainMark';
import { ValidationDataModelLocation } from 'src/features/validation/ValidationDataModelLocation';
import { useNavigateToComponent } from 'src/hooks/useNavigatePage';
import { HttpStatusCodes } from 'src/utils/network/networking';
import { useGetUniqueKeyFromObject } from 'src/utils/useGetKeyFromObject';
import type { InstantiationClosedReason } from 'src/features/instantiate/instantiationClosed';
import type { AnyValidation, BaseValidation, NodeRefValidation } from 'src/features/validation';

export interface IErrorReportProps extends PropsWithChildren {
  show: boolean;
  errors: ReactNode | undefined;
  heading?: ReactNode;
  note?: ReactNode;
}

const ArrowForwardSvg = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" width="16px" style="position: relative; top: 2px">
<path d="M12 4l-1.41 1.41L16.17 11H4v2h12.17l-5.58 5.59L12 20l8-8z"></path>
</svg>`;
const listStyleImg = `url("data:image/svg+xml,${encodeURIComponent(ArrowForwardSvg)}")`;

// It is possible to render multiple error reports inside each other. If that happens, we should detect it and only
// render the outermost one. This may be a case in stateless apps, where you can have both validation errors and
// instantiation errors at the same time.
const ErrorReportContext = createContext(false);

export const ErrorReport = ({ children, errors, heading, note, show }: IErrorReportProps) => {
  const hasErrorReport = useContext(ErrorReportContext);
  const isMobile = useIsMobile();

  if (errors === undefined || hasErrorReport || !show) {
    return children;
  }

  return (
    <ErrorReportContext.Provider value={true}>
      <FullWidthWrapper isOnBottom={true}>
        <ErrorSummary
          tabIndex={-1}
          data-testid='ErrorReport'
          className={classes.errorSummary}
          data-size={isMobile ? 'md' : 'lg'}
        >
          <Flex
            container
            item
            spacing={6}
            alignItems='flex-start'
          >
            <Flex
              item
              size={{ xs: 12 }}
            >
              <ErrorSummary.Heading>{heading ?? <Lang id='form_filler.error_report_header' />}</ErrorSummary.Heading>
              <ErrorSummary.List className={classes.errorList}>{errors}</ErrorSummary.List>
              {note && <p className={classes.note}>{note}</p>}
            </Flex>
            {children}
          </Flex>
        </ErrorSummary>
      </FullWidthWrapper>
    </ErrorReportContext.Provider>
  );
};

function ErrorReportListItem({ children }: PropsWithChildren) {
  return <ErrorSummary.Item style={{ listStyleImage: listStyleImg }}>{children}</ErrorSummary.Item>;
}

interface ErrorReportListProps {
  formErrors: NodeRefValidation<AnyValidation<'error'>>[];
  taskErrors: BaseValidation<'error'>[];
  // Not needed when a note in the error report says the same for all errors
  markSubmitAgain: boolean;
}

export function ErrorReportList({ formErrors, taskErrors, markSubmitAgain }: ErrorReportListProps) {
  const getUniqueKeyFromObject = useGetUniqueKeyFromObject();

  return (
    <>
      {taskErrors.map((error) => (
        <ErrorReportListItem key={getUniqueKeyFromObject(error)}>
          <LangReference reference={error.message} />
          {markSubmitAgain && <SubmitAgainMark validation={error} />}
        </ErrorReportListItem>
      ))}
      {formErrors.map((error) => (
        <ErrorWithLink
          key={getUniqueKeyFromObject(error)}
          error={error}
          markSubmitAgain={markSubmitAgain}
        />
      ))}
    </>
  );
}

export function ErrorListForClosedInstantiation({ reason }: { reason: InstantiationClosedReason }) {
  return (
    <ErrorReportListItem>
      <InstantiationClosedText reason={reason} />
    </ErrorReportListItem>
  );
}

/**
 * @see src/routes/instance-selection/instance-selection.loader.ts Contains somewhat similar error
 * handling logic in the route loader.
 */
export function ErrorListFromInstantiation({ error }: { error: unknown }) {
  const selectedParty = useSelectedParty();
  const closedReason = useInstantiationClosedReason();

  if (isInstantiationClosedError(error)) {
    return <ErrorListForClosedInstantiation reason={closedReason ?? { reason: 'closed' }} />;
  }

  if (isHttpError(error) && error.response?.status === HttpStatusCodes.Forbidden) {
    if (isInstantiationValidationResult(error.response.data)) {
      return (
        <ErrorReportListItem>
          <InstantiationValidation validationResult={error.response.data} />
        </ErrorReportListItem>
      );
    }

    return (
      <ErrorReportListItem>
        <span>
          <Lang
            id='instantiate.authorization_error_rights'
            params={[selectedParty?.name]}
          />{' '}
          (
          <ErrorSummary.Link href='/party-selection/'>
            <Lang id='party_selection.change_party' />
          </ErrorSummary.Link>
          ).
        </span>
      </ErrorReportListItem>
    );
  }

  return (
    <ErrorReportListItem>
      <Lang id='instantiate.unknown_error_text' />
    </ErrorReportListItem>
  );
}

function ErrorWithLink({ error, markSubmitAgain }: { error: NodeRefValidation; markSubmitAgain: boolean }) {
  const navigateToComponent = useNavigateToComponent();

  function handleErrorClick(ev: KeyboardEvent | MouseEvent) {
    if (ev.type === 'keydown' && (ev as KeyboardEvent).key !== 'Enter') {
      return;
    }
    ev.preventDefault();

    navigateToComponent(error.nodeId, error.baseComponentId, { error });
  }

  return (
    <ErrorReportListItem>
      <button
        className={classes.buttonAsInvisibleLink}
        onClick={handleErrorClick}
        onKeyDown={handleErrorClick}
        data-target-node={error.nodeId}
      >
        <ValidationDataModelLocation validation={error}>
          <LangReference reference={error.message} />
          {markSubmitAgain && <SubmitAgainMark validation={error} />}
        </ValidationDataModelLocation>
      </button>
    </ErrorReportListItem>
  );
}
