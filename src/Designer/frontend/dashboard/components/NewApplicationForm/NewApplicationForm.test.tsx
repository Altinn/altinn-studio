import { describe, expect, it, vi } from 'vitest';
import { screen } from '@testing-library/react';
import {
  NewApplicationForm,
  type NewApplicationFormProps,
  type ActionableElement,
} from './NewApplicationForm';
import { type User } from 'app-shared/types/Repository';
import { type Organization } from 'app-shared/types/Organization';
import userEvent from '@testing-library/user-event';
import { textMock } from '@designer/testing/mocks/i18nMock';
import { type ProviderData, renderWithProviders } from '../../testing/mocks';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { FeatureFlag } from '@designer/feature-flags';
import type { CustomTemplate } from 'app-shared/types/CustomTemplate';
import type { AppTemplate } from 'app-shared/types/AppTemplate';
import { QueryKey } from 'app-shared/types/QueryKey';

const mockOnSubmit = vi.fn();

const mockUser: User = {
  id: 1,
  avatar_url: '',
  email: 'test@test.com',
  full_name: 'Test Tester',
  login: 'test',
  userType: 0,
};

const mockOrg: Organization = {
  avatar_url: '',
  id: 1,
  username: 'unit-test',
  full_name: 'unit-test',
};
const mockOrganizations: Organization[] = [mockOrg];

const mockOnClickCancelButton = vi.fn();
const mockCancelComponentButton: ActionableElement = {
  onClick: mockOnClickCancelButton,
  type: 'button',
};

const mockSubmitbuttonText: string = 'Submit';

describe('NewApplicationForm', () => {
  it('calls onSubmit when form is submitted with valid data', async () => {
    const user = userEvent.setup();
    renderNewApplicationForm();

    const select = screen.getByRole('combobox', { name: textMock('general.service_owner') });
    await user.click(select);
    const orgOption = screen.getByRole('option', { name: mockUser.full_name });
    await user.click(orgOption);

    const repoTextField = screen.getByRole('textbox', { name: textMock('general.service_name') });
    expect(repoTextField).toHaveValue('');
    const newRepoValue: string = 'repo';
    await user.type(repoTextField, newRepoValue);
    expect(screen.getByRole('textbox', { name: textMock('general.service_name') })).toHaveValue(
      newRepoValue,
    );
    const submitButton = screen.getByRole('button', { name: mockSubmitbuttonText });
    await user.click(submitButton);

    expect(mockOnSubmit).toHaveBeenCalledTimes(1);
    expect(mockOnSubmit).toHaveBeenCalledWith({
      org: mockUser.login,
      repoName: newRepoValue,
    });
  });

  it('does not call onSubmit when form is submitted with invalid data', async () => {
    const user = userEvent.setup();
    renderNewApplicationForm();

    const select = screen.getByRole('combobox', { name: textMock('general.service_owner') });
    await user.click(select);
    const orgOption = screen.getByRole('option', { name: mockUser.full_name });
    await user.click(orgOption);

    const repoTextField = screen.getByRole('textbox', { name: textMock('general.service_name') });
    await user.click(repoTextField);

    const submitButton = screen.getByRole('button', { name: mockSubmitbuttonText });
    await user.click(submitButton);

    expect(mockOnSubmit).toHaveBeenCalledTimes(0);
  });

  it('should notify the user if they lack permission to create a new application for the organization and disable the "Create" button', async () => {
    const user = userEvent.setup();
    const queryClient = createQueryClientMock();
    queryClient.setQueryData([QueryKey.UserOrgPermissions, mockOrg.username], {
      canCreateOrgRepo: false,
    });

    renderNewApplicationForm({}, { queryClient });

    const serviceOwnerSelect = screen.getByRole('combobox', {
      name: textMock('general.service_owner'),
    });
    await user.selectOptions(serviceOwnerSelect, mockOrg.username);
    expect(
      await screen.findByText(textMock('dashboard.missing_service_owner_rights_error_message')),
    ).toBeInTheDocument();
    expect(screen.getByRole('button', { name: mockSubmitbuttonText })).toBeDisabled();
  });

  it('should enable the "Create" button and not display an error if the user has permission to create an organization', async () => {
    const user = userEvent.setup();
    const queryClient = createQueryClientMock();
    queryClient.setQueryData([QueryKey.UserOrgPermissions, mockOrg.username], {
      canCreateOrgRepo: true,
    });

    renderNewApplicationForm({}, { queryClient });

    const serviceOwnerSelect = screen.getByRole('combobox', {
      name: textMock('general.service_owner'),
    });
    await user.selectOptions(serviceOwnerSelect, mockOrg.username);
    expect(
      screen.queryByText(textMock('dashboard.missing_service_owner_rights_error_message')),
    ).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: mockSubmitbuttonText })).toBeEnabled();
  });

  it('should show app template selector with the v9 template when the v9 feature is enabled', () => {
    const queryClient = createQueryClientMock();
    queryClient.setQueryData([QueryKey.AppTemplates], mockAppTemplates);

    renderNewApplicationForm({}, { featureFlags: [FeatureFlag.AppTemplateV9], queryClient });

    expect(
      screen.getByRole('combobox', {
        name: textMock('dashboard.new_application_form.select_app_template'),
      }),
    ).toBeInTheDocument();
    expect(
      screen.getByRole('option', { name: 'Altinn App v9 (release candidate)' }),
    ).toBeInTheDocument();
  });

  it('should not offer the v9 template when the v9 feature is disabled', async () => {
    const user = userEvent.setup();
    const queryClient = createQueryClientMock();
    queryClient.setQueryData([QueryKey.AppTemplates], mockAppTemplates);

    renderNewApplicationForm({}, { queryClient });

    expect(
      screen.queryByRole('combobox', {
        name: textMock('dashboard.new_application_form.select_app_template'),
      }),
    ).not.toBeInTheDocument();

    await user.click(screen.getByRole('combobox', { name: textMock('general.service_owner') }));
    await user.click(screen.getByRole('option', { name: mockUser.full_name }));
    await user.type(
      screen.getByRole('textbox', { name: textMock('general.service_name') }),
      'repo-without-app-template',
    );
    await user.click(screen.getByRole('button', { name: mockSubmitbuttonText }));

    expect(mockOnSubmit).toHaveBeenCalledWith(expect.objectContaining({ appTemplate: undefined }));
  });

  it('should not show app template selector when shouldUseAppTemplate is false', () => {
    const queryClient = createQueryClientMock();
    queryClient.setQueryData([QueryKey.AppTemplates], mockAppTemplates);

    renderNewApplicationForm(
      { shouldUseAppTemplate: false },
      { featureFlags: [FeatureFlag.AppTemplateV9], queryClient },
    );

    expect(
      screen.queryByRole('combobox', {
        name: textMock('dashboard.new_application_form.select_app_template'),
      }),
    ).not.toBeInTheDocument();
  });

  it('should submit the selected app template', async () => {
    const user = userEvent.setup();
    const queryClient = createQueryClientMock();
    queryClient.setQueryData([QueryKey.AppTemplates], mockAppTemplates);

    renderNewApplicationForm({}, { featureFlags: [FeatureFlag.AppTemplateV9], queryClient });

    await user.selectOptions(
      screen.getByRole('combobox', {
        name: textMock('dashboard.new_application_form.select_app_template'),
      }),
      'v9',
    );

    await user.click(screen.getByRole('combobox', { name: textMock('general.service_owner') }));
    await user.click(screen.getByRole('option', { name: mockUser.full_name }));

    await user.type(
      screen.getByRole('textbox', { name: textMock('general.service_name') }),
      'repo-with-app-template',
    );
    await user.click(screen.getByRole('button', { name: mockSubmitbuttonText }));

    expect(mockOnSubmit).toHaveBeenCalledWith(
      expect.objectContaining({ appTemplate: mockAppTemplates[1] }),
    );
  });

  it('should show custom template selector when feature is enabled', () => {
    const templates: CustomTemplate[] = [
      {
        id: 'template-1',
        name: 'Template 1',
        description: 'Description 1',
        owner: mockOrg.username,
      },
    ];

    const queryClient = createQueryClientMock();
    queryClient.setQueryData([QueryKey.CustomTemplates, mockUser.login], templates);

    renderNewApplicationForm(
      { shouldUseCustomTemplate: true },
      { featureFlags: [FeatureFlag.CustomTemplates], queryClient },
    );
    expect(
      screen.getByText(textMock('dashboard.new_application_form.select_templates')),
    ).toBeInTheDocument();
  });

  it('should not show custom template selector when shouldUseCustomTemplate is false', () => {
    const templates: CustomTemplate[] = [
      {
        id: 'template-1',
        name: 'Template 1',
        description: 'Description 1',
        owner: mockOrg.username,
      },
    ];

    const queryClient = createQueryClientMock();
    queryClient.setQueryData([QueryKey.CustomTemplates, mockUser.login], templates);

    renderNewApplicationForm(
      { shouldUseCustomTemplate: false },
      { featureFlags: [FeatureFlag.CustomTemplates], queryClient },
    );
    expect(
      screen.queryByText(textMock('dashboard.new_application_form.select_templates')),
    ).not.toBeInTheDocument();
  });

  it('should not show custom template selector when feature is disabled', () => {
    const templates: CustomTemplate[] = [
      {
        id: 'template-1',
        name: 'Template 1',
        description: 'Description 1',
        owner: mockOrg.username,
      },
    ];
    const queryClient = createQueryClientMock();
    queryClient.setQueryData([QueryKey.CustomTemplates, mockUser.login], templates);
    renderNewApplicationForm({}, { featureFlags: [], queryClient });
    expect(
      screen.queryByText(textMock('dashboard.new_application_form.select_templates')),
    ).not.toBeInTheDocument();
  });

  it('should submit selected template when form is submitted', async () => {
    const user = userEvent.setup();
    const templates: CustomTemplate[] = [
      {
        id: 'template1',
        name: 'Template One',
        description: 'Description One',
        owner: 'owner1',
      },
      {
        id: 'template2',
        name: 'Template Two',
        description: 'Description Two',
        owner: 'owner2',
      },
    ];

    const queryClient = createQueryClientMock();
    queryClient.setQueryData([QueryKey.CustomTemplates, mockUser.login], templates);

    renderNewApplicationForm(
      { shouldUseCustomTemplate: true },
      { featureFlags: [FeatureFlag.CustomTemplates], queryClient },
    );

    const templateSelect = screen.getByRole('combobox', {
      name: textMock('dashboard.new_application_form.select_templates'),
    });
    await user.selectOptions(templateSelect, 'template1');
    expect(templateSelect).toHaveValue('template1');

    const select = screen.getByRole('combobox', { name: textMock('general.service_owner') });
    await user.click(select);
    const orgOption = screen.getByRole('option', { name: mockUser.full_name });
    await user.click(orgOption);

    const repoTextField = screen.getByRole('textbox', { name: textMock('general.service_name') });
    expect(repoTextField).toHaveValue('');
    const newRepoValue: string = 'repo-with-template';
    await user.type(repoTextField, newRepoValue);
    expect(screen.getByRole('textbox', { name: textMock('general.service_name') })).toHaveValue(
      newRepoValue,
    );

    const submitButton = screen.getByRole('button', { name: mockSubmitbuttonText });
    await user.click(submitButton);

    expect(mockOnSubmit).toHaveBeenCalledTimes(1);
    expect(mockOnSubmit).toHaveBeenCalledWith({
      org: mockUser.login,
      repoName: newRepoValue,
      template: templates[0],
    });
  });
});

const mockAppTemplates: AppTemplate[] = [
  { id: 'v8', displayName: 'Altinn App v8', description: 'Stabil versjon.' },
  { id: 'v9', displayName: 'Altinn App v9 (release candidate)', description: 'Under utvikling.' },
];

function renderNewApplicationForm(
  newApplicationFormProps?: Partial<NewApplicationFormProps>,
  providerData: Partial<ProviderData> = {},
) {
  const defaultProps: NewApplicationFormProps = {
    onSubmit: mockOnSubmit,
    user: mockUser,
    organizations: mockOrganizations,
    isLoading: false,
    submitButtonText: mockSubmitbuttonText,
    formError: {
      org: '',
      repoName: '',
    },
    setFormError: vi.fn(),
    actionableElement: mockCancelComponentButton,
  };
  const defaultProviderData: ProviderData = {
    queries: {},
    queryClient: createQueryClientMock(),
    featureFlags: [],
  };
  return renderWithProviders(
    <NewApplicationForm {...defaultProps} {...newApplicationFormProps} />,
    { ...defaultProviderData, ...providerData },
  );
}
