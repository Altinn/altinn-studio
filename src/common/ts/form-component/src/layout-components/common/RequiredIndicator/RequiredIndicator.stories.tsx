import type { Meta, StoryObj } from '@storybook/react-vite';

import { RequiredIndicator } from './RequiredIndicator';
import { RequiredIndicatorStyleProvider } from './RequiredIndicatorStyle';

const meta = {
  title: 'LayoutComponents/Common/RequiredIndicator',
  component: RequiredIndicator,
  args: {
    required: true,
  },
} satisfies Meta<typeof RequiredIndicator>;

export default meta;

type Story = StoryObj<typeof meta>;

export const Preview: Story = {};

export const Asterisk: Story = {
  decorators: [
    (Story) => (
      <RequiredIndicatorStyleProvider value='asterisk'>
        <Story />
      </RequiredIndicatorStyleProvider>
    ),
  ],
};
