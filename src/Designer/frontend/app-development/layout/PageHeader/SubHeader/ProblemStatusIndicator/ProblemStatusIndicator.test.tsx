import { describe, expect, it, vi } from 'vitest';
import { screen } from '@testing-library/react';
import { ProblemStatusIndicator, type ProblemStatusIndicatorProps } from './ProblemStatusIndicator';
import { renderWithProviders } from '../../../../test/mocks';
import { textMock } from '@designer/testing/mocks/i18nMock';
import userEvent from '@testing-library/user-event';

describe('ProblemStatusIndicator', () => {
  it('should show loading spinner when validation is pending', () => {
    renderProblemStatusIndicator({ isValidating: true });
    expect(screen.getByTestId('loading-spinner')).toBeInTheDocument();
  });

  it('should show a retry button when validation failed before it had a result', async () => {
    const onRevalidate = vi.fn();
    renderProblemStatusIndicator({ onRevalidate, validationFailed: true });
    const retryButton = screen.getByRole('button', { name: textMock('app_validation.failed') });
    expect(screen.queryByText(textMock('app_validation.heading'))).not.toBeInTheDocument();

    await userEvent.setup().click(retryButton);

    expect(onRevalidate).toHaveBeenCalledTimes(1);
  });

  it('should show nothing when validation has neither a result nor a request or a failure', () => {
    renderProblemStatusIndicator();
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
  });

  it('should keep the result and tell that revalidation failed', () => {
    renderProblemStatusIndicator({
      validationResult: { errors: { 'title.nb': ['error1'] }, isValid: false },
      validationFailed: true,
    });
    expect(screen.getByRole('button', { name: '1' })).toHaveAttribute(
      'title',
      textMock('app_validation.revalidation_failed'),
    );
    expect(screen.getByText(textMock('app_validation.revalidation_failed'))).toBeInTheDocument();
  });

  it('should keep the checkmark and tell that revalidation failed', () => {
    renderProblemStatusIndicator({
      validationResult: { errors: undefined, isValid: true },
      validationFailed: true,
    });
    expect(screen.getByTestId('checkmark-icon')).toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: textMock('app_validation.revalidation_failed') }),
    ).toBeInTheDocument();
  });

  it('should show checkmark icon when there are no validation errors', () => {
    renderProblemStatusIndicator({ validationResult: { errors: undefined, isValid: true } });
    expect(screen.getByTestId('checkmark-icon')).toBeInTheDocument();
  });

  it('should show warning icon when there are non-critical validation errors', () => {
    const validationResult = {
      errors: {
        'title.en': ['warning1'],
      },
      isValid: false,
    };
    renderProblemStatusIndicator({ validationResult });
    expect(screen.getByTestId('warning-icon')).toBeInTheDocument();
  });

  it('should show error icon when there are critical validation errors', () => {
    const validationResult = {
      errors: {
        'title.nb': ['error1'],
      },
      isValid: false,
    };
    renderProblemStatusIndicator({ validationResult });
    expect(screen.getByTestId('error-icon')).toBeInTheDocument();
  });

  it('should show error icon when there are unknown validation errors', () => {
    const validationResult = {
      errors: { unknown_error_key: ['error2'] },
      isValid: false,
    };
    renderProblemStatusIndicator({ validationResult });
    expect(screen.getByTestId('error-icon')).toBeInTheDocument();
  });

  it('should keep the validation dialog while revalidating', () => {
    const validationResult = {
      errors: { 'title.nb': ['error1'] },
      isValid: false,
    };
    renderProblemStatusIndicator({ validationResult, isValidating: true });
    expect(screen.queryByTestId('loading-spinner')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: '1' })).toHaveAttribute('aria-busy', 'true');
    expect(screen.getByText(textMock('app_validation.heading'))).toBeInTheDocument();
  });

  it('should show loading on the checkmark button while revalidating', () => {
    renderProblemStatusIndicator({
      validationResult: { errors: undefined, isValid: true },
      isValidating: true,
    });
    expect(screen.queryByTestId('loading-spinner')).not.toBeInTheDocument();
    expect(screen.getByRole('button')).toHaveAttribute('aria-busy', 'true');
  });
});

const renderProblemStatusIndicator = (props: Partial<ProblemStatusIndicatorProps> = {}) => {
  const defaultProps: ProblemStatusIndicatorProps = {
    validationResult: undefined,
    validationUpdatedAt: 0,
    onRevalidate: vi.fn(),
    isValidating: false,
    validationFailed: false,
  };

  return renderWithProviders()(<ProblemStatusIndicator {...defaultProps} {...props} />);
};
