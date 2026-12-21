import { fn } from 'storybook/test';
import type { Meta, StoryObj } from '@storybook/react-vite';

import { withComponentGrid } from '../common/storybook';
import { PrintButton } from './PrintButton';
import type { PropCategories } from '../common/storybook';
import type { PrintButtonProps } from './PrintButton';

export const PRINT_BUTTON_PROP_CATEGORIES = {
  title: 'text',
  componentId: 'content',
  onClick: 'runtime',
  innerGrid: 'content',
} satisfies PropCategories<PrintButtonProps>;

const meta = {
  title: 'LayoutComponents/PrintButton',
  component: PrintButton,
  decorators: [withComponentGrid],
  excludeStories: ['PRINT_BUTTON_PROP_CATEGORIES'],
  parameters: {
    layout: 'padded',
  },
  args: {
    componentId: 'print-button-preview',
    onClick: fn(),
  },
} satisfies Meta<typeof PrintButton>;

export default meta;

type Story = StoryObj<typeof meta>;

export const Preview: Story = {};

export const CustomText: Story = {
  args: {
    title: 'Skriv ut',
  },
};
