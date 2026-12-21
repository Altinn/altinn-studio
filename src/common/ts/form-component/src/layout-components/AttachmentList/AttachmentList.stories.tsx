import type { Meta, StoryObj } from '@storybook/react-vite';

import { withComponentGrid } from '../common/storybook';
import { AttachmentList } from './AttachmentList';
import type { PropCategories } from '../common/storybook';
import type { AttachmentListProps, DisplayAttachment } from './AttachmentList';

export const ATTACHMENT_LIST_PROP_CATEGORIES = {
  title: 'text',
  componentId: 'content',
  groupByDataTypeGrouping: 'content',
  showLinks: 'content',
  showDescription: 'content',
  innerGrid: 'content',
  attachments: 'runtime',
} satisfies PropCategories<AttachmentListProps>;

const exampleAttachments: DisplayAttachment[] = [
  {
    name: 'soknad.pdf',
    baseName: 'soknad',
    fileEnding: '.pdf',
    iconClass: 'reg reg-attachment',
    grouping: undefined,
    description: { nb: 'Søknadsskjema' },
    url: 'https://example.com/soknad.pdf',
    dataType: 'vedlegg',
  },
  {
    name: 'vedlegg-dokument.docx',
    baseName: 'vedlegg-dokument',
    fileEnding: '.docx',
    iconClass: 'reg reg-attachment',
    grouping: 'Dokumentasjon',
    description: { nb: 'Tilleggsdokumentasjon' },
    url: 'https://example.com/vedlegg.docx',
    dataType: 'dokumentasjon',
  },
];

const meta = {
  title: 'LayoutComponents/AttachmentList',
  component: AttachmentList,
  decorators: [withComponentGrid],
  excludeStories: ['ATTACHMENT_LIST_PROP_CATEGORIES'],
  parameters: {
    layout: 'padded',
  },
  args: {
    componentId: 'attachment-list-preview',
    title: 'Vedlegg',
    attachments: exampleAttachments,
    showLinks: true,
  },
} satisfies Meta<typeof AttachmentList>;

export default meta;

type Story = StoryObj<typeof meta>;

export const Preview: Story = {};

export const Grouped: Story = {
  args: {
    groupByDataTypeGrouping: true,
    attachments: [
      ...exampleAttachments,
      {
        name: 'annet.pdf',
        baseName: 'annet',
        fileEnding: '.pdf',
        iconClass: 'reg reg-attachment',
        grouping: 'Dokumentasjon',
        description: undefined,
        url: 'https://example.com/annet.pdf',
        dataType: 'dokumentasjon',
      },
    ],
  },
};

export const WithDescriptions: Story = {
  args: {
    showDescription: true,
  },
};
