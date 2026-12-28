import { forwardRef } from 'react';
import type { JSX, ReactNode } from 'react';

import { getApplicationMetadata } from 'src/features/applicationMetadata';
import { getDefaultDataTypeFromUiFolder } from 'src/features/form/ui';
import { type ComponentValidation } from 'src/features/validation';
import { useNavigationParam } from 'src/hooks/navigation';
import { type SummaryRendererProps } from 'src/layout/LayoutComponent';
import { SubformDef } from 'src/layout/Subform/config.def.generated';
import { SubformComponent } from 'src/layout/Subform/SubformComponent';
import { SubformValidator } from 'src/layout/Subform/SubformValidator';
import { RedirectBackToMainForm, SubformForm, SubformWrapper } from 'src/layout/Subform/SubformWrapper';
import { SubformSummaryComponent } from 'src/layout/Subform/Summary/SubformSummaryComponent';
import { SubformSummaryComponent2 } from 'src/layout/Subform/Summary/SubformSummaryComponent2';
import { validateSubformForNode } from 'src/layout/Subform/useValidateSubform';
import type { ComponentValidationContext, PropsFromGenericComponent, SubRouting, ValidateComponent } from 'src/layout';
import type { CompExternal, ComponentLayoutValidationProps } from 'src/layout/layout';
import type { Summary2Props } from 'src/layout/Summary2/SummaryComponent2/types';

function SubformRouting({ baseComponentId }: { baseComponentId: string }) {
  const dataElementId = useNavigationParam('dataElementId');
  if (dataElementId) {
    return (
      <SubformWrapper baseComponentId={baseComponentId}>
        <SubformForm />
      </SubformWrapper>
    );
  }
  return <RedirectBackToMainForm />;
}

export class Subform extends SubformDef implements ValidateComponent<'Subform'>, SubRouting {
  useIsRequired(config: CompExternal<'Subform'>): boolean {
    return this.isRequired(config);
  }

  canBeRequired(config: CompExternal<'Subform'>): boolean {
    return this.isRequired(config);
  }

  private isRequired(config: CompExternal<'Subform'>): boolean {
    const dataType = getDefaultDataTypeFromUiFolder(config.layoutSet);
    const minCount = getApplicationMetadata().dataTypes.find((dt) => dt.id === dataType)?.minCount;
    return minCount !== undefined && minCount > 0;
  }

  render = forwardRef<HTMLElement, PropsFromGenericComponent<'Subform'>>(
    function LayoutComponentSubformRender(props, _): JSX.Element | null {
      return <SubformComponent {...props} />;
    },
  );

  subRouting({ baseComponentId }: { baseComponentId: string }): ReactNode {
    return <SubformRouting baseComponentId={baseComponentId} />;
  }

  renderLayoutValidators(props: ComponentLayoutValidationProps<'Subform'>): JSX.Element | null {
    return <SubformValidator {...props} />;
  }

  renderSummaryBoilerplate(): boolean {
    return true;
  }

  renderSummary(props: SummaryRendererProps): JSX.Element | null {
    return <SubformSummaryComponent {...props} />;
  }

  renderSummary2(props: Summary2Props) {
    return <SubformSummaryComponent2 {...props} />;
  }

  validateComponent(ctx: ComponentValidationContext<'Subform'>): ComponentValidation[] {
    return validateSubformForNode(ctx);
  }
}
