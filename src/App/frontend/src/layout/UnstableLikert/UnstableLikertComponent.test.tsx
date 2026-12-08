import { screen } from '@testing-library/react';
import { userEvent } from '@testing-library/user-event';

import { getFormBootstrapMock } from 'src/__mocks__/getFormBootstrapMock';
import { defaultDataTypeMock } from 'src/__mocks__/getUiConfigMock';
import { UnstableLikertComponent } from 'src/layout/UnstableLikert/UnstableLikertComponent';
import { renderGenericComponentTest } from 'src/test/renderWithProviders';
import type { CompExternal } from 'src/layout/layout';

const likert = {
  id: 'my-test-component-id',
  type: 'UnstableLikert',
  category: 'tilfredshet',
  dataModelBindings: { group: { field: 'likert', dataType: defaultDataTypeMock } },
  options: [
    { value: '1', label: 'Enig' },
    { value: 'dontKnow', label: 'Vet ikke' },
  ],
  children: ['q1', 'q2'],
} as CompExternal<'UnstableLikert'>;

const questions = [
  { id: 'q1', type: 'UnstableLikertItem', key: 'lett', textResourceBindings: { title: 'Lett å forstå' } },
  { id: 'q2', type: 'UnstableLikertItem', key: 'svar', textResourceBindings: { title: 'Fikk svar' } },
] as CompExternal[];

async function render(initialData: object = {}) {
  return renderGenericComponentTest({
    type: 'UnstableLikert',
    renderer: (props) => <UnstableLikertComponent {...props} />,
    component: likert,
    queries: {
      fetchFormBootstrapForInstance: async () =>
        getFormBootstrapMock((bootstrap) => {
          bootstrap.layouts = { FormLayout: { data: { layout: [likert, ...questions] } } };
          bootstrap.dataModels[defaultDataTypeMock].initialData = initialData;
        }),
    },
  });
}

describe('UnstableLikertComponent', () => {
  it('adds the table to the list, found by its category, with the question key and the question and answer as text', async () => {
    const { formDataMethods } = await render();
    await userEvent.click(screen.getAllByRole('radio')[0]);
    expect(formDataMethods.appendToList).toHaveBeenCalledWith({
      reference: { field: 'likert', dataType: defaultDataTypeMock },
      newValue: {
        altinnRowId: expect.any(String),
        category: 'tilfredshet',
        language: 'nb',
        questions: [
          { altinnRowId: expect.any(String), id: 'lett', text: 'Lett å forstå', answer: '1', answerText: 'Enig' },
        ],
      },
    });
  });

  it('changes an answer in the table it already has in the list', async () => {
    const { formDataMethods } = await render({
      likert: [
        { category: 'annen', questions: [] },
        { category: 'tilfredshet', questions: [{ id: 'lett', answer: '1' }] },
      ],
    });
    expect(screen.getAllByRole('radio')[0]).toBeChecked();
    await userEvent.click(screen.getAllByRole('radio')[1]);
    expect(formDataMethods.setMultiLeafValues).toHaveBeenCalledWith(
      expect.objectContaining({
        changes: expect.arrayContaining([
          {
            reference: { field: 'likert[1].questions[0].answer', dataType: defaultDataTypeMock },
            newValue: 'dontKnow',
          },
        ]),
      }),
    );
  });
});
