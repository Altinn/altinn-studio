import { expect, test } from '../src/index.ts';

// A v8 app, which runs app-frontend v4. Copy it from the fetched apps and start it with `studioctl run`.
test.use({
  appDir:
    process.env.FORHANDSMELDING_DIR ??
    `${process.env.HOME}/Documents/fetch-apps/all-apps/dat-prod-forhandsmelding`,
});

test('the description of the project type is asked for only when the type is Annet', async ({
  app,
}) => {
  await app.start({ page: '2-Generelt' });
  await expect(app.field('Byggeprosjekt.Art.BeskrivelseAnnet')).toBeHidden();

  await app.fill('Byggeprosjekt.Art.Type', 'Annet');
  await expect(app.field('Byggeprosjekt.Art.BeskrivelseAnnet')).toBeVisible();

  await app.fill('Byggeprosjekt.Art.BeskrivelseAnnet', 'Riving av lager');
  await app.fill('Byggeprosjekt.Startdato', '2026-01-15');
  await app.fill('Byggeprosjekt.Sluttdato', '2026-06-30');
  await app.fill('Byggeprosjekt.Meldingsdekning.GjelderForHeleProsjektet', 'true');
  await app.next();

  expect(await app.savedData()).toMatchObject({
    Byggeprosjekt: { Art: { Type: 'Annet', BeskrivelseAnnet: 'Riving av lager' } },
  });
});
