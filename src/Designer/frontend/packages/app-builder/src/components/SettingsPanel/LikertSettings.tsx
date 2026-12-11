import type { PropsWithChildren, ReactElement } from 'react';
import { useTranslation } from 'react-i18next';
import { useAppBuilder } from '../../contexts/AppBuilderContext';
import type { LayoutComponent } from '../../types';
import { getComponentText } from '../../utils/componentUtils';
import { getCategory } from '../../utils/likertUtils';
import { getInlineOptions } from '../../utils/optionUtils';
import { LikertQuestionsSetting } from './LikertQuestionsSetting';
import { LikertReceiverSetting } from './LikertReceiverSetting';
import { LikertScaleSetting } from './LikertScaleSetting';
import { TextSetting } from './TextSetting';
import classes from './LikertSettings.module.css';

export type LikertSettingsProps = {
  component: LayoutComponent;
};

/**
 * The settings of a Likert table, with what is changed most first: the questions. The scale, the
 * texts and what the receiver gets are set once, so they are closed and sum up what they hold.
 */
export function LikertSettings({ component }: LikertSettingsProps): ReactElement {
  const { t } = useTranslation();
  const { texts, dataModel } = useAppBuilder();
  const optionTexts = getInlineOptions(component).map(({ label }) => texts[label] ?? label);

  return (
    <>
      <LikertQuestionsSetting likert={component} />
      <Collapsible title={t('app_builder.likert.scale')} summary={optionTexts.join(', ')}>
        <LikertScaleSetting likert={component} optionTexts={optionTexts} />
      </Collapsible>
      <Collapsible
        title={t('app_builder.settings.content')}
        summary={getComponentText(component, texts) ?? ''}
      >
        <TextSetting
          component={component}
          property='title'
          label={t('app_builder.likert.heading')}
        />
        <TextSetting
          component={component}
          property='description'
          label={t('app_builder.settings.description')}
          description={t('app_builder.likert.description_hint')}
        />
        <TextSetting
          component={component}
          property='help'
          label={t('app_builder.settings.help')}
          description={t('app_builder.settings.help.description')}
        />
      </Collapsible>
      {dataModel && (
        <Collapsible
          title={t('app_builder.likert.receiver')}
          summary={t('app_builder.likert.receiver_summary', { category: getCategory(component) })}
        >
          <LikertReceiverSetting likert={component} />
        </Collapsible>
      )}
    </>
  );
}

type CollapsibleProps = PropsWithChildren<{ title: string; summary: string }>;

/** A section that is closed until needed, and says what it holds while closed. */
function Collapsible({ title, summary, children }: CollapsibleProps): ReactElement {
  return (
    <details className={classes.collapsible}>
      <summary>
        <span className={classes.collapsibleTitle}>{title}</span>
        <span className={classes.collapsibleSummary}>{summary}</span>
      </summary>
      <div className={classes.collapsibleBody}>{children}</div>
    </details>
  );
}
