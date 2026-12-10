import type { Meta, StoryObj } from '@storybook/react-vite';

import { withComponentGrid } from '../common/storybook';
import { Number } from './Number';
import type { PropCategories } from '../common/storybook';
import type { NumberProps } from './Number';

export const NUMBER_PROP_CATEGORIES = {
  title: 'text',
  description: 'text',
  help: 'text',
  value: 'content',
  notANumber: 'text',
  formatting: 'content',
  icon: 'content',
  direction: 'content',
  componentId: 'content',
  labelGrid: 'content',
  innerGrid: 'content',
  hideLabel: 'runtime',
} satisfies PropCategories<NumberProps>;

const meta = {
  title: 'LayoutComponents/Number',
  component: Number,
  decorators: [withComponentGrid],
  excludeStories: ['NUMBER_PROP_CATEGORIES'],
  parameters: {
    layout: 'padded',
  },
  argTypes: {
    direction: {
      control: 'radio',
      options: ['horizontal', 'vertical'],
    },
  },
  args: {
    componentId: 'number-preview',
    title: 'Beløp',
    value: 12345.67,
    direction: 'horizontal',
  },
} satisfies Meta<typeof Number>;

export default meta;

type Story = StoryObj<typeof meta>;

export const Preview: Story = {};

export const Vertical: Story = {
  args: {
    direction: 'vertical',
  },
};

export const NotANumber: Story = {
  args: {
    value: NaN,
  },
};

export const WithoutTitle: Story = {
  args: {
    title: undefined,
  },
};
