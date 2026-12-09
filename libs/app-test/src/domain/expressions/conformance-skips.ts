const notModeled =
  'displayValue of this component type is not modeled, so the oracle returns Unknown: it renders from data the oracle does not have, such as attachments, lookups or locale-specific date and number formats';

/** Shared expression tests the oracle answers with Unknown on purpose. The runner checks that it does. */
export const undecidedCases: Record<string, string> = Object.fromEntries(
  [
    'Address',
    'BrokerFileTransfer',
    'BrokerFileTransferNotSent',
    'Custom',
    'Date',
    'Datepicker',
    'FileUpload',
    'FileUploadWithTag',
    'ImageUpload',
    'LikertItem',
    'List',
    'Map',
    'Number',
    'Option',
    'OrganizationLookup',
    'PersonLookup',
    'PersonLookupFullName',
    'Text',
    'TimePicker',
  ].map((type) => [`functions/displayValue/type-${type}.json`, notModeled]),
);
