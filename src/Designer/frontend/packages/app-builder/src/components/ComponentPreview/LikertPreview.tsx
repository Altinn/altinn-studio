import type { ReactElement } from 'react';
import cn from 'classnames';
import { useTranslation } from 'react-i18next';
import { Description, getLabelId, OptionalIndicator, RequiredIndicator } from '@app/form-component';
import { useTranslation as useAppTranslation } from '@app/form-component/LanguageTranslatorProvider';
import type { LayoutComponent } from '../../types';
import { getStaticBoolean, getTextKey } from '../../utils/componentUtils';
import { getChildComponents } from '../../utils/layoutUtils';
import { hasDividerBefore } from '../../utils/likertUtils';
import { getInlineOptions } from '../../utils/optionUtils';
import { useAppBuilder } from '../../contexts/AppBuilderContext';
import { usePageEditing } from '../PageEditing/PageEditingContext';
import classes from './LikertPreview.module.css';

export type LikertPreviewProps = {
  component: LayoutComponent;
};

/**
 * The Likert table as the app shows it on a large screen: the options as column headings and a row
 * per question. The heading, the options and the questions are app texts, so they are edited where
 * they are. The tag after the heading says whether the table must be answered, and opens the same
 * menu as on other questions. The radio buttons only show the layout and take no input.
 */
export function LikertPreview({ component }: LikertPreviewProps): ReactElement {
  const { t } = useTranslation();
  const { lang } = useAppTranslation();
  const { layout } = usePageEditing();
  const { texts } = useAppBuilder();
  const questions = getChildComponents(layout, component);
  const options = getInlineOptions(component);
  const dividerClass = (value: unknown): string =>
    cn({ [classes.dividerBefore]: hasDividerBefore(component, value) });
  const titleKey = getTextKey(component, 'title');
  const descriptionKey = getTextKey(component, 'description');
  const labelId = getLabelId(component.id);
  const required = getStaticBoolean(component.required);

  return (
    <div className={classes.likert}>
      {titleKey && (
        <p id={labelId} className={classes.title}>
          {lang(titleKey)}
          <RequiredIndicator required={required} readOnly={false} />
          <OptionalIndicator required={required} readOnly={false} showOptionalMarking />
        </p>
      )}
      {descriptionKey && (
        <Description componentId={component.id} description={lang(descriptionKey)} />
      )}
      <div className={classes.scroll}>
        <table className={classes.table} lang='nb' aria-labelledby={titleKey ? labelId : undefined}>
          {/* The options share at most 60 % of the width in equal columns, so the questions keep room. */}
          <colgroup>
            <col />
            {options.map((option) => (
              <col
                key={String(option.value)}
                style={{ width: `${Math.min(12, 66 / Math.max(options.length, 1))}%` }}
              />
            ))}
          </colgroup>
          <thead>
            <tr>
              <th scope='col'>
                <span className={classes.srOnly}>{t('app_builder.likert.question_column')}</span>
              </th>
              {options.map((option) => (
                <th key={String(option.value)} scope='col' className={dividerClass(option.value)}>
                  {lang(option.label)}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {questions.map((question) => {
              const questionKey = getTextKey(question, 'title');
              return (
                <tr key={question.id}>
                  <th scope='row'>{questionKey ? lang(questionKey) : question.id}</th>
                  {options.map((option) => (
                    <td key={String(option.value)} className={dividerClass(option.value)}>
                      <input
                        type='radio'
                        name={question.id}
                        aria-label={texts[option.label] ?? option.label}
                      />
                    </td>
                  ))}
                </tr>
              );
            })}
          </tbody>
        </table>
      </div>
    </div>
  );
}
