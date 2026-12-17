import type { ReactElement } from 'react';
import { StudioHeading, StudioToggleGroup } from '@designer/components';
import classes from './HeadingBar.module.css';
import { CodeIcon, PlayFillIcon } from '@designer/icons';
import { ToolColumnMode } from '../../types/ToolColumnMode';
import type { AssistantTexts } from '../../types/AssistantTexts';

export type HeadingBarProps = {
  texts: AssistantTexts;
  selectedToolColumnMode?: ToolColumnMode;
  onModeChange?: (mode: ToolColumnMode) => void;
};

export function HeadingBar({
  texts,
  selectedToolColumnMode,
  onModeChange,
}: HeadingBarProps): ReactElement {
  const shouldShowToggleGroup = selectedToolColumnMode && onModeChange;

  return (
    <div className={classes.headingBar}>
      <StudioHeading>{texts.heading}</StudioHeading>
      {shouldShowToggleGroup && (
        <StudioToggleGroup
          aria-label={texts.toolColumnMode}
          value={selectedToolColumnMode}
          onChange={(value) => onModeChange(value as ToolColumnMode)}
        >
          <StudioToggleGroup.Item value={ToolColumnMode.Preview}>
            <PlayFillIcon />
            {texts.preview}
          </StudioToggleGroup.Item>
          <StudioToggleGroup.Item value={ToolColumnMode.FileExplorer}>
            <CodeIcon />
            {texts.fileBrowser}
          </StudioToggleGroup.Item>
        </StudioToggleGroup>
      )}
    </div>
  );
}
