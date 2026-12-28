import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { textMock } from '@designer/testing/mocks/i18nMock';
import { EditCorrespondenceResource } from './EditCorrespondenceResource';
import { createBpmnTestModeler } from '../../../../../test/createBpmnTestModeler';

const fieldLabel = textMock('process_editor.configuration_panel.correspondence_resource_receipt');
const globalLabel = textMock('process_editor.configuration_panel.environment_config.scope_global');
const stagingLabel = textMock(
  'process_editor.configuration_panel.environment_config.scope_staging',
);

describe('EditCorrespondenceResource', () => {
  it('describes the resource as a receipt on a signing task', async () => {
    const user = userEvent.setup();
    renderEditCorrespondenceResource();

    await user.click(screen.getByRole('button', { name: fieldLabel }));

    expect(
      screen.getByText(
        textMock('process_editor.configuration_panel.correspondence_resource_receipt_description'),
        { exact: false },
      ),
    ).toBeInTheDocument();
  });

  it('uses the user-controlled signing texts on a user-controlled signing task', async () => {
    const user = userEvent.setup();
    renderEditCorrespondenceResource({ isUserControlledSigningTask: true });

    await user.click(
      screen.getByRole('button', {
        name: textMock('process_editor.configuration_panel.correspondence_resource'),
      }),
    );

    expect(
      screen.getByText(
        textMock('process_editor.configuration_panel.correspondence_resource_description'),
        { exact: false },
      ),
    ).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: fieldLabel })).not.toBeInTheDocument();
  });

  it('shows default and environment-specific resources', async () => {
    const user = userEvent.setup();
    renderEditCorrespondenceResource();

    await user.click(screen.getByRole('button', { name: fieldLabel }));

    expect(screen.getByLabelText(globalLabel)).toHaveValue('resource-global');
    expect(screen.getByLabelText(stagingLabel)).toHaveValue('resource-tt02');
  });

  it('saves a resource without changing other environments or signing settings', async () => {
    const user = userEvent.setup();
    const { saveXml } = renderEditCorrespondenceResource();

    await user.click(screen.getByRole('button', { name: fieldLabel }));
    await user.clear(screen.getByLabelText(stagingLabel));
    await user.type(screen.getByLabelText(stagingLabel), 'resource-updated');
    await user.tab();

    const xml = await saveXml();
    expect(xml).toContain(
      '<altinn:correspondenceResource env="tt02">resource-updated</altinn:correspondenceResource>',
    );
    expect(xml).toContain(
      '<altinn:correspondenceResource>resource-global</altinn:correspondenceResource>',
    );
    expect(xml).toContain(
      '<altinn:correspondenceResource env="at21">resource-imported</altinn:correspondenceResource>',
    );
    expect(xml).toContain('<altinn:signatureDataType>signature</altinn:signatureDataType>');
    expect(screen.getByLabelText(stagingLabel)).toHaveValue('resource-updated');
  });

  it('removes a cleared entry and preserves other environments', async () => {
    const user = userEvent.setup();
    const { saveXml } = renderEditCorrespondenceResource();

    await user.click(screen.getByRole('button', { name: fieldLabel }));
    await user.clear(screen.getByLabelText(stagingLabel));
    await user.tab();

    const xml = await saveXml();
    expect(xml).not.toContain('env="tt02"');
    expect(xml).toContain(
      '<altinn:correspondenceResource>resource-global</altinn:correspondenceResource>',
    );
    expect(xml).toContain(
      '<altinn:correspondenceResource env="at21">resource-imported</altinn:correspondenceResource>',
    );
    expect(screen.getByLabelText(stagingLabel)).toHaveValue('');
  });

  it('creates a missing signature config on an imported signing task', async () => {
    const user = userEvent.setup();
    const modeler = createBpmnTestModeler('bpmn:Task');
    modeler.businessObject.extensionElements = modeler.moddle.create('bpmn:ExtensionElements', {
      values: [modeler.moddle.create('altinn:TaskExtension', { taskType: 'signing' })],
    });
    render(<EditCorrespondenceResource isUserControlledSigningTask={false} />, {
      wrapper: modeler.Wrapper,
    });

    await user.click(screen.getByRole('button', { name: fieldLabel }));
    await user.type(screen.getByLabelText(globalLabel), 'resource-receipt');
    await user.tab();

    expect(await modeler.saveXml()).toContain(
      '<altinn:correspondenceResource>resource-receipt</altinn:correspondenceResource>',
    );
  });
});

function renderEditCorrespondenceResource({ isUserControlledSigningTask = false } = {}) {
  const modeler = createBpmnTestModeler('bpmn:Task');
  const correspondenceResource = [
    { value: 'resource-global' },
    { env: 'tt02', value: 'resource-tt02' },
    { env: 'at21', value: 'resource-imported' },
  ].map((entry) => modeler.moddle.create('altinn:EnvironmentConfig', entry));
  const signatureConfig = modeler.moddle.create('altinn:SignatureConfig', {
    signatureDataType: 'signature',
    correspondenceResource,
  });
  const taskExtension = modeler.moddle.create('altinn:TaskExtension', {
    taskType: 'signing',
    signatureConfig,
  });
  modeler.businessObject.extensionElements = modeler.moddle.create('bpmn:ExtensionElements', {
    values: [taskExtension],
  });
  render(<EditCorrespondenceResource isUserControlledSigningTask={isUserControlledSigningTask} />, {
    wrapper: modeler.Wrapper,
  });
  return modeler;
}
