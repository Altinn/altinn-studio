import { scenario, test } from '../src/index.ts';

test.use({ appDir: `${import.meta.dirname}/../../../src/test/apps/expression-validation-test` });

scenario('a test written as data fills in, checks and submits', {
  data: { root: { fornavn: 'Ola' } },
  steps: [
    { page: 'Skjul felter', fill: { 'root.SF_skjul-felter': ['fornavn', 'alder'] } },
    {
      page: 'CV',
      hidden: ['root.fornavn'],
      visible: ['root.etternavn'],
      fill: { 'root.etternavn': 'Nordmann', 'root.kjonn': '2' },
      saved: { root: { fornavn: 'Ola', etternavn: 'Nordmann', kjonn: '2' } },
    },
  ],
});
