import { useRequiredIndicatorStyle } from '@app/form-component';
import { screen } from '@testing-library/react';

import { TaskOverrides } from 'src/core/contexts/TaskOverrides';
import { AppRequiredIndicatorStyleProvider } from 'src/features/form/layoutSettings/AppRequiredIndicatorStyleProvider';
import { renderWithoutInstanceAndLayout } from 'src/test/renderWithProviders';

function Probe() {
  return <span>{useRequiredIndicatorStyle()}</span>;
}

describe('AppRequiredIndicatorStyleProvider', () => {
  it.each`
    appStyle      | taskStyle     | expected
    ${undefined}  | ${undefined}  | ${'tag'}
    ${'asterisk'} | ${undefined}  | ${'asterisk'}
    ${undefined}  | ${'asterisk'} | ${'asterisk'}
    ${'asterisk'} | ${'tag'}      | ${'tag'}
  `(
    'is $expected when the app sets $appStyle and the task sets $taskStyle',
    async ({ appStyle, taskStyle, expected }) => {
      const { ui } = window.altinnAppGlobalData;
      if (appStyle === undefined) {
        delete ui.settings!.requiredIndicatorStyle;
      } else {
        ui.settings!.requiredIndicatorStyle = appStyle;
      }
      ui.folders.Task_1.pages.requiredIndicatorStyle = taskStyle;

      await renderWithoutInstanceAndLayout({
        renderer: () => (
          <TaskOverrides uiFolder='Task_1'>
            <AppRequiredIndicatorStyleProvider>
              <Probe />
            </AppRequiredIndicatorStyleProvider>
          </TaskOverrides>
        ),
      });

      expect(screen.getByText(expected)).toBeInTheDocument();
    },
  );
});
