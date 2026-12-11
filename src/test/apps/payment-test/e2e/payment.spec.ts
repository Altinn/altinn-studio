import { expect, test } from '@altinn-studio/app-test';

const inventory = 'GoodsAndServicesProperties.Inventory.InventoryProperties';

test('a trademark application is filled in, paid for and receipted', async ({
  app,
  localtestUrl,
}) => {
  // fill does not support repeating groups yet, so the company comes with the instance.
  await app.start({
    data: {
      Company: {
        CompanyProperties: [
          {
            CompanyNumber: '310000000',
            CompanyName: 'Testbedrift AS',
            FirstName: 'Ola',
            LastName: 'Nordmann',
            StreetAddress: 'Testveien 1',
            ZipCode: '0150',
            City: 'Oslo',
            Country: 'NO',
          },
        ],
      },
    },
  });

  await app.fill('ContactInformation.FullName', 'Ola Nordmann');
  await app.fill('ContactInformation.PhoneNumber', '+4799999999');
  await app.fill('ContactInformation.Email', 'ola@example.com');
  await app.fill('AgentPerson', 'false');
  await app.next();
  await expect(app.page).toHaveURL(/\/02OrganizationInformation$/);

  // The agent page is only for applications filed on behalf of someone else.
  await app.next();
  await expect(app.page).toHaveURL(/\/04Trademark$/);

  await app.fill('Trademark.TrademarkType', 'word');
  await app.fill('Trademark.TrademarkText', 'Testmerke');
  await app.next();
  await expect(app.page).toHaveURL(/\/05GoodsAndServices$/);

  await expect(app.field(inventory)).toBeHidden();
  await app.fill('HF_HaveReadAndUnderstood', ['true']);
  await expect(app.field(inventory)).toBeVisible();

  const row = app.field(inventory);
  await row.getByRole('textbox', { name: /Klassenummer/ }).fill('1');
  await row.getByRole('textbox', { name: /Varer\/tjenester/ }).fill('test');
  await expect
    .poll(async () => (await app.savedData()).GoodsAndServicesProperties)
    .toMatchObject({
      Inventory: { InventoryProperties: [{ NiceClassification: '1', GoodsAndServices: 'test' }] },
    });

  // The app's data processor searches for similar trademarks once it has a trademark text and a class.
  await expect(app.page.locator('[data-componentid="displaySearch"]')).toBeVisible();
  expect(await app.savedData()).toMatchObject({
    SimilarTrademarks: { SearchResult: [{ TrademarkText: 'Similar to Testmerke #1' }, {}] },
  });

  await app.next();
  await expect(app.page).toHaveURL(/\/06Priority$/);
  await app.fill('PreInvestigation.HF_HasPriority', 'false');
  await expect(app.field('PreInvestigation.HF_HasEarlierInvestigation')).toBeHidden();
  await app.next();
  await expect(app.page).toHaveURL(/\/07Payment$/);

  // Class 1 costs 1000 NOK before VAT.
  await expect(app.page.getByRole('row', { name: /1 - test 1 1000 NOK/ })).toBeVisible();
  await app.submit();
  await expect(app.page).toHaveURL(/\/Task_2\/payment$/);

  // The fake payment processor in localtest pays at once.
  await expect(app.page.getByText('Du har betalt!')).toBeVisible();
  await app.page.getByRole('button', { name: /Neste/ }).click();
  // Moving on generates the receipt PDF, which takes longer than expect waits by default.
  await expect(app.page).toHaveURL(/\/ProcessEnd$/, { timeout: 30_000 });
  await expect(app.page.getByRole('link', { name: /Betalingskvittering\.pdf/ })).toBeVisible();

  const { partyId, instanceGuid } = app.route;
  const response = await app.page
    .context()
    .request.get(`${localtestUrl}/ttd/payment-test/instances/${partyId}/${instanceGuid}`);
  const instance = (await response.json()) as {
    process: { ended?: string };
    data: { dataType: string }[];
  };
  expect(instance.process.ended).toBeTruthy();
  expect(instance.data.map((element) => element.dataType)).toEqual(
    expect.arrayContaining(['model', 'ref-data-as-pdf', 'paymentInformation', 'paymentReceiptPdf']),
  );
});
