import type { ILayoutSettings } from 'app-shared/types/global';

export class FormLayoutSettings {
  private readonly layoutSettings: ILayoutSettings;

  constructor(layoutSettings: ILayoutSettings) {
    this.layoutSettings = layoutSettings;
  }

  public getFormLayoutSettings(): FormLayoutSettings {
    return this;
  }

  public getLayoutSettings(): ILayoutSettings {
    return this.layoutSettings;
  }

  public setPdfLayoutName(layoutName: string): FormLayoutSettings {
    this.layoutSettings.pages.pdfLayoutName = layoutName;
    return this;
  }

  public deletePdfLayoutName(): FormLayoutSettings {
    delete this.layoutSettings.pages.pdfLayoutName;
    return this;
  }

  public getPdfLayoutName(): string | undefined {
    return this.layoutSettings.pages?.pdfLayoutName;
  }

  public addPageToOrder(layoutName: string): void {
    const { groups } = this.layoutSettings.pages;
    if (!groups) {
      this.layoutSettings.pages.order.push(layoutName);
    } else if (groups.length === 0) {
      groups.push({ order: [layoutName] });
    } else {
      groups[0].order.push(layoutName);
    }
  }

  public deletePageFromOrder(layoutName: string): void {
    if (this.layoutSettings.pages.groups) {
      // A group without pages goes, as when a page is deleted from the editor.
      this.layoutSettings.pages.groups = this.layoutSettings.pages.groups
        .map((group) => ({ ...group, order: group.order.filter((page) => page !== layoutName) }))
        .filter((group) => group.order.length > 0);
    } else {
      this.layoutSettings.pages.order = this.layoutSettings.pages.order.filter(
        (page) => page !== layoutName,
      );
    }
  }
}
