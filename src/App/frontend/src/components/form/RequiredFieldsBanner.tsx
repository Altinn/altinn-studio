import classNames from 'classnames';

import classes from 'src/components/form/RequiredFieldsBanner.module.css';
import { FormStore } from 'src/features/form/FormContext';
import { usePageSettings } from 'src/features/form/layoutSettings/processLayoutSettings';
import { Lang } from 'src/features/language/Lang';
import { usePageHasVisibleRequiredValidations } from 'src/features/validation/validationHooks';
import { getComponentDef } from 'src/layout';
import type { CompTypes } from 'src/layout/layout';
import type { AnyComponent } from 'src/layout/LayoutComponent';

/**
 * Explains the asterisk when `requiredIndicatorStyle` is `asterisk`. It shows on every page where an asterisk could
 * appear, because an asterisk without the banner leaves users guessing what it means.
 */
export function RequiredFieldsBanner({ pageKey }: { pageKey: string }) {
  const style = usePageSettings().requiredIndicatorStyle;
  const lookups = FormStore.bootstrap.useLayoutLookups();
  if (style !== 'asterisk') {
    return null;
  }

  const hasRequired =
    lookups.allPerPage[pageKey]?.some((id) => {
      const layout = lookups.allComponents[id];
      if (!layout) {
        return false;
      }
      // Undefined for unknown types, which layout validation reports while the page still renders.
      const def = getComponentDef(layout.type) as Pick<AnyComponent<CompTypes>, 'canBeRequired'> | undefined;
      return def?.canBeRequired(layout) ?? false;
    }) ?? false;

  if (!hasRequired) {
    return null;
  }

  return <Banner pageKey={pageKey} />;
}

function Banner({ pageKey }: { pageKey: string }) {
  const error = usePageHasVisibleRequiredValidations(pageKey);
  return (
    <div
      className={classNames(classes.banner, { [classes.error]: error })}
      data-testid='RequiredFieldsBanner'
    >
      <Lang id='form_filler.required_description' />
    </div>
  );
}
