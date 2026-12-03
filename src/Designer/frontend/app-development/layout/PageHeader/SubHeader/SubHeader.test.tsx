import { describe, expect, it, vi } from 'vitest';
import { act, screen, waitFor } from '@testing-library/react';
import { LeftContent, type LeftContentProps, SubHeader, type SubHeaderProps } from './SubHeader';
import { renderWithProviders } from '../../../test/mocks';
import { PreviewContext } from 'app-shared/contexts/PreviewContext';
import { pageHeaderContextMock, previewContextMock } from '../../../test/headerMocks';
import { PageHeaderContext } from '../../../contexts/PageHeaderContext';
import { textMock } from '@designer/testing/mocks/i18nMock';
import type { PageHeaderContextProps } from '../../../contexts/PageHeaderContext';
import { RepositoryType } from 'app-shared/types/global';
import userEvent from '@testing-library/user-event';
import { FeatureFlagsContextProvider } from '@designer/feature-flags';
import type { ServicesContextProps } from 'app-shared/contexts/ServicesContext';
import { createApiErrorMock } from 'app-shared/mocks/apiErrorMock';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { QueryKey } from 'app-shared/types/QueryKey';
import type { QueryClient } from '@tanstack/react-query';
import { app, org } from '@designer/testing/testids';
import type { AppValidationResult } from 'app-development/hooks/queries/useAppValidationQuery';

const mockNavigate = vi.fn();

vi.mock('react-router-dom', async () => ({
  ...(await vi.importActual('react-router-dom')),
  useNavigate: () => mockNavigate,
}));

const defaultProps: SubHeaderProps = {
  hasRepoError: false,
};

describe('SubHeader', () => {
  it('should render the GiteaHeader with left content if repository type is not DataModels', () => {
    renderSubHeader();

    expect(
      screen.getByRole('button', { name: textMock('sync_header.gitea_menu') }),
    ).toBeInTheDocument();
  });

  it('should render the left content if repository type is not DataModels', () => {
    renderSubHeader();

    expect(screen.getByRole('link', { name: textMock('top_menu.preview') })).toBeInTheDocument();
  });

  it('should render the left content with returnTo button if returnTo is set', () => {
    renderSubHeader({
      pageHeaderContextProps: {
        returnTo: 'ui-editor',
      },
    });
    expect(
      screen.getByRole('button', { name: textMock('header.returnTo.ui-editor') }),
    ).toBeInTheDocument();
  });

  it('should request validation only once when the request fails', async () => {
    const getAppValidation = vi.fn().mockRejectedValue(createApiErrorMock(500));
    renderSubHeader({ queries: { getAppValidation } });

    await waitFor(() => expect(screen.queryByTestId('loading-spinner')).not.toBeInTheDocument());
    await act(() => new Promise((resolve) => setTimeout(resolve, 100)));

    expect(getAppValidation).toHaveBeenCalledTimes(1);
    expect(
      screen.getByRole('button', { name: textMock('app_validation.failed_retry') }),
    ).toBeInTheDocument();
  });

  it('should not validate a data model repository', () => {
    const getAppValidation = vi.fn();
    renderSubHeader({ queries: { getAppValidation }, path: `/${org}/${org}-datamodels` });

    expect(getAppValidation).not.toHaveBeenCalled();
    expect(screen.queryByTestId('loading-spinner')).not.toBeInTheDocument();
  });

  it('should keep the validation dialog mounted while revalidating', async () => {
    const validationResult: AppValidationResult = {
      isValid: false,
      errors: { 'title.nb': ['required'] },
    };
    const queryClient = createQueryClientMock();
    queryClient.setQueryData([QueryKey.AppValidation, org, app], validationResult);
    let finishRevalidation: () => void = () => {};
    const getAppValidation = vi.fn(
      () =>
        new Promise<AppValidationResult>((resolve) => {
          finishRevalidation = () => resolve(validationResult);
        }),
    );
    renderSubHeader({ queries: { getAppValidation }, queryClient });
    const dialogHeading = screen.getByText(textMock('app_validation.heading'));

    act(() => {
      void queryClient.invalidateQueries({ queryKey: [QueryKey.AppValidation] });
    });
    await waitFor(() =>
      expect(screen.getByRole('button', { name: '1' })).toHaveAttribute('aria-busy', 'true'),
    );
    expect(dialogHeading).toBeInTheDocument();
    await act(async () => finishRevalidation());

    expect(screen.getByText(textMock('app_validation.heading'))).toBe(dialogHeading);
  });
});

describe('LeftContent', () => {
  it('should render the returnTo button if returnTo is set', () => {
    renderLeftContent({
      pageHeaderContextProps: {
        returnTo: 'ui-editor',
      },
    });

    expect(
      screen.getByRole('button', { name: textMock('header.returnTo.ui-editor') }),
    ).toBeInTheDocument();
  });

  it('should render the SubHeaderLeftContent if returnTo is not set', () => {
    renderLeftContent();

    expect(
      screen.getByRole('button', { name: textMock('sync_header.settings') }),
    ).toBeInTheDocument();
  });

  it('should return null if repository type is DataModels', () => {
    renderLeftContent({
      componentProps: {
        repositoryType: RepositoryType.DataModels,
      },
    });

    expect(
      screen.queryByRole('button', { name: textMock('sync_header.settings') }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: textMock('top_menu.preview') }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: textMock('header.returnTo.ui-editor') }),
    ).not.toBeInTheDocument();
  });

  it('should call the navigate function when the returnTo button is clicked', async () => {
    renderLeftContent({
      pageHeaderContextProps: {
        returnTo: 'ui-editor',
      },
    });

    const user = userEvent.setup();

    const returnToButton = screen.getByRole('button', {
      name: textMock('header.returnTo.ui-editor'),
    });
    expect(returnToButton).toBeInTheDocument();
    await user.click(returnToButton);
    expect(mockNavigate).toHaveBeenCalledTimes(1);
    expect(mockNavigate).toHaveBeenCalledWith('ui-editor');
  });
});

it('should render validation status button', () => {
  renderSubHeader();
  expect(screen.getByTestId('loading-spinner')).toBeInTheDocument();
});

type Props<T> = {
  componentProps?: Partial<T>;
  pageHeaderContextProps?: Partial<PageHeaderContextProps>;
  queries?: Partial<ServicesContextProps>;
  queryClient?: QueryClient;
  path?: string;
};

const renderSubHeader = ({
  componentProps,
  pageHeaderContextProps,
  queries,
  queryClient,
  path,
}: Partial<Props<SubHeaderProps>> = {}) => {
  return renderWithProviders(
    queries,
    queryClient,
    {},
    path,
  )(
    <FeatureFlagsContextProvider value={{ flags: [] }}>
      <PageHeaderContext.Provider value={{ ...pageHeaderContextMock, ...pageHeaderContextProps }}>
        <PreviewContext.Provider value={previewContextMock}>
          <SubHeader {...defaultProps} {...componentProps} />
        </PreviewContext.Provider>
      </PageHeaderContext.Provider>
    </FeatureFlagsContextProvider>,
  );
};

const renderLeftContent = ({
  componentProps,
  pageHeaderContextProps,
}: Partial<Props<LeftContentProps>> = {}) => {
  const props: LeftContentProps = {
    repositoryType: RepositoryType.App,
  };
  return renderWithProviders()(
    <FeatureFlagsContextProvider value={{ flags: [] }}>
      <PageHeaderContext.Provider value={{ ...pageHeaderContextMock, ...pageHeaderContextProps }}>
        <LeftContent {...props} {...componentProps} />
      </PageHeaderContext.Provider>
    </FeatureFlagsContextProvider>,
  );
};
