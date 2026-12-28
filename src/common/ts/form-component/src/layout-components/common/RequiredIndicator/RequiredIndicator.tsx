import { useTranslation } from '../../../LanguageTranslatorProvider';
import { IndicatorTag } from '../IndicatorTag';
import { useRequiredIndicatorStyle } from './RequiredIndicatorStyle';

export interface IRequiredIndicatorProps {
  required?: boolean;
  readOnly?: boolean;
}

export const RequiredIndicator = ({ required, readOnly }: IRequiredIndicatorProps) => {
  const { langAsNonProcessedString } = useTranslation();
  const style = useRequiredIndicatorStyle();
  if (!required || readOnly) {
    return null;
  }

  const label = langAsNonProcessedString('form_filler.required_label');
  if (style === 'asterisk') {
    // The asterisk is not a text resource, because the banner text names it. Screen readers read the tag text
    // instead, so a field reads the same in both styles.
    return (
      <span data-indicator='required'>
        <span aria-hidden='true'> *</span>
        <span className='sr-only'>{label}</span>
      </span>
    );
  }

  return <IndicatorTag kind='required'>{label}</IndicatorTag>;
};
