import { describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import { CreateRelease } from './CreateRelease';
import { textMock } from '@designer/testing/mocks/i18nMock';
import { createQueryClientMock, queryClientConfigMock } from 'app-shared/mocks/queryClientMock';
import {
  type ServicesContextProps,
  ServicesContextProvider,
} from 'app-shared/contexts/ServicesContext';
import { queriesMock } from 'app-shared/mocks/queriesMock';
import userEvent from '@testing-library/user-event';
import { app, org } from '@designer/testing/testids';
import { BuildResult } from 'app-shared/types/Build';
import { TestAppRouter } from '@designer/testing/testRoutingUtils';
import { FeatureFlagsContextProvider } from '@designer/feature-flags';
import type { OrgList } from 'app-shared/types/OrgList';
import { createApiErrorMock } from 'app-shared/mocks/apiErrorMock';
import type { ApiProblem } from 'app-shared/types/api/ApiError';

const orgListWithTestOrg: OrgList = {
  orgs: {
    [org]: {
      name: { nb: org },
      logo: '',
      orgnr: '123456789',
      homepage: '',
      environments: [],
    },
  },
};

const branchName = 'feature/new-page';

const problemText = (kind: string, values: Record<string, unknown>): string =>
  String(
    textMock(`api_errors.problems.${kind}`, {
      ...values,
      interpolation: { escapeValue: false },
    } as never),
  );

const versionField = () =>
  screen.getByLabelText(textMock('app_create_release.release_version_number'));
const descriptionField = () =>
  screen.getByLabelText(textMock('app_create_release.release_description'));
const buildButton = () =>
  screen.getByRole('button', { name: textMock('app_create_release.build_version') });

const refusal = () =>
  createApiErrorMock(400, 'AppSpecInvalid', undefined, [
    { kind: 'Empty', path: '/spec', values: {} },
  ]);

// A release that Studio is still creating, until the test settles it.
const pendingRelease = () => {
  const release = Promise.withResolvers<void>();
  const createRelease = vi.fn().mockReturnValueOnce(release.promise);
  return { release, createRelease };
};

const buildVersion = async (user: ReturnType<typeof userEvent.setup>) => {
  await user.type(
    screen.getByLabelText(textMock('app_create_release.release_version_number')),
    'v1',
  );
  await user.type(
    screen.getByLabelText(textMock('app_create_release.release_description')),
    'Ny versjon',
  );
  await user.click(
    screen.getByRole('button', { name: textMock('app_create_release.build_version') }),
  );
};

// Only a client the provider makes itself shows the toasts of failed requests.
const renderCreateRelease = (
  queries?: Partial<ServicesContextProps>,
  { withToasts = false }: { withToasts?: boolean } = {},
) => {
  const allQueries: ServicesContextProps = {
    ...queriesMock,
    getAppStatus: () => Promise.resolve({ status: 'UnderDevelopment' }),
    ...queries,
  };

  render(
    <FeatureFlagsContextProvider value={{ flags: [] }}>
      <TestAppRouter>
        <ServicesContextProvider
          {...allQueries}
          client={withToasts ? undefined : createQueryClientMock()}
          clientConfig={queryClientConfigMock}
        >
          <CreateRelease branchName={branchName} />
        </ServicesContextProvider>
      </TestAppRouter>
    </FeatureFlagsContextProvider>,
  );
};

describe('CreateRelease', () => {
  it('renders the component', () => {
    renderCreateRelease();
    expect(
      screen.getByLabelText(textMock('app_create_release.release_version_number')),
    ).toBeInTheDocument();
    expect(
      screen.getByLabelText(textMock('app_create_release.release_description')),
    ).toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: textMock('app_create_release.build_version') }),
    ).toBeInTheDocument();
  });

  it('disables browser autocomplete for the version number field', () => {
    renderCreateRelease();
    expect(
      screen.getByLabelText(textMock('app_create_release.release_version_number')),
    ).toHaveAttribute('autocomplete', 'off');
  });

  it('shows Maskinporten scopes notice for app backend version 9 preview when default scopes are missing', async () => {
    renderCreateRelease({
      getAppVersion: () =>
        Promise.resolve({ frontendVersion: '4.0.0', backendVersion: '9.0.0-preview.1' }),
      getOrgList: () => Promise.resolve(orgListWithTestOrg),
      getSelectedMaskinportenScopes: () => Promise.resolve({ scopes: [] }),
    });

    expect(
      await screen.findByText(textMock('app_create_release.maskinporten_scopes_auto_add')),
    ).toBeInTheDocument();
  });

  it('does not show Maskinporten scopes notice for app backend version 8.3 when default scopes are missing', async () => {
    const getSelectedMaskinportenScopes = vi
      .fn()
      .mockImplementation(() => Promise.resolve({ scopes: [] }));

    renderCreateRelease({
      getAppVersion: () => Promise.resolve({ frontendVersion: '4.0.0', backendVersion: '8.3.0' }),
      getOrgList: () => Promise.resolve(orgListWithTestOrg),
      getSelectedMaskinportenScopes,
    });

    await waitFor(() => expect(getSelectedMaskinportenScopes).toHaveBeenCalled());
    expect(
      screen.queryByText(textMock('app_create_release.maskinporten_scopes_auto_add')),
    ).not.toBeInTheDocument();
  });

  it('does not show Maskinporten scopes notice when default scopes are already selected', async () => {
    const getSelectedMaskinportenScopes = vi.fn().mockImplementation(() =>
      Promise.resolve({
        scopes: [
          {
            scope: 'altinn:serviceowner',
            description: 'Brukes til å indikere at klienten er et tjenesteeiersystem.',
          },
          {
            scope: 'altinn:serviceowner/instances.read',
            description: 'Klienter kan lese data knyttet til alle appene til tjenesteeieren.',
          },
          {
            scope: 'altinn:serviceowner/instances.write',
            description: 'Klienter kan skrive data for alle deres apper.',
          },
        ],
      }),
    );

    renderCreateRelease({
      getAppVersion: () => Promise.resolve({ frontendVersion: '4.0.0', backendVersion: '9.0.0' }),
      getOrgList: () => Promise.resolve(orgListWithTestOrg),
      getSelectedMaskinportenScopes,
    });

    await waitFor(() => expect(getSelectedMaskinportenScopes).toHaveBeenCalled());
    expect(
      screen.queryByText(textMock('app_create_release.maskinporten_scopes_auto_add')),
    ).not.toBeInTheDocument();
  });

  it('does not fetch selected Maskinporten scopes or show the notice for personal apps', async () => {
    const getSelectedMaskinportenScopes = vi
      .fn()
      .mockImplementation(() => Promise.resolve({ scopes: [] }));

    renderCreateRelease({
      getAppVersion: () => Promise.resolve({ frontendVersion: '4.0.0', backendVersion: '9.0.0' }),
      getOrgList: () => Promise.resolve({ orgs: {} }),
      getSelectedMaskinportenScopes,
    });

    expect(
      await screen.findByLabelText(textMock('app_create_release.release_version_number')),
    ).toBeInTheDocument();

    expect(getSelectedMaskinportenScopes).not.toHaveBeenCalled();
    expect(
      screen.queryByText(textMock('app_create_release.maskinporten_scopes_auto_add')),
    ).not.toBeInTheDocument();
  });

  it('validates tag name correctly', async () => {
    const user = userEvent.setup();
    const newVersionNumber = 'v1';
    renderCreateRelease();
    const inputVersionNumber = screen.getByLabelText(
      textMock('app_create_release.release_version_number'),
    );
    await user.type(inputVersionNumber, newVersionNumber);
    expect(inputVersionNumber).toHaveValue(newVersionNumber);
  });

  it('creates a release from the latest commit on the current branch', async () => {
    const user = userEvent.setup();
    const newVersionNumber = 'v1';
    const newVersionDescription = 'test version';
    const mockCommitId = '123';
    const mockGetBranchStatus = vi
      .fn()
      .mockImplementation(() => Promise.resolve({ commit: { id: mockCommitId } }));
    const mockCreateRelease = vi.fn();

    renderCreateRelease({ getBranchStatus: mockGetBranchStatus, createRelease: mockCreateRelease });

    const inputVersionNumber = screen.getByLabelText(
      textMock('app_create_release.release_version_number'),
    );
    await user.type(inputVersionNumber, newVersionNumber);

    const descriptionInput = screen.getByLabelText(
      textMock('app_create_release.release_description'),
    );
    await user.type(descriptionInput, newVersionDescription);

    const buildVersionButton = screen.getByRole('button', {
      name: textMock('app_create_release.build_version'),
    });
    await user.click(buildVersionButton);

    expect(mockGetBranchStatus).toHaveBeenCalledWith(org, app, branchName);
    await waitFor(() => {
      expect(mockCreateRelease).toHaveBeenCalledWith(org, app, {
        tagName: newVersionNumber,
        name: newVersionNumber,
        body: newVersionDescription,
        targetCommitish: mockCommitId,
        branch: branchName,
      });
    });
    await waitFor(() => expect(inputVersionNumber).toHaveValue(''));
    expect(descriptionInput).toHaveValue('');
  });

  it('does not create a release when the latest commit on the branch cannot be fetched', async () => {
    const user = userEvent.setup();
    const mockCreateRelease = vi.fn();
    renderCreateRelease({
      getBranchStatus: vi.fn().mockImplementation(() => Promise.reject(new Error())),
      createRelease: mockCreateRelease,
    });

    const inputVersionNumber = screen.getByLabelText(
      textMock('app_create_release.release_version_number'),
    );
    await user.type(inputVersionNumber, 'v1');

    await user.click(
      screen.getByRole('button', { name: textMock('app_create_release.build_version') }),
    );

    expect(mockCreateRelease).not.toHaveBeenCalled();
    expect(inputVersionNumber).toHaveValue('v1');
  });

  it('shows the committed status, with a button to change it', async () => {
    renderCreateRelease({ getAppStatus: () => Promise.resolve({ status: 'Completed' }) });

    expect(
      await screen.findByText(textMock('app_create_release.app_status_completed')),
    ).toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: textMock('app_create_release.app_status_change') }),
    ).toBeInTheDocument();
  });

  it('asks for a status, and does not build, when none is committed', async () => {
    const user = userEvent.setup();
    renderCreateRelease({ getAppStatus: () => Promise.resolve({}) });

    await user.type(versionField(), 'v2');

    expect(
      await screen.findByText(textMock('app_create_release.app_status_not_set')),
    ).toBeInTheDocument();
    expect(
      screen.getByText(textMock('app_create_release.app_status_required')),
    ).toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: textMock('app_create_release.app_status_set') }),
    ).toBeInTheDocument();
    expect(buildButton()).toBeDisabled();
  });

  it('does not build with a committed status that a build cannot carry', async () => {
    const user = userEvent.setup();
    renderCreateRelease({ getAppStatus: () => Promise.resolve({ status: 'Withdrawn' }) });

    await user.type(versionField(), 'v2');

    expect(
      await screen.findByText(textMock('app_create_release.app_status_not_set')),
    ).toBeInTheDocument();
    expect(buildButton()).toBeDisabled();
  });

  it('disables the build button until the status has loaded', async () => {
    const user = userEvent.setup();
    renderCreateRelease({ getAppStatus: () => new Promise(() => {}) });

    await user.type(versionField(), 'v2');

    expect(screen.getByText(textMock('app_create_release.loading'))).toBeInTheDocument();
    expect(buildButton()).toBeDisabled();
  });

  it('shows the new status once it is saved', async () => {
    const user = userEvent.setup();
    const getAppStatus = vi
      .fn()
      .mockResolvedValueOnce({ status: 'UnderDevelopment' })
      .mockResolvedValue({ status: 'Completed' });
    const updateAppStatus = vi.fn().mockResolvedValue({ status: 'Completed' });
    renderCreateRelease({ getAppStatus, updateAppStatus });

    await user.click(
      await screen.findByRole('button', { name: textMock('app_create_release.app_status_change') }),
    );
    await user.click(
      screen.getByRole('radio', { name: textMock('app_create_release.app_status_completed') }),
    );
    await user.click(
      screen.getByRole('button', { name: textMock('app_create_release.app_status_save') }),
    );

    expect(updateAppStatus).toHaveBeenCalledWith(org, app, { status: 'Completed' });
    await waitFor(() => expect(screen.queryByRole('radio')).not.toBeInTheDocument());
    expect(
      await screen.findByText(textMock('app_create_release.app_status_completed')),
    ).toBeInTheDocument();
  });

  it('disables build version button when tag name is invalid', async () => {
    const user = userEvent.setup();
    renderCreateRelease();

    const inputVersionNumber = screen.getByLabelText(
      textMock('app_create_release.release_version_number'),
    );
    await user.type(inputVersionNumber, ' ');

    const buildVersionButton = screen.getByRole('button', {
      name: textMock('app_create_release.build_version'),
    });
    expect(buildVersionButton).toBeDisabled();
  });

  it('shows validation error for existing tag name', async () => {
    const user = userEvent.setup();
    const existingTagName = 'v1';
    const mockGetAppReleases = vi.fn().mockImplementation(() =>
      Promise.resolve({
        results: [{ tagName: existingTagName, build: { result: BuildResult.succeeded } }],
      }),
    );

    renderCreateRelease({ getAppReleases: mockGetAppReleases });

    const inputVersionNumber = screen.getByLabelText(
      textMock('app_create_release.release_version_number'),
    );
    await user.type(inputVersionNumber, existingTagName);
    await waitFor(() => inputVersionNumber.blur());

    await waitFor(() => {
      expect(
        screen.getByText(textMock('app_create_release.release_version_number_already_exists')),
      ).toBeInTheDocument();
    });
  });

  it('shows critical validation message when app has critical validation errors', async () => {
    const mockAppValidationResult = {
      isValid: false,
      errors: {
        'title.nb': ['error1'],
      },
    };
    renderCreateRelease({ getAppValidation: () => Promise.resolve(mockAppValidationResult) });

    await waitFor(() => {
      expect(
        screen.getByText(textMock('app_create_release.validation_errors')),
      ).toBeInTheDocument();
      expect(
        screen.getByText(textMock('app_create_release.validation_error_message')),
      ).toBeInTheDocument();
    });
  });

  it('shows warning validation message when app has non-critical validation errors', async () => {
    const mockAppValidationResult = {
      isValid: false,
      errors: {
        'title.en': ['error1'],
      },
    };
    renderCreateRelease({ getAppValidation: () => Promise.resolve(mockAppValidationResult) });

    await waitFor(() => {
      expect(
        screen.getByText(textMock('app_create_release.validation_warning')),
      ).toBeInTheDocument();
      expect(
        screen.getByText(textMock('app_create_release.validation_warning_message')),
      ).toBeInTheDocument();
    });
  });
  it('shows why Studio refuses a release in the form, without a toast, and keeps what was written', async () => {
    const user = userEvent.setup();
    const problems: ApiProblem[] = [
      {
        kind: 'MinAboveMax',
        path: '/spec/scaling/horizontal/autoscaling',
        range: { start: { line: 7, column: 9 }, end: { line: 8, column: 15 } },
        values: { min: 5, max: 3 },
      },
      { kind: 'NotOneOf', path: '/spec/scaling', values: { choices: ['fixed', 'autoscaling'] } },
      {
        kind: 'UnknownField',
        path: '/spec/scaling/single/replicas',
        values: { name: 'replicas', known: [] },
      },
      { kind: 'NotYaml', path: '/', values: { reason: 'TabIndentation' } },
    ];
    renderCreateRelease(
      {
        getBranchStatus: vi.fn().mockResolvedValue({ commit: { id: '123' } }),
        createRelease: () =>
          Promise.reject(createApiErrorMock(400, 'AppSpecInvalid', undefined, problems)),
      },
      { withToasts: true },
    );

    await buildVersion(user);

    expect(
      await screen.findByRole('heading', { name: textMock('api_errors.AppSpecInvalid') }),
    ).toBeInTheDocument();
    expect(screen.getAllByText(textMock('api_errors.AppSpecInvalid'))).toHaveLength(1);
    expect(screen.getByText('/spec/scaling/horizontal/autoscaling')).toBeInTheDocument();
    expect(
      screen.getByText(textMock('app_create_release.problem_line', { line: 7 }), { exact: false }),
    ).toBeInTheDocument();
    expect(screen.getAllByText(/app_create_release\.problem_line/)).toHaveLength(1);
    expect(
      screen.getByText(problemText('MinAboveMax', { min: 5, max: 3 }), { exact: false }),
    ).toBeInTheDocument();
    expect(
      screen.getByText(problemText('NotOneOf', { choices: 'fixed, autoscaling' }), {
        exact: false,
      }),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        problemText('UnknownField', { name: 'replicas', known: '', context: 'empty' }),
        {
          exact: false,
        },
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByText(
        problemText('NotYaml', { reason: 'TabIndentation', context: 'TabIndentation' }),
        { exact: false },
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByLabelText(textMock('app_create_release.release_version_number')),
    ).toHaveValue('v1');
    expect(screen.getByLabelText(textMock('app_create_release.release_description'))).toHaveValue(
      'Ny versjon',
    );
  });

  it('builds one version at a time', async () => {
    const user = userEvent.setup();
    const { createRelease } = pendingRelease();
    renderCreateRelease({
      getBranchStatus: vi.fn().mockResolvedValue({ commit: { id: '123' } }),
      createRelease,
    });

    await buildVersion(user);
    await waitFor(() => expect(createRelease).toHaveBeenCalledTimes(1));
    await user.clear(versionField());
    await user.type(versionField(), 'v2');

    expect(buildButton()).toBeDisabled();
  });

  it('keeps what was written while Studio creates the release, and after it refuses it', async () => {
    const user = userEvent.setup();
    const { release, createRelease } = pendingRelease();
    renderCreateRelease({
      getBranchStatus: vi.fn().mockResolvedValue({ commit: { id: '123' } }),
      createRelease,
    });

    await buildVersion(user);
    await waitFor(() => expect(createRelease).toHaveBeenCalledTimes(1));
    expect(versionField()).toHaveValue('v1');
    expect(descriptionField()).toHaveValue('Ny versjon');

    release.reject(refusal());

    expect(
      await screen.findByRole('heading', { name: textMock('api_errors.AppSpecInvalid') }),
    ).toBeInTheDocument();
    expect(versionField()).toHaveValue('v1');
    expect(descriptionField()).toHaveValue('Ny versjon');
  });

  it('keeps what was typed while Studio creates the release when it refuses it', async () => {
    const user = userEvent.setup();
    const { release, createRelease } = pendingRelease();
    renderCreateRelease({
      getBranchStatus: vi.fn().mockResolvedValue({ commit: { id: '123' } }),
      createRelease,
    });

    await buildVersion(user);
    await waitFor(() => expect(createRelease).toHaveBeenCalledTimes(1));
    await user.clear(versionField());
    await user.type(versionField(), 'v2');
    await user.type(descriptionField(), ' med rettelser');
    release.reject(refusal());

    expect(
      await screen.findByRole('heading', { name: textMock('api_errors.AppSpecInvalid') }),
    ).toBeInTheDocument();
    expect(versionField()).toHaveValue('v2');
    expect(descriptionField()).toHaveValue('Ny versjon med rettelser');
    expect(buildButton()).toBeEnabled();
  });

  it('shows why an app without a Dockerfile is refused', async () => {
    const user = userEvent.setup();
    const problem: ApiProblem = { kind: 'NoBaseImageLine', values: { project: 'App/App.csproj' } };
    renderCreateRelease({
      getBranchStatus: vi.fn().mockResolvedValue({ commit: { id: '123' } }),
      createRelease: vi
        .fn()
        .mockRejectedValue(createApiErrorMock(400, 'DockerfileMissing', undefined, [problem])),
    });

    await buildVersion(user);
    expect(
      await screen.findByRole('heading', { name: textMock('api_errors.DockerfileMissing') }),
    ).toBeInTheDocument();
    expect(
      screen.getByText(problemText('NoBaseImageLine', { project: 'App/App.csproj' })),
    ).toBeInTheDocument();
  });

  it('shows a refused runtime version until the next attempt', async () => {
    const user = userEvent.setup();
    const problem: ApiProblem = {
      kind: 'ExportAttribute',
      values: { file: '.gitattributes', attribute: 'export-ignore' },
    };
    const createRelease = vi
      .fn()
      .mockRejectedValueOnce(createApiErrorMock(400, 'RuntimeVersionUnclear', undefined, [problem]))
      .mockImplementationOnce(() => new Promise(() => {}));
    renderCreateRelease(
      {
        getBranchStatus: vi.fn().mockResolvedValue({ commit: { id: '123' } }),
        createRelease,
      },
      { withToasts: true },
    );

    await buildVersion(user);
    expect(
      await screen.findByRole('heading', { name: textMock('api_errors.RuntimeVersionUnclear') }),
    ).toBeInTheDocument();
    expect(screen.getAllByText(textMock('api_errors.RuntimeVersionUnclear'))).toHaveLength(1);
    expect(
      screen.getByText(
        problemText('ExportAttribute', { file: '.gitattributes', attribute: 'export-ignore' }),
      ),
    ).toBeInTheDocument();

    await user.click(
      screen.getByRole('button', { name: textMock('app_create_release.build_version') }),
    );
    await waitFor(() => expect(createRelease).toHaveBeenCalledTimes(2));
    expect(
      screen.queryByText(textMock('api_errors.RuntimeVersionUnclear')),
    ).not.toBeInTheDocument();
  });

  it('leaves any other failure to the toast, and empties the form', async () => {
    const user = userEvent.setup();
    renderCreateRelease(
      {
        getBranchStatus: vi.fn().mockResolvedValue({ commit: { id: '123' } }),
        createRelease: () => Promise.reject(createApiErrorMock(500)),
      },
      { withToasts: true },
    );

    await buildVersion(user);

    expect(await screen.findByText(textMock('general.error_message'))).toBeInTheDocument();
    expect(screen.queryByRole('list')).not.toBeInTheDocument();
    expect(
      screen.getByLabelText(textMock('app_create_release.release_version_number')),
    ).toHaveValue('');
  });
});
