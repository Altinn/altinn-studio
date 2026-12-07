import { forwardRef } from 'react';
import type { JSX } from 'react';

import { Expressions } from '@app/layout-contract/generated/expressions.generated';

import { useCurrentLanguage } from 'src/features/language/LanguageProvider';
import { useLanguage } from 'src/features/language/useLanguage';
import { useResolvedFormatting } from 'src/layout/Input/formatting';
import { NumberDef } from 'src/layout/Number/config.def.generated';
import { NumberComponent } from 'src/layout/Number/NumberComponent';
import { NumberSummary } from 'src/layout/Number/NumberSummary';
import { numberValueDescriptor } from 'src/layout/Number/numberValueDescriptor';
import { formatNumericText, getMapToReactNumberConfig } from 'src/utils/formattingUtils';
import { useComponentConfig } from 'src/utils/layout/hooks';
import { useEvalExpression, useEvalOptionalText } from 'src/utils/layout/useEvalExpression';
import type { DisplayData } from 'src/features/displayData';
import type { PropsFromGenericComponent } from 'src/layout';
import type { SummaryRendererProps } from 'src/layout/LayoutComponent';
import type { Summary2Props } from 'src/layout/Summary2/SummaryComponent2/types';

export class Number extends NumberDef implements DisplayData {
  useDisplayData(baseComponentId: string): string {
    const config = useComponentConfig(baseComponentId, 'Number');
    const number = useEvalExpression(config.value, numberValueDescriptor);
    const notANumber = useEvalOptionalText(
      config.textResourceBindings?.notANumber,
      Expressions.Number.textResourceBindings.notANumber,
    );
    const { langAsString } = useLanguage();
    const formatting = useResolvedFormatting(config.formatting);
    const currentLanguage = useCurrentLanguage();
    if (number === undefined) {
      return '';
    }
    if (isNaN(number)) {
      return langAsString(notANumber ?? 'number.not_a_number');
    }

    const text = number.toString();
    const numberFormatting = getMapToReactNumberConfig(formatting, text, currentLanguage);

    if (numberFormatting?.number) {
      return formatNumericText(text, numberFormatting.number);
    }

    return text;
  }

  render = forwardRef<HTMLElement, PropsFromGenericComponent<'Number'>>(
    function LayoutComponentNumberRender(props, _): JSX.Element | null {
      return <NumberComponent {...props} />;
    },
  );

  renderSummary({ targetBaseComponentId }: SummaryRendererProps): JSX.Element | null {
    return <NumberComponent baseComponentId={targetBaseComponentId} />;
  }

  renderSummary2(props: Summary2Props): JSX.Element | null {
    return <NumberSummary {...props} />;
  }
}
