import { expect, it } from 'vitest';
import { screen } from '@testing-library/react';
import { NoEnvironmentsAlert } from './NoEnvironmentsAlert';
import { APP_DEVELOPMENT_BASENAME } from 'app-shared/constants';
import { renderWithProviders } from '../../../../../test/testUtils';
import { textMock } from '@designer/testing/mocks/i18nMock';
import { app, org } from '@designer/testing/testids';

it('should render no environments information', () => {
  renderWithProviders(<NoEnvironmentsAlert />, {
    startUrl: `${APP_DEVELOPMENT_BASENAME}/${org}/${app}`,
  });
  expect(
    screen.getByRole('heading', { name: textMock('app_deployment.no_env_title'), level: 2 }),
  ).toBeInTheDocument();

  expect(screen.getByText(textMock('app_deployment.no_env_1')));
  expect(screen.getByText(textMock('app_deployment.no_env_2')));
});
