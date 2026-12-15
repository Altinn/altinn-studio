/** How app-test fills in a component, the way a user does. The adapter for the browser does the clicking. */
export type FillKind = 'text' | 'textArea' | 'radio' | 'checkboxes' | 'dropdown' | 'date';

/** What app-test knows about one component type. A type with no rules is only checked for being shown or hidden. */
export interface ComponentRules {
  /** How to fill it in. Left out when `fill` does not support the type. */
  fill?: FillKind;
  /** app-frontend gives it a display value. The others make `displayValue` fail. */
  displayValue?: true;
  /**
   * app-frontend renders all its children at once, so the smoke test checks them too. A repeating group renders its
   * children only for the row being edited, and tabs only for the open tab.
   */
  rendersAllChildren?: true;
}

/**
 * The component types of app-frontend v9, plus FileUploadWithTag, and what app-test knows about each. Older names, such
 * as v4's Header, stay as written.
 */
export const components: Record<string, ComponentRules> = {
  Accordion: {},
  AccordionGroup: {},
  ActionButton: {},
  Address: { displayValue: true },
  AddToList: {},
  Alert: {},
  AttachmentList: {},
  Audio: {},
  BrokerFileTransfer: { displayValue: true },
  Button: {},
  ButtonGroup: { rendersAllChildren: true },
  Cards: {},
  Checkboxes: { fill: 'checkboxes', displayValue: true },
  Custom: { displayValue: true },
  CustomButton: {},
  Date: { displayValue: true },
  Datepicker: { fill: 'date', displayValue: true },
  Divider: {},
  Dropdown: { fill: 'dropdown', displayValue: true },
  FileUpload: { displayValue: true },
  FileUploadWithTag: { displayValue: true },
  Grid: { rendersAllChildren: true },
  Group: { rendersAllChildren: true },
  Heading: {},
  IFrame: {},
  Image: {},
  ImageUpload: { displayValue: true },
  Input: { fill: 'text', displayValue: true },
  InstanceInformation: {},
  InstantiationButton: {},
  Likert: {},
  LikertItem: { displayValue: true },
  Link: {},
  List: { displayValue: true },
  Map: { displayValue: true },
  MultipleSelect: { displayValue: true },
  NavigationBar: {},
  NavigationButtons: {},
  Number: { displayValue: true },
  Option: { displayValue: true },
  OrganizationLookup: { displayValue: true },
  Panel: {},
  Paragraph: {},
  Payment: {},
  PaymentDetails: {},
  PDFPreviewButton: {},
  PersonLookup: { displayValue: true },
  PrintButton: {},
  RadioButtons: { fill: 'radio', displayValue: true },
  RepeatingGroup: {},
  SigneeList: {},
  SigningActions: {},
  SigningDocumentList: {},
  SimpleTable: {},
  Subform: {},
  Summary: {},
  Summary2: {},
  Tabs: {},
  Text: { displayValue: true },
  TextArea: { fill: 'textArea', displayValue: true },
  TimePicker: { displayValue: true },
  Video: {},
};

/** The rules for a component type. Empty for a type app-test does not know. */
export const rulesOf = (type: string): ComponentRules =>
  Object.hasOwn(components, type) ? components[type] : {};

const byLowerCase = new Map(Object.keys(components).map((type) => [type.toLowerCase(), type]));

/** app-frontend reads component types without regard to case, so `Radiobuttons` is a RadioButtons. */
export const canonicalType = (type: string) => byLowerCase.get(String(type).toLowerCase()) ?? type;
