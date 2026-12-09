import { expect, test } from '../src/index.ts';

test.use({ appDir: `${import.meta.dirname}/../../../src/test/apps/expression-validation-test` });

test('fields chosen on Skjul felter are hidden on CV', async ({ app }) => {
  await app.start({ data: { root: { fornavn: 'Ola' } }, page: 'Skjul felter' });
  await app.fill('root.SF_skjul-felter', ['fornavn', 'alder']);
  await app.goToPage('CV');
  await expect(app.field('root.fornavn')).toBeHidden();
  await expect(app.field('root.etternavn')).toBeVisible();

  await app.fill('root.etternavn', 'Nordmann');
  await app.fill('root.kjonn', '2');
  expect(await app.savedData()).toMatchObject({
    root: { fornavn: 'Ola', etternavn: 'Nordmann', kjonn: '2' },
  });
  expect(await app.explain('root.fornavn')).toContain('hides it');
});

test('next stops on validation errors like it does for the user', async ({ app }) => {
  await app.start({ page: 'CV' });
  await expect(app.next()).rejects.toThrow(/validation errors/);
});

test('submitting removes the data of hidden fields', async ({ app }) => {
  const everyField = 'fornavn,etternavn,alder,kjonn,epost,telefon,bosted';
  await app.start({
    data: { root: { etternavn: 'Nordmann', 'SF_skjul-felter': everyField } },
    page: 'CV',
  });
  await expect(app.field('root.etternavn')).toBeHidden();
  await app.submit();
  expect(await app.savedData()).toMatchObject({ root: { etternavn: null } });
});
