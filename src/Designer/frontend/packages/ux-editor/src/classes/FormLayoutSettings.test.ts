import { describe, expect, it } from 'vitest';
import { FormLayoutSettings } from '@altinn/ux-editor/classes/FormLayoutSettings';
import { formLayoutSettingsMock } from '@altinn/ux-editor/testing/mocks';
import type { ILayoutSettings } from 'app-shared/types/global';

describe('FormLayoutSettings', () => {
  describe('getPdfLayoutName', () => {
    it('Should get pdfLayoutName as undefined from class when not set in object', () => {
      const layoutSettings = setupFormLayoutSettings({
        pages: { ...formLayoutSettingsMock.pages, pdfLayoutName: undefined },
      });
      const pdfLayoutName = layoutSettings.getPdfLayoutName();
      expect(pdfLayoutName).toBeUndefined();
    });

    it('Should get pdfLayoutName as defined from class when set in object', () => {
      const pdfLayoutNameMock = 'pdfLayoutNameMock';
      const layoutSettings = setupFormLayoutSettings({
        pages: { ...formLayoutSettingsMock.pages, pdfLayoutName: pdfLayoutNameMock },
      });
      const pdfLayoutName = layoutSettings.getPdfLayoutName();
      expect(pdfLayoutName).toBe(pdfLayoutNameMock);
    });
  });
  describe('setPdfLayoutName', () => {
    it('Should set pdfLayoutName to new value when updated', () => {
      const pdfLayoutNameMock = 'pdfLayoutNameMock';
      const layoutSettings = setupFormLayoutSettings({
        pages: { ...formLayoutSettingsMock.pages, pdfLayoutName: undefined },
      });
      layoutSettings.setPdfLayoutName(pdfLayoutNameMock);
      expect(layoutSettings.getPdfLayoutName()).toBe(pdfLayoutNameMock);
    });
  });

  describe('deletePageFromOrder', () => {
    it('Should delete page from order in groups', () => {
      const layoutSettings = setupFormLayoutSettings({
        pages: { groups: [{ order: ['side1', 'side2'] }, { order: ['side3', 'side4'] }] },
      });

      layoutSettings.deletePageFromOrder('side4');

      const expectedStructure = {
        pages: { groups: [{ order: ['side1', 'side2'] }, { order: ['side3'] }] },
      };
      expect(layoutSettings.getLayoutSettings()).toEqual(expectedStructure);
    });

    it('Should remove a group left without pages', () => {
      const layoutSettings = setupFormLayoutSettings({
        pages: { groups: [{ order: ['side1', 'side2'] }, { name: 'group', order: ['side3'] }] },
      });

      layoutSettings.deletePageFromOrder('side3');

      const expectedStructure = { pages: { groups: [{ order: ['side1', 'side2'] }] } };
      expect(layoutSettings.getLayoutSettings()).toEqual(expectedStructure);
    });
  });

  describe('addPageToOrder', () => {
    it('Should add the page in a new group when no group is left', () => {
      const layoutSettings = setupFormLayoutSettings({ pages: { groups: [{ order: ['side1'] }] } });

      layoutSettings.deletePageFromOrder('side1');
      layoutSettings.addPageToOrder('side1');

      const expectedStructure = { pages: { groups: [{ order: ['side1'] }] } };
      expect(layoutSettings.getLayoutSettings()).toEqual(expectedStructure);
    });

    it('Should add page to order in groups', () => {
      const layoutSettings = setupFormLayoutSettings({
        pages: { groups: [{ order: ['side1', 'side2'] }, { order: ['side3', 'side4'] }] },
      });

      layoutSettings.addPageToOrder('newPage');

      const expectedStructure = {
        pages: {
          groups: [{ order: ['side1', 'side2', 'newPage'] }, { order: ['side3', 'side4'] }],
        },
      };
      expect(layoutSettings.getLayoutSettings()).toEqual(expectedStructure);
    });
  });
});

const setupFormLayoutSettings = ({
  ...props
}: ILayoutSettings = formLayoutSettingsMock): FormLayoutSettings => {
  return new FormLayoutSettings({ ...props });
};
