import type { CompInputExternal } from '@app/layout-contract/generated/components/Input/config.generated';

import texts from 'test/e2e/fixtures/texts.json';
import { AppFrontend, component } from 'test/e2e/pageobjects/app-frontend';
import { changeToLang } from 'test/e2e/support/lang';

import { isNumberFormat } from 'src/layout/Input/number-format-helpers';
import type { CompExternal } from 'src/layout/layout';

const appFrontend = new AppFrontend();

describe('UI Components', () => {
  const newFirstNameNb = /nytt fornavn/i;
  const newMiddleNameNb = /nytt mellomnavn/i;
  const newLastNameNb = /nytt etternavn/i;
  const confirmChangeOfName = /ja, jeg bekrefter at navnet er riktig og slik jeg ønsker det/i;

  it('Image component with help text', () => {
    cy.goto('message');
    cy.get('body').should('have.css', 'background-color', 'rgb(239, 239, 239)');
    cy.findByRole('link', { name: /tilbake til innboks/i }).should('be.visible');
    cy.get(appFrontend.header).should('contain.text', appFrontend.apps.frontendTest).and('contain.text', texts.ttd);
    cy.findAllByAltText(/Altinn logo/i)
      .last()
      .should('exist');
    cy.findByRole('button', { name: /Hjelpetekst for Altinn logo/i }).click();
    cy.get(appFrontend.helpText.alert).eq(0).should('be.visible');
    cy.get(appFrontend.helpText.alert).eq(0).should('contain.text', 'Altinn logo');
    cy.findByRole('button', { name: /Hjelpetekst for Altinn logo/i }).click();
    cy.get('body').type('{esc}'); // Press ESC key
    cy.get(appFrontend.helpText.alert).eq(0).should('not.be.visible');
    cy.get('body').should('have.css', 'background-color', 'rgb(239, 239, 239)');
  });

  it('Text component with helptext containing markdown', () => {
    cy.goto('message');
    cy.findByRole('button', { name: /Hjelpetekst for Appen for test av app frontend/i }).click();
    // check that the markdown is rendered correctly with a list, bold text and a link
    cy.get(appFrontend.helpText.alert)
      .eq(1)
      .then((alert) => {
        cy.wrap(alert).find('li').should('have.length', 5);
        cy.wrap(alert).find('b').should('have.length', 1);
        cy.wrap(alert).find('a').should('have.length', 1);
      });
  });

  it('while file upload is in progress, the animation should be visible', () => {
    cy.intercept({ url: '**/instances/**/data/fileUpload-changename?*', method: 'POST' }, (req) => {
      req.reply((res) => {
        res.setDelay(500);
      });
    }).as('uploadWithDelay');

    cy.goto('changename');
    cy.findByRole('presentation', {
      name: /Last opp eventuell dokumentasjon for ditt nye navn/i,
    }).should('be.visible');
    cy.get(appFrontend.changeOfName.upload).selectFile('test/e2e/fixtures/test.pdf', { force: true });
    cy.get(appFrontend.changeOfName.uploadedTable).should('be.visible');
    cy.get(appFrontend.changeOfName.uploadedTable)
      .find(appFrontend.changeOfName.uploadingAnimation)
      .should('be.visible');
    cy.wait('@uploadWithDelay');
    cy.get(appFrontend.changeOfName.fileUploadSuccess).should('exist');
    cy.get(appFrontend.changeOfName.uploadedTable)
      .find(appFrontend.changeOfName.uploadingAnimation)
      .should('not.exist');
  });

  it('is possible to upload and delete attachments', () => {
    cy.interceptLayout('Task_2', (component) => {
      if (component.id === 'newFirstName') {
        // TODO(Validation): Once it is possible to treat custom validations as required, this can be removed.
        (component as CompInputExternal).showValidations = [];
      }
    });
    cy.goto('changename');
    cy.findByRole('presentation', {
      name: /Last opp eventuell dokumentasjon for ditt nye navn/i,
    }).should('be.visible');
    cy.get(appFrontend.changeOfName.upload).selectFile('test/e2e/fixtures/test.pdf', { force: true });
    cy.get(appFrontend.changeOfName.uploadedTable).should('be.visible');
    cy.get(appFrontend.changeOfName.fileUploadSuccess).should('exist');
    cy.visualTesting('components:attachment');

    cy.findByRole('button', { name: 'Slett vedlegg' }).click();
    cy.findByRole('button', { name: 'Slett vedlegg' }).should('not.exist');
    cy.get('[role=alert]').should('not.exist');
  });

  it('is possible to download attachments that are uploaded', () => {
    cy.goto('changename');
    cy.intercept({ url: '**/instances/**/data?dataType=fileUpload-changename' }, (req) => {
      req.reply((res) => {
        res.setDelay(500);
      });
    }).as('uploadWithDelay');

    cy.findByRole('presentation', {
      name: /Last opp eventuell dokumentasjon for ditt nye navn/i,
    }).should('be.visible');
    cy.get(appFrontend.changeOfName.upload).selectFile('test/e2e/fixtures/test.pdf', { force: true });

    cy.get(appFrontend.changeOfName.uploadedTable).should('be.visible');
    cy.get(appFrontend.changeOfName.fileUploadSuccess).should('exist');

    cy.intercept({ url: '**/instances/**/data/**', method: 'GET' }).as('downloadAttachment');
    cy.get(appFrontend.changeOfName.downloadAttachment).click();
    cy.wait('@downloadAttachment');

    const downloadedFilename = `${Cypress.config('downloadsFolder')}/test.pdf`;
    cy.readFile(downloadedFilename, 'binary', { timeout: 10000 }).should((buffer) => expect(buffer?.length).equal(299));
  });

  it('is possible to upload attachments with tags', () => {
    cy.interceptLayout('Task_2', (component) => {
      if (component.id === 'newFirstName') {
        // TODO(Validation): Once it is possible to treat custom validations as required, this can be removed.
        (component as CompInputExternal).showValidations = [];
      }
    });
    cy.goto('changename');
    cy.intercept('PUT', '**/tags?*').as('saveTags');
    cy.intercept('POST', '**/instances/**/data/*').as('upload');
    cy.get(appFrontend.changeOfName.uploadWithTag.editWindow).should('not.exist');
    cy.get(appFrontend.changeOfName.uploadWithTag.uploadZone).selectFile('test/e2e/fixtures/test.pdf', { force: true });
    cy.wait('@upload');
    cy.get(appFrontend.changeOfName.uploadWithTag.editWindow).should('be.visible');
    cy.get(appFrontend.fieldValidation(appFrontend.changeOfName.uploadWithTag.uploadZone)).should('not.exist');
    cy.get(appFrontend.changeOfName.uploadWithTag.editWindow).findByText('Du må velge file type').should('not.exist');
    cy.dsReady(appFrontend.changeOfName.uploadWithTag.saveTag);
    cy.get(appFrontend.changeOfName.uploadWithTag.saveTag).click();
    cy.get(appFrontend.changeOfName.uploadWithTag.editWindow).findByText('Du må velge file type').should('be.visible');
    cy.dsSelect(appFrontend.changeOfName.uploadWithTag.tagsDropDown, 'Adresse');
    cy.get(appFrontend.changeOfName.uploadWithTag.editWindow).findByText('Du må velge file type').should('not.exist');
    cy.get(appFrontend.changeOfName.uploadWithTag.saveTag).click();
    cy.wait('@saveTags');
    cy.get(appFrontend.changeOfName.uploadWithTag.uploaded).then((table) => {
      cy.wrap(table).should('be.visible');
      cy.wrap(table).find('tbody').find('tr').should('have.length', 1);
      cy.wrap(table).find('tbody > tr > td').eq(2).should('have.text', 'Adresse');
      cy.wrap(table).find('tbody > tr > td').last().find('button').click();
    });
    cy.visualTesting('components:attachment-with-tags');
    cy.get(appFrontend.changeOfName.uploadWithTag.editWindow).find('button:contains("Slett")').click();
    cy.get(appFrontend.changeOfName.uploadWithTag.editWindow).should('not.exist');
  });

  it('is possible to download attachments with tags that are uploaded', () => {
    cy.goto('changename');
    cy.intercept('PUT', '**/tags?*').as('saveTags');
    cy.get(appFrontend.changeOfName.uploadWithTag.editWindow).should('not.exist');
    cy.get(appFrontend.changeOfName.uploadWithTag.uploadZone).selectFile('test/e2e/fixtures/test.pdf', {
      force: true,
    });
    cy.get(appFrontend.changeOfName.uploadWithTag.editWindow).should('be.visible');
    cy.get(appFrontend.changeOfName.uploadWithTag.tagsDropDown).should('not.be.disabled');
    cy.dsSelect(appFrontend.changeOfName.uploadWithTag.tagsDropDown, 'Adresse');
    cy.get(appFrontend.changeOfName.uploadWithTag.saveTag).click();
    cy.wait('@saveTags');

    cy.window().then((win) => {
      setTimeout(() => win.location.reload(), 1000);
    });

    cy.get(appFrontend.changeOfName.downloadAttachment).click();

    const downloadedFilename = `${Cypress.config('downloadsFolder')}/test.pdf`;

    cy.readFile(downloadedFilename, 'binary', { timeout: 10000 }).should((buffer) => expect(buffer.length).equal(299));
  });

  it('should implement delete confirmation for both file upload components and require user confirmation', () => {
    const components = [
      {
        type: 'FileUpload' as const,
        uploader: appFrontend.changeOfName.upload,
        shouldExist: appFrontend.changeOfName.uploadedTable,
      },
      {
        type: 'FileUpload' as const,
        uploader: appFrontend.changeOfName.uploadWithTag.uploadZone,
        shouldExist: appFrontend.changeOfName.uploadWithTag.editWindow,
      },
    ];
    cy.interceptLayout('Task_2', (component) => {
      for (const { type } of components) {
        if (component.type === type) {
          component.alertOnDelete = true;
        }
      }
    });
    cy.goto('changename');
    for (const { uploader, shouldExist } of components) {
      cy.get(uploader).selectFile('test/e2e/fixtures/test.pdf', { force: true });
      cy.get(appFrontend.changeOfName.fileUploadSuccess).should('exist');

      cy.findByRole('button', { name: 'Slett vedlegg' }).click();
      cy.findByRole('button', { name: 'Avbryt' }).click();
      cy.get(shouldExist).should('exist');

      cy.findByRole('button', { name: 'Slett vedlegg' }).click();
      cy.findByRole('button', { name: 'Ja, slett vedlegg' }).click({ force: true });
      cy.get(shouldExist).should('not.exist');
    }
  });

  it('minNumberOfAttachments should validate like required', () => {
    cy.interceptLayout('Task_2', (component) => {
      if (component.type === 'FileUpload') {
        component.minNumberOfAttachments = 1;
      }
    });
    cy.goto('changename');
    cy.get(appFrontend.changeOfName.newFirstName).type('Per');
    cy.get(appFrontend.errorReport).should('not.exist');
    cy.gotoNavPage('grid');
    cy.get(appFrontend.sendinButton).click();
    cy.get(appFrontend.errorReport).should('contain.text', 'For å fortsette må du laste opp 1 vedlegg');
    cy.gotoNavPage('form');
    cy.get(appFrontend.fieldValidation(appFrontend.changeOfName.upload)).should(
      'contain.text',
      'For å fortsette må du laste opp 1 vedlegg',
    );
    cy.get(appFrontend.fieldValidation(appFrontend.changeOfName.uploadWithTag.uploadZone)).should(
      'contain.text',
      'For å fortsette må du laste opp 1 vedlegg',
    );
  });

  it('is possible to navigate between pages using navigation bar', () => {
    cy.goto('changename');
    cy.get(appFrontend.navMenuButtons).should('have.length', 3);
    cy.navPage('form')
      .should('have.attr', 'aria-current', 'page')
      .and('have.css', 'background-color', 'rgb(2, 47, 81)');
    cy.navPage('summary').should('have.css', 'background-color', 'rgba(0, 0, 0, 0)');
    cy.gotoNavPage('summary');
    cy.navPage('form').should('not.have.attr', 'aria-current', 'page');
    cy.navPage('summary')
      .should('have.attr', 'aria-current', 'page')
      .and('have.css', 'background-color', 'rgb(2, 47, 81)');
    cy.get(appFrontend.changeOfName.summaryNameChanges).should('be.visible');

    cy.viewport('samsung-s10');
    cy.get('html.viewport-is-mobile').should('be.visible');

    cy.get(appFrontend.navMenu).should('not.exist');
    cy.get('[data-testid="NavigationBar"]').find('button:contains("form")').should('not.exist');
    cy.get('[data-testid="NavigationBar"]').find('button:contains("summary")').should('be.visible');

    cy.viewport('macbook-16');
    cy.get('html.viewport-is-mobile').should('not.exist');

    cy.changeLayout((component) => {
      if (component.type === 'NavigationBar') {
        component.compact = true;
      }
    });
    cy.get(appFrontend.navMenu).should('not.exist');
    cy.get('[data-testid="NavigationBar"]').find('button:contains("form")').should('not.exist');
    cy.get('[data-testid="NavigationBar"]').find('button:contains("summary")').should('be.visible');
  });

  it('address component fetches post place from zip code', () => {
    cy.goto('changename');

    cy.get(appFrontend.changeOfName.address.street_name).type('Sesame Street 1A');
    cy.get(appFrontend.changeOfName.address.street_name).blur();
    cy.get(appFrontend.changeOfName.address.zip_code).type('4609');
    cy.get(appFrontend.changeOfName.address.zip_code).blur();
    cy.get(appFrontend.changeOfName.address.post_place).should('have.value', 'KARDEMOMME BY');
  });

  it('should not be possible to check a readonly checkbox', () => {
    cy.interceptLayout('Task_2', (component) => {
      if (component.type === 'Checkboxes') {
        component.readOnly = true;
      }
    });

    cy.goto('changename');
    cy.findByRole('textbox', { name: newFirstNameNb }).type('Per');
    cy.findByRole('textbox', { name: newFirstNameNb }).blur();
    cy.findAllByRole('checkbox').should('have.attr', 'readonly');

    cy.findByRole('checkbox', { name: confirmChangeOfName }).should('not.be.checked');
    cy.findByRole('checkbox', { name: confirmChangeOfName }).check();
    cy.findByRole('checkbox', { name: confirmChangeOfName }).should('not.be.checked');
  });

  it('should not be possible to check a readonly radio button', () => {
    cy.interceptLayout('Task_2', (component) => {
      if (component.type === 'RadioButtons') {
        component.readOnly = true;
      }
    });

    cy.goto('changename');
    cy.findByRole('textbox', { name: newFirstNameNb }).type('Per');
    cy.findByRole('textbox', { name: newFirstNameNb }).blur();
    cy.findByRole('checkbox', { name: confirmChangeOfName }).check();

    cy.findAllByRole('radio').should('have.attr', 'readonly');
    cy.findByRole('radio', { name: /slektskap/i }).should('be.checked');
    cy.findByRole('radio', { name: /gårdsbruk/i }).check();
    cy.findByRole('radio', { name: /slektskap/i }).should('be.checked');
  });

  it('should be possible to set all elements as readonly and snapshot', () => {
    const uploaders = ['fileUpload-changename', 'fileUploadWithTags-changename'];
    const summaries = uploaders.map((id) => `[data-componentid="readonly-summary-${id}"]`);
    cy.interceptLayout(
      'Task_2',
      (component) => {
        const formTypes: CompExternal['type'][] = [
          'Address',
          'Checkboxes',
          'Datepicker',
          'Dropdown',
          'FileUpload',
          'Input',
          'RadioButtons',
          'TextArea',
          'MultipleSelect',
        ];
        if (component.type === 'FileUpload') {
          component.displayMode = component.id === uploaders[0] ? 'simple' : 'list';
        }
        if (component.id === 'confirmChangeName' && component.type === 'Checkboxes') {
          component.readOnly = [
            'or',
            ['equals', ['component', 'newMiddleName'], 'checkbox_readOnly'],
            ['equals', ['component', 'newMiddleName'], 'all_readOnly'],
          ];
        } else if (component.id === 'reason' && component.type === 'RadioButtons') {
          component.readOnly = [
            'or',
            ['equals', ['component', 'newMiddleName'], 'radio_readOnly'],
            ['equals', ['component', 'newMiddleName'], 'all_readOnly'],
          ];
        } else if (formTypes.includes(component.type)) {
          // eslint-disable-next-line @typescript-eslint/no-explicit-any
          (component as any).readOnly = ['equals', ['component', 'newMiddleName'], 'all_readOnly'];
        }
      },
      (layouts) => {
        layouts.form.data.layout.push(
          ...uploaders.map((id) => ({
            id: `readonly-summary-${id}`,
            type: 'Summary2' as const,
            target: { type: 'component' as const, id },
          })),
        );
      },
    );
    cy.goto('changename');

    cy.findByRole('textbox', { name: newFirstNameNb }).type('Per');
    cy.findByRole('checkbox', { name: confirmChangeOfName }).check();

    cy.get(appFrontend.changeOfName.upload).selectFile('test/e2e/fixtures/test.pdf', { force: true });
    cy.get('[data-componentid="fileUpload-changename"]')
      .findByRole('button', { name: 'Slett vedlegg' })
      .should('be.visible');
    cy.get(appFrontend.changeOfName.uploadWithTag.uploadZone).selectFile('test/e2e/fixtures/test.pdf', { force: true });
    cy.dsSelect(appFrontend.changeOfName.uploadWithTag.tagsDropDown, 'Adresse');
    cy.get(appFrontend.changeOfName.uploadWithTag.saveTag).click();
    cy.get('[data-componentid="fileUploadWithTags-changename"]').findByRole('button', { name: 'Rediger' }).click();
    cy.get(appFrontend.changeOfName.uploadWithTag.editWindow).should('be.visible');
    cy.waitUntilSaved();
    for (const summary of summaries) {
      cy.get(summary).findByRole('button', { name: 'Endre' }).should('be.visible');
    }

    // Make all components on the page readOnly, and snapshot the effect
    cy.findByRole('textbox', { name: newMiddleNameNb }).clear();
    cy.findByRole('textbox', { name: newMiddleNameNb }).type('all_readOnly');
    cy.findByRole('checkbox', {
      name: /ja, jeg bekrefter at navnet er riktig og slik jeg ønsker det/i,
    }).should('have.attr', 'readonly');
    cy.get(appFrontend.changeOfName.reasons).find('input').should('have.attr', 'readonly');
    for (const id of uploaders) {
      cy.get(`[data-componentid="${id}"]`).within(() => {
        cy.contains('Vedleggene kan ikke endres.').should('be.visible');
        cy.get('input[type="file"]').should('not.exist');
        cy.findByRole('button', { name: 'Legg til flere vedlegg' }).should('not.exist');
        cy.findAllByRole('button', { name: /Slett vedlegg|Rediger/ }).should('not.exist');
        cy.findByRole('combobox').should('not.exist');
        cy.get('button[id^="attachment-save-tag-button"]').should('not.exist');
        cy.findByRole('columnheader', { name: /Slett|Rediger/ }).should('not.exist');
        cy.findByRole('link', { name: /test/ })
          .should('be.visible')
          .invoke('attr', 'href')
          .then((href) => {
            cy.request({ url: href!, encoding: 'binary' }).its('body').should('have.length', 299);
          });
      });
    }
    cy.get('[data-componentid="fileUploadWithTags-changename"]').should('contain.text', 'Adresse');
    for (const summary of summaries) {
      cy.get(summary).should('contain.text', 'test');
      cy.get(summary).findByRole('button', { name: 'Endre' }).should('not.exist');
    }
    cy.visualTesting('components:read-only');
  });

  it('description and helptext for components and options in radio and checkboxes', () => {
    cy.interceptLayout('Task_2', (component) => {
      if (component.type === 'RadioButtons' && component.id === 'reason') {
        component.textResourceBindings!.help = 'Denne står på reason-komponenten';
      }
      if (component.type === 'Checkboxes' && component.id === 'confirmChangeName') {
        component.textResourceBindings!.help = 'Denne står på confirmChangeName-komponenten';
      }
    });
    cy.goto('changename');
    cy.get(appFrontend.changeOfName.newFirstName).type('Per');
    cy.get(appFrontend.changeOfName.newFirstName).blur();
    cy.findByRole('tab', { name: newLastNameNb }).click();

    cy.get(appFrontend.changeOfName.newLastName).type('Hansen');
    cy.get(appFrontend.changeOfName.newLastName).blur();

    cy.get(appFrontend.changeOfName.confirmChangeName).findByText('Dette er en beskrivelse.').should('be.visible');
    cy.get(appFrontend.helpText.alertOpen).should('have.length', 0);
    cy.get(appFrontend.changeOfName.confirmChangeName).findAllByRole('button').should('have.length', 2);
    cy.get(appFrontend.changeOfName.confirmChangeName).findAllByRole('button').eq(0).click();
    cy.get(appFrontend.helpText.alertOpen).should('have.length', 1);
    cy.get(appFrontend.helpText.alertOpen).should('contain.text', 'Denne står på confirmChangeName-komponenten');
    cy.get(appFrontend.helpText.alertOpen)
      .find('span')
      .should((helpText) => expect(helpText).to.have.css('font-weight', '400'));
    cy.get(appFrontend.changeOfName.confirmChangeName).findAllByRole('button').eq(1).click();
    cy.get(appFrontend.helpText.alertOpen).should('have.length', 1);
    cy.get(appFrontend.helpText.alertOpen).should('contain.text', 'Dette er en hjelpetekst');
    cy.get(appFrontend.helpText.alertOpen)
      .find('span')
      .should((helpText) => expect(helpText).to.have.css('font-weight', '400'));

    cy.get(appFrontend.changeOfName.confirmChangeName).find('label').click();
    cy.get(appFrontend.helpText.alertOpen).should('have.length', 0);

    cy.get(appFrontend.changeOfName.reasons).findByText('Dette er en beskrivelse.').should('be.visible');
    cy.get(appFrontend.changeOfName.reasons).findAllByRole('button').eq(0).click();
    cy.get(appFrontend.helpText.alertOpen).should('have.length', 1);
    cy.get(appFrontend.helpText.alertOpen).should('contain.text', 'Denne står på reason-komponenten');
    cy.get(appFrontend.helpText.alertOpen)
      .find('span')
      .should((helpText) => expect(helpText).to.have.css('font-weight', '400'));
    cy.get(appFrontend.changeOfName.reasons).findAllByRole('button').eq(1).click();
    cy.get(appFrontend.helpText.alertOpen).should('have.length', 1);
    cy.get(appFrontend.helpText.alertOpen).should('contain.text', 'Dette er en hjelpetekst');
    cy.get(appFrontend.helpText.alertOpen)
      .find('span')
      .should((helpText) => expect(helpText).to.have.css('font-weight', '400'));
  });

  it('should display alert on changing radio button', () => {
    cy.interceptLayout('Task_2', (component) => {
      if (component.id === 'reason' && component.type === 'RadioButtons') {
        component.alertOnChange = true;
        component.preselectedOptionIndex = undefined;
      }
    });

    cy.goto('changename');
    cy.get(appFrontend.changeOfName.newFirstName).type('Per');
    cy.get(appFrontend.changeOfName.newFirstName).blur();
    cy.findByRole('checkbox', { name: confirmChangeOfName }).check();

    cy.findByRole('radio', { name: /Slektskap/ }).should('not.be.checked');
    cy.findByRole('radio', { name: /Slektskap/ }).check();
    cy.findByRole('radio', { name: /Slektskap/ }).should('be.checked');

    cy.findByRole('radio', { name: /Gårdsbruk/ }).check();
    //makes sure that textresources from active radiobutton are displayed in the alert dialog
    cy.get(appFrontend.confirmPopover).should('contain.text', 'Er du sikker på at du vil endre fra Slektskap?');
    cy.findByRole('button', { name: /Avbryt/ }).click();
    cy.findByRole('radio', { name: /Slektskap/ }).should('be.checked');

    cy.findByRole('radio', { name: /Gårdsbruk/ }).check();
    cy.findByRole('button', { name: /Bekreft/ }).click();
    cy.findByRole('radio', { name: /Gårdsbruk/ }).should('be.checked');
  });

  it('should display alert on changing dropdown', () => {
    cy.interceptLayout('Task_2', (component) => {
      if (component.id === 'sources' && component.type === 'Dropdown') {
        component.alertOnChange = true;
      }
    });

    cy.goto('changename');
    cy.waitForLoad();
    cy.get(appFrontend.changeOfName.sources).should('have.value', 'Altinn');

    cy.get(appFrontend.changeOfName.sources).click();
    cy.findByRole('option', { name: /digitaliseringsdirektoratet/i }).click();
    cy.get(appFrontend.confirmPopover).should(
      'contain.text',
      'Er du sikker på at du vil endre til Digitaliseringsdirektoratet?',
    );
    cy.findByRole('button', { name: /Avbryt/ }).click();
    cy.get(appFrontend.changeOfName.sources).should('have.value', 'Altinn');

    cy.get(appFrontend.confirmPopover).should('not.exist');
    cy.get(appFrontend.changeOfName.sources).click();
    cy.findByRole('option', { name: /digitaliseringsdirektoratet/i }).click();
    cy.get(appFrontend.confirmPopover).should(
      'contain.text',
      'Er du sikker på at du vil endre til Digitaliseringsdirektoratet?',
    );
    cy.findByRole('button', { name: /Bekreft/ }).click();
    cy.get(appFrontend.changeOfName.sources).should('have.value', 'Digitaliseringsdirektoratet');
  });

  it('should display alert on changing multiple-select', () => {
    cy.interceptLayout('Task_2', (component) => {
      if (component.id === 'colorsCheckboxes' && component.type === 'Checkboxes') {
        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        (component as any).type = 'MultipleSelect';
        component.alertOnChange = true;
      }
    });

    cy.gotoHiddenPage('label-data-bindings');

    cy.get('#form-content-colorsCheckboxes').click();

    cy.get('u-option[label="Blå"][aria-selected="false"]').click();
    cy.get('u-option[label="Blå"][aria-selected="true"]').should('exist');
    cy.get('u-option[label="Cyan"][aria-selected="false"]').click();
    cy.get('u-option[label="Cyan"][aria-selected="true"]').should('exist');
    cy.get('u-option[label="Grønn"][aria-selected="false"]').click();
    cy.get('u-option[label="Grønn"][aria-selected="true"]').should('exist');
    cy.get('u-option[label="Gul"][aria-selected="false"]').click();
    cy.get('u-option[label="Gul"][aria-selected="true"]').should('exist');

    cy.findByRole('option', {
      name: /Grønn,/i,
    }).click('right', { force: true });
    cy.get(appFrontend.confirmPopover).should('contain.text', 'Er du sikker på at du vil slette Grønn?');
    cy.findByRole('button', { name: /Avbryt/ }).click();
    cy.findByRole('option', {
      name: /Grønn,/i,
    }).should('exist');

    cy.findByRole('option', {
      name: /Gul,/i,
    }).click('right', { force: true });
    cy.get(appFrontend.confirmPopover).should('contain.text', 'Er du sikker på at du vil slette Gul?');
    cy.findByRole('button', { name: /Bekreft/ }).click();
    cy.findByRole('option', {
      name: /Gul,/i,
    }).should('not.exist');
  });

  it('should display alert when unchecking checkbox', () => {
    cy.interceptLayout('Task_2', (component) => {
      if (component.id === 'confirmChangeName' && component.type === 'Checkboxes') {
        component.alertOnChange = true;
      }
    });

    cy.goto('changename');
    cy.get(appFrontend.changeOfName.newFirstName).type('Per');
    cy.get(appFrontend.changeOfName.newFirstName).blur();
    cy.get(appFrontend.changeOfName.confirmChangeName).find('label').click();
    cy.get(appFrontend.changeOfName.confirmChangeName).find('label').click();
    cy.findByRole('button', { name: /Avbryt/ }).click();
    cy.get(appFrontend.changeOfName.reasons).should('be.visible');
    cy.get(appFrontend.changeOfName.confirmChangeName).find('label').click();
    cy.findByRole('button', { name: /Bekreft/ }).click();
    cy.get(appFrontend.changeOfName.reasons).should('not.exist');
  });

  it('retains focus when checking focused checkbox that has alert on uncheck', () => {
    cy.interceptLayout('Task_2', (component) => {
      if (component.id === 'confirmChangeName' && component.type === 'Checkboxes') {
        component.alertOnChange = true;
      }
    });

    cy.goto('changename');
    cy.get(appFrontend.changeOfName.newFirstName).type('Per');
    cy.get(appFrontend.changeOfName.newFirstName).blur();

    cy.get(appFrontend.changeOfName.confirmChangeName).find('input').focus();
    cy.get(appFrontend.changeOfName.confirmChangeName).find('input').click();
    cy.get(appFrontend.changeOfName.confirmChangeName).find('input').should('be.checked');
    cy.get(appFrontend.changeOfName.confirmChangeName).find('input').should('have.focus');
  });

  it('should display alert unchecking checkbox in checkbox group', () => {
    cy.interceptLayout('Task_2', (component) => {
      if (component.id === 'innhentet-studie' && component.type === 'Checkboxes') {
        component.alertOnChange = true;
      }
    });

    cy.goto('changename');
    cy.gotoNavPage('grid');
    // dialog pops up when unchecking a checkbox
    cy.findAllByRole('checkbox', { name: /Ja/ }).first().click();
    cy.findAllByRole('checkbox', { name: /Ja/ }).first().click();
    //Make sure that the alert popover for only one checkbox is displayed, if several dialogs are displayed, the test will fail
    cy.get(appFrontend.confirmPopover);
  });

  it('should render components as summary', () => {
    cy.goto('changename');
    cy.get(appFrontend.changeOfName.newFirstName).type('Per');
    cy.get(appFrontend.changeOfName.newFirstName).blur();

    cy.findByRole('tab', { name: newLastNameNb }).click();

    cy.get(appFrontend.changeOfName.newLastName).type('Hansen');
    cy.get(appFrontend.changeOfName.newLastName).blur();

    cy.findByRole('tab', { name: newMiddleNameNb }).click();

    cy.get(appFrontend.changeOfName.newMiddleName).type('Larsen');
    cy.get(appFrontend.changeOfName.newMiddleName).blur();

    cy.get(appFrontend.changeOfName.address.street_name).type('Testveien 1');
    cy.get(appFrontend.changeOfName.address.street_name).blur();

    cy.get(appFrontend.changeOfName.componentSummary).contains('Per');
    cy.get(appFrontend.changeOfName.componentSummary).contains('Larsen');
    cy.get(appFrontend.changeOfName.componentSummary).contains('Hansen');
    cy.get(appFrontend.changeOfName.componentSummary).contains('Testveien 1');
  });

  it('button group with navigation, printbutton', () => {
    cy.goto('changename');
    cy.get(appFrontend.changeOfName.newFirstName).type('Per');
    cy.get(appFrontend.changeOfName.newFirstName).blur();

    cy.findByRole('tab', { name: newLastNameNb }).click();

    cy.get(appFrontend.changeOfName.newLastName).type('Hansen');
    cy.get(appFrontend.changeOfName.newLastName).blur();
    cy.get(appFrontend.changeOfName.confirmChangeName).find('label').click();

    cy.get('#form-content-button-group1').within(() => {
      cy.get(appFrontend.printButton).should('be.visible');
      cy.findByRole('button', { name: /Neste/ }).should('be.visible');
    });

    // Check that the buttons are moved inside the error paper
    cy.findByRole('button', { name: /Neste/ }).click();
    cy.get(appFrontend.errorReport).within(() => {
      cy.get('#form-content-button-group1').within(() => {
        cy.get(appFrontend.printButton).should('be.visible');
        cy.findByRole('button', { name: /Neste/ }).should('be.visible');
      });
    });
  });

  [4, 5].forEach((maxLength) => {
    it(`should countdown remaining letters of ${maxLength} and display validation`, () => {
      cy.interceptLayout('Task_2', (component) => {
        if (component.type === 'Input' && component.id === 'newFirstName') {
          component.maxLength = maxLength;
        }
      });

      cy.goto('changename');
      cy.get('#form-content-newFirstName').find(`[data-label="Du har ${maxLength} tegn igjen"]`).should('be.visible');
      cy.get(appFrontend.changeOfName.newFirstName).type('Per');
      cy.get('#form-content-newFirstName')
        .find(`[data-label="Du har ${maxLength - 3} tegn igjen"]`)
        .should('be.visible');
      cy.get(appFrontend.changeOfName.newFirstName).type('r');
      cy.get('#form-content-newFirstName')
        .find(`[data-label="Du har ${maxLength - 4} tegn igjen"]`)
        .should('be.visible');
      cy.get(appFrontend.changeOfName.newFirstName).type('rrr');
      cy.get('#form-content-newFirstName')
        .find(`[data-label="Du har overskredet maks antall tegn med ${7 - maxLength}"]`)
        .should('be.visible');

      // Display data model validation below component if maxLength in layout and datamodel is different
      if (maxLength !== 4) {
        cy.get('#form-content-newFirstName').should('contain', 'Bruk 4 eller færre tegn');
      } else {
        cy.get('#form-content-newFirstName').should('not.contain', 'Bruk 4 eller færre tegn');
      }
      cy.get(appFrontend.errorReport).should('not.exist');
      cy.get(appFrontend.changeOfName.newFirstName).type('a');
      cy.get(appFrontend.changeOfName.confirmChangeName)
        .findByRole('checkbox', { name: /Ja[a-z, ]*/ })
        .check();
      cy.findByRole('button', { name: /Neste/ }).click();
      cy.get(appFrontend.errorReport).should('be.visible');
      cy.get(appFrontend.errorReport).should('contain.text', 'Bruk 4 eller færre tegn');
    });
  });

  it('should remember values after refreshing', () => {
    cy.goto('changename');
    cy.get(appFrontend.changeOfName.dateOfEffect).should('have.value', '');
    cy.fillOut('changename');
    cy.gotoNavPage('form');

    cy.dsSelect(appFrontend.changeOfName.sources, 'Digitaliseringsdirektoratet');
    cy.dsSelect(appFrontend.changeOfName.reference, 'Sophie Salt');
    cy.dsSelect(appFrontend.changeOfName.reference2, 'Dole');
    cy.reloadAndWait();

    cy.get(appFrontend.changeOfName.newFirstName).should('have.value', 'a');
    cy.findByRole('tab', { name: newLastNameNb }).click();
    cy.get(appFrontend.changeOfName.newLastName).should('have.value', 'a');
    cy.get(appFrontend.changeOfName.confirmChangeName).find('input').should('be.checked');
    cy.get(appFrontend.changeOfName.reasonRelationship).should('have.value', 'test');
    cy.get(appFrontend.changeOfName.dateOfEffect).should('not.have.value', '');
    cy.get('#form-content-fileUpload-changename').find('td').first().should('contain.text', 'test.pdf');

    cy.get(appFrontend.changeOfName.sources).should('have.value', 'Digitaliseringsdirektoratet');
    cy.get(appFrontend.changeOfName.reference).should('have.value', 'Sophie Salt');
    cy.get(appFrontend.changeOfName.reference2).should('have.value', 'Dole');
  });

  it('should be possible to change language back and forth and reflect the change in the UI', () => {
    // The app's ProcessDataRead writes the language it was called with to LanguageFromProcessDataRead. Every
    // bootstrap is intercepted, as changing the language fetches it again.
    const languageFromProcessDataRead = 'Language from ProcessDataRead';
    cy.interceptLayout(
      'Task_2',
      undefined,
      (layouts) => {
        layouts.form!.data.layout.push({
          id: 'languageFromProcessDataRead',
          type: 'Input',
          readOnly: true,
          textResourceBindings: { title: languageFromProcessDataRead },
          dataModelBindings: {
            simpleBinding: { field: 'LanguageFromProcessDataRead', dataType: 'ServiceModel-test' },
          },
        });
      },
      {},
    );
    cy.goto('changename');
    cy.waitUntilSaved();
    cy.findByRole('textbox', { name: languageFromProcessDataRead }).should('have.value', 'nb');

    let saveStarted = false;
    let saveFinished = false;
    let releaseSave = () => {};
    cy.intercept({ method: 'PATCH', url: '**/instances/**/data?*', times: 1 }, (req) => {
      saveStarted = true;
      req.on('after:response', () => {
        saveFinished = true;
      });
      // Keep a real save outstanding while selecting a language. The timeout also releases it if an assertion fails.
      return new Cypress.Promise<void>((resolve) => {
        const timeout = setTimeout(resolve, 10000);
        releaseSave = () => {
          clearTimeout(timeout);
          resolve();
        };
      }).then(() => req.continue());
    });
    cy.intercept({ method: 'GET', url: '**/bootstrap-form/Task_2?language=en', times: 1 }, () => {
      // Not continuing here lets interceptLayout() add the field to this bootstrap too.
      expect(saveFinished, 'save completed before language bootstrap').to.equal(true);
    }).as('englishBootstrap');

    cy.findByRole('textbox', { name: newFirstNameNb }).type('Per');
    cy.findByRole('textbox', { name: newFirstNameNb }).blur();
    cy.wrap(null).should(() => expect(saveStarted).to.equal(true));
    cy.findByRole('textbox', { name: /new first name/i }).should('not.exist');
    cy.findByRole('button', { name: 'Språkvalg' }).click();
    cy.findByRole('menuitemradio', { name: 'Engelsk' }).click();
    // Changes made while the first save is pending must also survive the language switch.
    cy.findByRole('textbox', { name: newFirstNameNb }).clear();
    cy.findByRole('textbox', { name: newFirstNameNb }).type('Ada');
    cy.findByRole('textbox', { name: newFirstNameNb }).blur();
    cy.then(() => {
      expect(saveFinished, 'save still outstanding while editing and selecting a language').to.equal(false);
      releaseSave();
    });
    cy.wait('@englishBootstrap').its('response.statusCode').should('equal', 200);
    cy.findByRole('textbox', { name: newFirstNameNb }).should('not.exist');
    cy.findByRole('textbox', { name: /new first name/i }).should('have.value', 'Ada');
    cy.findByRole('textbox', { name: languageFromProcessDataRead }).should('have.value', 'en');
    changeToLang('nb');
    cy.findByRole('textbox', { name: newFirstNameNb }).should('have.value', 'Ada');
    cy.findByRole('textbox', { name: languageFromProcessDataRead }).should('have.value', 'nb');
    cy.findByRole('textbox', { name: /new first name/i }).should('not.exist');
    cy.reloadAndWait();
    cy.findByRole('textbox', { name: newFirstNameNb }).should('have.value', 'Ada');
  });

  interface Field {
    targets: string[];
    suffix: string;
  }

  interface TestNumber {
    number: string; // The number we type in
    withoutTrailing?: string; // The number as it should appear in the string-formatted field, if different from the number we typed
    withoutLeading?: string; // The number as it should appear in the string-formatted field, if different from the number we typed
    formatted: string; // The number as it should appear in the number-formatted field
    invalidFor: string[]; // Which types the number should be invalid for
    afterBlur?: string; // The number as it should appear after blurring the field
  }

  it('number conversion in regular form fields and number-formatted fields', () => {
    cy.gotoHiddenPage('numeric-fields');
    cy.get(appFrontend.errorReport).should('not.exist');

    const fields: { [key: string]: Field } = {
      decimal: { targets: ['#decimalAsNumber', '#decimalAsString'], suffix: ' flis' },
      int32: { targets: ['#int32AsNumber', '#int32AsString'], suffix: ' ganger' },
      int64: { targets: ['#int64AsNumber', '#int64AsString'], suffix: ' ganger' },
      int16: { targets: ['#int16AsNumber', '#int16AsString'], suffix: ' stikk' },
    };

    const testNumbers: TestNumber[] = [
      {
        number: '123.00',
        formatted: '123,00',
        invalidFor: ['int32', 'int16', 'int64'],
        withoutTrailing: '123',
        afterBlur: '123', // This is a special case, as redundant zeroes after will be removed on blur
      },
      { number: '123', formatted: '123', invalidFor: [] },
      { number: '123.456', formatted: '123,456', invalidFor: ['int32', 'int16', 'int64'] },
      { number: '0', formatted: '0', invalidFor: [] },
      { number: '-123', formatted: '-123', invalidFor: [] },
      { number: '-123.456', formatted: '-123,456', invalidFor: ['int32', 'int16', 'int64'] },
      { number: '123456', formatted: '123 456', invalidFor: ['int16'] },
      { number: '12345678901', formatted: '12 345 678 901', invalidFor: ['int16', 'int32'] },
      {
        number: '123456789012345678901',
        formatted: '123 456 789 012 345 678 901',
        invalidFor: ['int16', 'int32', 'int64', 'decimal'],
      },
      { number: '123456789012.345', formatted: '123 456 789 012,345', invalidFor: ['int16', 'int32', 'int64'] },
      {
        number: '123.4560',
        withoutTrailing: '123.456',
        formatted: '123,4560',
        invalidFor: ['int32', 'int16', 'int64'],
      },
      {
        number: '123.456000',
        withoutTrailing: '123.456',
        formatted: '123,456000',
        invalidFor: ['int32', 'int16', 'int64'],
      },
      { number: '000123', withoutLeading: '123', formatted: '123', invalidFor: [] },
      { number: '01', withoutLeading: '1', formatted: '1', invalidFor: [] },
      {
        number: '01.23',
        withoutLeading: '1.23',
        formatted: '1,23',
        invalidFor: ['int32', 'int16', 'int64'],
      },
    ];

    // Initialize the fields in the form data by typing 0 into the first field. this should create
    // the object in the data model and initialize the rest of the fields to 0.
    cy.get('#decimalAsNumber').type('0');
    cy.get('#decimalAsNumber').should('have.value', '0 flis');
    cy.get('#decimalAsString').should('have.value', '0');
    cy.get('#int32AsString').should('have.value', '0');
    cy.get('#int32AsNumber').should('have.value', '0 ganger');
    cy.get('#int64AsString').should('have.value', '0');
    cy.get('#int64AsNumber').should('have.value', '0 ganger');
    cy.get('#int16AsString').should('have.value', '0');
    cy.get('#int16AsNumber').should('have.value', '0 stikk');

    for (const { number, withoutTrailing, withoutLeading, formatted, invalidFor, afterBlur } of testNumbers) {
      for (const [type, value] of Object.entries(fields)) {
        const { targets, suffix } = value;
        const [asNumber, asString] = targets;
        const isValid = !invalidFor.includes(type);

        // Type into the number-formatted field
        cy.get(asNumber).type(`{selectall}${number}`);
        cy.get(asNumber).should('have.value', formatted + suffix);
        cy.get(asNumber).blur();
        cy.get(asNumber).should('have.value', (afterBlur && isValid ? afterBlur : formatted) + suffix);

        // Test that the string-formatted field is updated correctly
        if (isValid) {
          cy.get(asString).should('have.value', withoutTrailing ?? withoutLeading ?? number);
          cy.get(`[data-validation="${asNumber.substring(1)}"]`).should('not.exist');
        } else {
          // react-number-format removes leading zeroes for invalid numbers, but keeps trailing zeroes
          cy.get(asString).should('have.value', withoutLeading ?? number);
          cy.get(`[data-validation="${asNumber.substring(1)}"]`).should('contain.text', 'Feil format eller verdi');
        }
      }

      for (const type of invalidFor) {
        // Validation messages are only shown for the first target of each type
        const target = fields[type].targets[0];
        cy.get(`[data-validation="${target.substring(1)}"]`).should('contain.text', 'Feil format eller verdi');
      }
      for (const [type, { targets }] of Object.entries(fields)) {
        if (!invalidFor.includes(type)) {
          cy.get(`[data-validation="${targets[0].substring(1)}"]`).should('not.exist');
        }
      }
    }
  });

  it('Map component with simpleBinding', function () {
    cy.fixture('map-tile.png', 'base64').then((data) => {
      cy.interceptLayout('Task_2', (component) => {
        if (component.type === 'Map' && component.id === 'map') {
          component.layers = [
            {
              url: `data:image/png;base64,${data}`,
              attribution: '&copy; <a href="about:blank">Team Apps</a>',
            },
          ];
          delete component.dataModelBindings.geometries;
        }

        if (component.type === 'Input' && component.id === 'map-location') {
          component.hidden = false;
        }
      });
    });

    cy.gotoHiddenPage('map');

    cy.get(component('map')).should('contain.text', 'Ingen lokasjon valgt');
    cy.get(component('mapSummary')).should('contain.text', 'Du har ikke lagt inn informasjon her');

    cy.findByTestId(/^map-container/).click();

    cy.get(component('map')).findByAltText('Marker').should('be.visible');
    cy.get(component('map'))
      .findByText(/Valgt lokasjon: 59(\.\d{1,6})?° nord, 10(\.\d{1,6})?° øst/)
      .invoke('text')
      .as('firstLocation');

    cy.get(component('mapSummary')).findByAltText('Marker').should('be.visible');
    cy.get(component('mapSummary'))
      .findByText(/Valgt lokasjon: 59(\.\d{1,6})?° nord, 10(\.\d{1,6})?° øst/)
      .invoke('text')
      .then((text) => {
        expect(text).to.eq(this.firstLocation);
      });

    cy.get(component('mapValue'))
      .findByText(/59(\.\d{1,6})?, 10(\.\d{1,6})?/)
      .invoke('text')
      .as('firstLocationRaw');

    // Wait for aliases to be set before we continue
    cy.get('@firstLocation').should('not.be.empty');
    cy.get('@firstLocationRaw').should('not.be.empty');

    // Click somewhere else on the map to set another location
    cy.get(component('map')).click(300, 300);

    cy.get(component('map')).findByAltText('Marker').should('be.visible');
    cy.get(component('map'))
      .findByText(/Valgt lokasjon: (\d+\.\d{1,6})?° nord, (\d+\.\d{1,6})?° øst/)
      .invoke('text')
      .as('secondLocation');

    cy.get(component('mapSummary'))
      .findByText(/Valgt lokasjon: (\d+\.\d{1,6})?° nord, (\d+\.\d{1,6})?° øst/)
      .should((el) => {
        expect(el.text()).to.eq(this.secondLocation);
        expect(el.text()).not.to.eq(this.firstLocation);
      });

    cy.get(component('mapValue'))
      .findByText(/(\d+\.\d{1,6})?, (\d+\.\d{1,6})?/)
      .should((el) => {
        expect(el.text()).not.to.eq(this.firstLocationRaw);
      });

    // Set exact location so snapshot is consistent
    cy.findByRole('textbox', { name: /eksakt lokasjon/i }).clear();
    cy.findByRole('textbox', { name: /eksakt lokasjon/i }).type('59.930803,10.801246');
    cy.waitUntilSaved();

    // Force the map component to remount to skip the zoom animation
    cy.gotoNavPage('form');
    cy.get(appFrontend.changeOfName.newFirstName).should('be.visible'); // Making sure the page is loaded
    cy.gotoNavPage('map');
    cy.get(component('map')).should('be.visible');

    // Make sure tiles are not faded before taking the snapshot
    cy.get('.leaflet-tile').each((tile) =>
      cy.wrap(tile).should('have.class', 'leaflet-tile-loaded').and('have.css', 'opacity', '1'),
    );

    cy.visualTesting('components:map-simpleBinding');
  });

  it('Map component with geometries should center the map around the geometries', () => {
    cy.fixture('map-tile.png', 'base64').then((data) => {
      cy.interceptLayout('Task_2', (component) => {
        if (component.type === 'Map' && component.id === 'map') {
          component.layers = [
            {
              url: `data:image/png;base64,${data}`,
              attribution: '&copy; <a href="about:blank">Team Apps</a>',
            },
          ];
          delete component.dataModelBindings.simpleBinding;
        }
      });
    });

    cy.gotoHiddenPage('map');

    // prettier-ignore
    {
    cy.get(component('map')).findByRole('tooltip', { name: /hankabakken 1/i }).should('be.visible');
    cy.get(component('map')).findByRole('tooltip', { name: /hankabakken 2/i }).should('be.visible');
    cy.get(component('map')).findByRole('tooltip', { name: /hankabakken 3/i }).should('be.visible');
    cy.get(component('map')).findByRole('tooltip', { name: /hankabakken 4/i }).should('be.visible');
    cy.get(component('map')).findByRole('tooltip', { name: /hankabakken 5/i }).should('be.visible');
    cy.get(component('map')).findByRole('tooltip', { name: /hankabakken 6/i }).should('be.visible');
    cy.get(component('map')).findByRole('tooltip', { name: /hankabakken 7/i }).should('be.visible');
    cy.get(component('map')).findByRole('tooltip', { name: /hankabakken 8/i }).should('be.visible');

    cy.get(component('map')).findByRole('img', { description: /hankabakken 6/i }).should('be.visible');
    cy.get(component('map')).findByRole('img', { description: /hankabakken 7/i }).should('be.visible');
    cy.get(component('map')).findByRole('img', { description: /hankabakken 8/i }).should('be.visible');
    }

    cy.get(component('mapSummary')).should('not.contain.text', 'Du har ikke lagt inn informasjon her');

    // prettier-ignore
    {
    cy.get(component('mapSummary')).findByRole('tooltip', { name: /hankabakken 1/i }).should('be.visible');
    cy.get(component('mapSummary')).findByRole('tooltip', { name: /hankabakken 2/i }).should('be.visible');
    cy.get(component('mapSummary')).findByRole('tooltip', { name: /hankabakken 3/i }).should('be.visible');
    cy.get(component('mapSummary')).findByRole('tooltip', { name: /hankabakken 4/i }).should('be.visible');
    cy.get(component('mapSummary')).findByRole('tooltip', { name: /hankabakken 5/i }).should('be.visible');
    cy.get(component('mapSummary')).findByRole('tooltip', { name: /hankabakken 6/i }).should('be.visible');
    cy.get(component('mapSummary')).findByRole('tooltip', { name: /hankabakken 7/i }).should('be.visible');
    cy.get(component('mapSummary')).findByRole('tooltip', { name: /hankabakken 8/i }).should('be.visible');

    cy.get(component('mapSummary')).findByRole('img', { description: /hankabakken 6/i }).should('be.visible');
    cy.get(component('mapSummary')).findByRole('img', { description: /hankabakken 7/i }).should('be.visible');
    cy.get(component('mapSummary')).findByRole('img', { description: /hankabakken 8/i }).should('be.visible');
    }

    cy.findByRole('checkbox', { name: /hankabakken 2/i }).uncheck();
    cy.findByRole('checkbox', { name: /hankabakken 4/i }).uncheck();
    cy.findByRole('checkbox', { name: /hankabakken 7/i }).uncheck();
    cy.findByRole('checkbox', { name: /hankabakken 8/i }).uncheck();
    cy.waitUntilSaved();

    // prettier-ignore
    {
    cy.get(component('map')).findByRole('tooltip', { name: /hankabakken 1/i }).should('be.visible');
    cy.get(component('map')).findByRole('tooltip', { name: /hankabakken 2/i }).should('not.exist');
    cy.get(component('map')).findByRole('tooltip', { name: /hankabakken 3/i }).should('be.visible');
    cy.get(component('map')).findByRole('tooltip', { name: /hankabakken 4/i }).should('not.exist');
    cy.get(component('map')).findByRole('tooltip', { name: /hankabakken 5/i }).should('be.visible');
    cy.get(component('map')).findByRole('tooltip', { name: /hankabakken 6/i }).should('be.visible');
    cy.get(component('map')).findByRole('tooltip', { name: /hankabakken 7/i }).should('not.exist');
    cy.get(component('map')).findByRole('tooltip', { name: /hankabakken 8/i }).should('not.exist');

    cy.get(component('map')).findByRole('img', { description: /hankabakken 6/i }).should('be.visible');
    cy.get(component('map')).findByRole('img', { description: /hankabakken 7/i }).should('not.exist');
    cy.get(component('map')).findByRole('img', { description: /hankabakken 8/i }).should('not.exist');
    }

    cy.get(component('mapSummary')).should('not.contain.text', 'Du har ikke lagt inn informasjon her');

    // prettier-ignore
    {
    cy.get(component('mapSummary')).findByRole('tooltip', { name: /hankabakken 1/i }).should('be.visible');
    cy.get(component('mapSummary')).findByRole('tooltip', { name: /hankabakken 2/i }).should('not.exist');
    cy.get(component('mapSummary')).findByRole('tooltip', { name: /hankabakken 3/i }).should('be.visible');
    cy.get(component('mapSummary')).findByRole('tooltip', { name: /hankabakken 4/i }).should('not.exist');
    cy.get(component('mapSummary')).findByRole('tooltip', { name: /hankabakken 5/i }).should('be.visible');
    cy.get(component('mapSummary')).findByRole('tooltip', { name: /hankabakken 6/i }).should('be.visible');
    cy.get(component('mapSummary')).findByRole('tooltip', { name: /hankabakken 7/i }).should('not.exist');
    cy.get(component('mapSummary')).findByRole('tooltip', { name: /hankabakken 8/i }).should('not.exist');

    cy.get(component('mapSummary')).findByRole('img', { description: /hankabakken 6/i }).should('be.visible');
    cy.get(component('mapSummary')).findByRole('img', { description: /hankabakken 7/i }).should('not.exist');
    cy.get(component('mapSummary')).findByRole('img', { description: /hankabakken 8/i }).should('not.exist');
    }

    // Make sure tiles are not faded before taking the snapshot
    cy.get('.leaflet-tile').each((tile) =>
      cy.wrap(tile).should('have.class', 'leaflet-tile-loaded').and('have.css', 'opacity', '1'),
    );

    cy.visualTesting('components:map-geometries');
  });

  it('pasted decimals should respect the numeric input precision', () => {
    cy.gotoHiddenPage('numeric-fields');

    for (const decimalScale of [0, 2]) {
      for (const text of ['2,345', '2.345']) {
        cy.changeLayout((c) => {
          if (c.id === 'decimalAsNumber' && c.type === 'Input' && isNumberFormat(c.formatting?.number)) {
            c.formatting.number.decimalScale = decimalScale;
          }
        });

        cy.get('#decimalAsNumber').numberFormatClear();
        cy.get('#decimalAsNumber').focus();
        cy.get('#decimalAsNumber').then(($input) => {
          const clipboardData = new DataTransfer();
          clipboardData.setData('text/plain', text);
          const event = new ClipboardEvent('paste', { clipboardData, bubbles: true, cancelable: true });
          $input[0].dispatchEvent(event);
        });

        const expectedValue = decimalScale === 0 ? '2' : '2.34';
        cy.get('#decimalAsNumber').should('have.value', `${expectedValue.replace('.', ',')} flis`);
        cy.get('#decimalAsString').should('have.value', expectedValue);
        cy.get('#decimalAsNumber').blur();
        cy.waitUntilSaved();
        cy.reloadAndWait();
        cy.get('#decimalAsString').should('have.value', expectedValue);
      }
    }
  });

  it('pasted alternate decimal separators should remain decimals when also configured for grouping', () => {
    cy.gotoHiddenPage('numeric-fields');

    for (const { text, thousandSeparator, decimalSeparator, expected } of [
      { text: '2.5', thousandSeparator: '.', decimalSeparator: ',', expected: '2,5 flis' },
      { text: '2,5', thousandSeparator: true, decimalSeparator: '.', expected: '2.5 flis' },
    ]) {
      cy.changeLayout((c) => {
        if (c.id === 'decimalAsNumber' && c.type === 'Input' && isNumberFormat(c.formatting?.number)) {
          Object.assign(c.formatting.number, { thousandSeparator, decimalSeparator, decimalScale: 2 });
        }
      });

      cy.get('#decimalAsNumber').numberFormatClear();
      cy.get('#decimalAsNumber').focus();
      cy.get('#decimalAsNumber').then(($input) => {
        const clipboardData = new DataTransfer();
        clipboardData.setData('text/plain', text);
        $input[0].dispatchEvent(new ClipboardEvent('paste', { clipboardData, bubbles: true, cancelable: true }));
      });

      cy.get('#decimalAsNumber').should('have.value', expected);
      cy.get('#decimalAsString').should('have.value', '2.5');
      cy.get('#decimalAsNumber').blur();
      cy.waitUntilSaved();
      cy.reloadAndWait();
      cy.get('#decimalAsString').should('have.value', '2.5');
    }
  });

  it('pasted grouped numbers should retain their value when applying numeric precision', () => {
    cy.gotoHiddenPage('numeric-fields');

    for (const { text, thousandSeparator, decimalSeparator, expected } of [
      { text: '1,234.567', thousandSeparator: ',', decimalSeparator: '.', expected: '1,234.56 flis' },
      { text: '1.234,567', thousandSeparator: '.', decimalSeparator: ',', expected: '1.234,56 flis' },
      { text: '1 234,567', thousandSeparator: ' ', decimalSeparator: ',', expected: '1 234,56 flis' },
      { text: '1,234.567', thousandSeparator: true, decimalSeparator: '.', expected: '1,234.56 flis' },
    ]) {
      cy.changeLayout((c) => {
        if (c.id === 'decimalAsNumber' && c.type === 'Input' && isNumberFormat(c.formatting?.number)) {
          Object.assign(c.formatting.number, { thousandSeparator, decimalSeparator, decimalScale: 2 });
        }
      });

      cy.get('#decimalAsNumber').numberFormatClear();
      cy.get('#decimalAsNumber').focus();
      cy.get('#decimalAsNumber').then(($input) => {
        const clipboardData = new DataTransfer();
        clipboardData.setData('text/plain', text);
        $input[0].dispatchEvent(new ClipboardEvent('paste', { clipboardData, bubbles: true, cancelable: true }));
      });

      cy.get('#decimalAsNumber').should('have.value', expected);
      cy.get('#decimalAsString').should('have.value', '1234.56');
      cy.get('#decimalAsNumber').blur();
      cy.waitUntilSaved();
      cy.reloadAndWait();
      cy.get('#decimalAsString').should('have.value', '1234.56');
    }
  });

  it('number formatting should never update/change the form data', () => {
    cy.gotoHiddenPage('numeric-fields');
    cy.get(appFrontend.errorReport).should('not.exist');

    // Fill out a specific number in the field that we'll round later when setting up decimalScale
    cy.get('#decimalAsNumber').type('123.456789');
    cy.get('#decimalAsNumber').should('have.value', '123,456789 flis');
    cy.get('#decimalAsString').should('have.value', '123.456789');

    cy.changeLayout((c) => {
      if (c.id === 'decimalAsNumber' && c.type === 'Input' && isNumberFormat(c.formatting?.number)) {
        c.formatting.number.decimalScale = 2;
      }
      // Also unlock the stringy field so that we can write to it
      if (c.id === 'decimalAsString' && c.type === 'Input') {
        delete c.readOnly;
      }
    });

    cy.get('#decimalAsNumber').should('have.value', '123,46 flis');
    cy.get('#decimalAsString').should('have.value', '123.456789');
    cy.waitUntilSaved();

    // Change the stringy field to see if the rounding is reflected in the number field
    cy.get('#decimalAsString').type('{selectall}123.759358');
    cy.get('#decimalAsNumber').should('have.value', '123,76 flis');
    cy.get('#decimalAsString').should('have.value', '123.759358');

    // Removing the decimal scale should not change the value
    cy.changeLayout((c) => {
      if (c.id === 'decimalAsNumber' && c.type === 'Input' && isNumberFormat(c.formatting?.number)) {
        delete c.formatting.number.decimalScale;
      }
    });

    cy.get('#decimalAsNumber').should('have.value', '123,759358 flis');
    cy.get('#decimalAsString').should('have.value', '123.759358');
  });
});
