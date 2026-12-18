import type { ReactElement } from 'react';

import { screen } from '@testing-library/react';

import {
  renderWithTranslations,
  type RenderWithTranslationsOptions,
} from '../../../test/renderWithTranslations';
import { RequiredIndicator } from './RequiredIndicator';
import { RequiredIndicatorStyleProvider } from './RequiredIndicatorStyle';

describe('RequiredIndicator', () => {
  it('renders the required marker as a tag when required', () => {
    renderWithTranslations(<RequiredIndicator required />);

    const tag = screen.getByText('Required');
    expect(tag).toHaveClass('ds-tag');
    expect(tag).toHaveAttribute('data-color', 'warning');
  });

  it('uses the Norwegian wording recommended by Designsystemet', () => {
    renderWithTranslations(<RequiredIndicator required />, { language: 'nb' });

    expect(screen.getByText('Må fylles ut')).toBeInTheDocument();
  });

  it('renders nothing when not required', () => {
    const { container } = renderWithTranslations(<RequiredIndicator required={false} />);

    expect(container).toBeEmptyDOMElement();
  });

  it('renders nothing when read-only', () => {
    const { container } = renderWithTranslations(<RequiredIndicator required readOnly />);

    expect(container).toBeEmptyDOMElement();
  });

  describe('with the asterisk style', () => {
    const renderAsterisk = (ui: ReactElement, options?: RenderWithTranslationsOptions) =>
      renderWithTranslations(
        <RequiredIndicatorStyleProvider value='asterisk'>{ui}</RequiredIndicatorStyleProvider>,
        options,
      );

    it('shows an asterisk that screen readers skip, and reads the tag text instead', () => {
      renderAsterisk(<RequiredIndicator required />, { language: 'nb' });

      expect(screen.getByText('*')).toHaveAttribute('aria-hidden', 'true');
      expect(screen.getByText('Må fylles ut')).toHaveClass('sr-only');
    });
  });
});
