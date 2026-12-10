import { screen } from '@testing-library/react';

import { NumberComponent } from 'src/layout/Number/NumberComponent';
import { renderGenericComponentTest } from 'src/test/renderWithProviders';
import type { RenderGenericComponentTestProps } from 'src/test/renderWithProviders';

describe('NumberComponent', () => {
  it('shows the value', async () => {
    await render({ component: { value: ['divide', 10, 4] } });

    expect(screen.getByText('The title')).toBeInTheDocument();
    expect(screen.getByText('2.5')).toBeInTheDocument();
  });

  it('shows the default text and the title when the value is the result of dividing by zero', async () => {
    await render({ component: { value: ['divide', 10, 0] } });

    expect(screen.getByText('The title')).toBeInTheDocument();
    expect(screen.getByText('Ikke et tall')).toBeInTheDocument();
    expect(screen.queryByText('NaN')).not.toBeInTheDocument();
  });

  it('shows the notANumber text when the value is the result of dividing by zero', async () => {
    await render({
      component: {
        value: ['divide', 10, 0],
        formatting: { number: { suffix: ' kr' } },
        textResourceBindings: { title: 'The title', notANumber: 'Cannot be calculated' },
      },
    });

    expect(screen.getByText('Cannot be calculated')).toBeInTheDocument();
    expect(screen.queryByText('Ikke et tall')).not.toBeInTheDocument();
  });

  it('shows the default text when the notANumber binding is null', async () => {
    await render({
      component: {
        value: ['divide', 10, 0],
        textResourceBindings: { title: 'The title', notANumber: null as unknown as undefined },
      },
    });

    expect(screen.getByText('Ikke et tall')).toBeInTheDocument();
  });

  it('renders nothing when there is no value', async () => {
    await render({
      component: { value: ['dataModel', 'missing'], textResourceBindings: { title: 'The title', notANumber: 'N/A' } },
    });

    expect(screen.queryByText('The title')).not.toBeInTheDocument();
    expect(screen.queryByText('N/A')).not.toBeInTheDocument();
  });
});

const render = async ({ component, genericProps }: Partial<RenderGenericComponentTestProps<'Number'>> = {}) => {
  await renderGenericComponentTest({
    type: 'Number',
    renderer: (props) => <NumberComponent {...props} />,
    component: {
      id: 'abc123',
      type: 'Number',
      value: 1,
      textResourceBindings: { title: 'The title' },
      ...component,
    },
    genericProps,
  });
};
