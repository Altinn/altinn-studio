import { describe, expect, it } from 'vitest';

import { buildCatalog, describeApp } from './catalog.ts';

const projectFile = (targetFramework: string, altinnApp?: string) => `<Project>
  <PropertyGroup><TargetFramework>${targetFramework}</TargetFramework></PropertyGroup>
  ${altinnApp ? `<PackageReference Include="Altinn.App.Core" Version="${altinnApp}" />` : ''}
</Project>`;

const folder = (projectFileText?: string, metadataId = 'ttd/an-app') => ({
  dir: '/apps/ttd-prod-an-app',
  folderName: 'ttd-prod-an-app',
  metadataId,
  projectFile: projectFileText,
});

describe('describeApp', () => {
  it('reads the id, target framework and Altinn.App version of a runnable app', () => {
    expect(describeApp(folder(projectFile('net8.0', '8.12.3')), [8, 9])).toEqual({
      id: 'ttd/an-app',
      org: 'ttd',
      app: 'an-app',
      dir: '/apps/ttd-prod-an-app',
      altinnAppVersion: 8,
      targetFramework: 'net8.0',
      runnable: true,
      notRunnableReason: undefined,
    });
  });

  it('reads the Altinn.App version from a version range', () => {
    expect(describeApp(folder(projectFile('net8.0', '[8.0.0,9.0.0)')), [8]).altinnAppVersion).toBe(
      8,
    );
  });

  it('takes an app without an Altinn.App package as built from source, which is v9', () => {
    expect(describeApp(folder(projectFile('net11.0')), [11])).toMatchObject({
      altinnAppVersion: 9,
      runnable: true,
    });
  });

  it('says an app cannot run here when its .NET runtime is not installed', () => {
    expect(describeApp(folder(projectFile('net10.0', '8.6.0')), [8, 9, 11])).toMatchObject({
      runnable: false,
      notRunnableReason: 'net10.0 krever .NET 10, som ikke er installert her',
    });
  });

  it('says an app on an Altinn.App version app-test does not support cannot run here', () => {
    expect(describeApp(folder(projectFile('net6.0', '7.15.1')), [6, 8])).toMatchObject({
      runnable: false,
      notRunnableReason: 'Altinn.App v7 støttes ikke av app-test, bare v8 og v9',
    });
  });

  it('names an app without application metadata after its folder', () => {
    const withoutMetadata = { ...folder(projectFile('net8.0', '8.0.0')), metadataId: undefined };
    expect(describeApp(withoutMetadata, [8])).toMatchObject({
      id: 'ttd/an-app',
      runnable: false,
      notRunnableReason: 'Mangler App/config/applicationmetadata.json',
    });
  });
});

describe('buildCatalog', () => {
  it('keeps the first folder of an app and sorts by id', () => {
    const second = { ...folder(projectFile('net8.0', '8.0.0'), 'abc/app'), dir: '/b' };
    const duplicate = { ...second, dir: '/c' };
    const catalog = buildCatalog([folder(projectFile('net8.0', '8.0.0')), second, duplicate], [8]);
    expect(catalog.map((app) => [app.id, app.dir])).toEqual([
      ['abc/app', '/b'],
      ['ttd/an-app', '/apps/ttd-prod-an-app'],
    ]);
  });
});
