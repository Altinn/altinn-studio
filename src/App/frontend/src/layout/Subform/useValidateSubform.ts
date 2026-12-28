import { getApplicationMetadata } from 'src/features/applicationMetadata';
import { getUiFolderSettings } from 'src/features/form/ui';
import { FrontendValidationSource, ValidationMask } from 'src/features/validation';
import type { BaseValidation, ComponentValidation, SubformValidation } from 'src/features/validation';
import type { ComponentValidationContext } from 'src/layout';
import type { IData } from 'src/types/shared';

export function validateSubform(input: {
  targetType: string | undefined;
  elements: IData[];
  errorsInside: (dataElementId: string) => BaseValidation[];
  minCount: number | undefined;
  maxCount: number | undefined;
}): ComponentValidation[] {
  const { targetType, elements, errorsInside } = input;
  if (!targetType || input.minCount === undefined || input.maxCount === undefined) {
    return [];
  }
  const validations: ComponentValidation[] = [];

  const { minCount, maxCount } = input;

  if (minCount > 0 && elements.length < minCount) {
    validations.push({
      message: { key: 'form_filler.error_min_count_not_reached_subform', params: [minCount, targetType] },
      severity: 'error',
      source: FrontendValidationSource.Component,
      category: ValidationMask.Required,
    });
  }

  if (maxCount > 0 && elements.length > maxCount) {
    validations.push({
      message: { key: 'form_filler.error_max_count_reached_subform_local', params: [targetType, maxCount] },
      severity: 'error',
      source: FrontendValidationSource.Component,
      category: ValidationMask.Required,
    });
  }

  const subformIdsWithError = elements.map((element) => element.id).filter((id) => errorsInside(id).length > 0);
  if (subformIdsWithError.length) {
    const validation: SubformValidation = {
      subformDataElementIds: subformIdsWithError,
      checkedOnlyOnSubmit: subformIdsWithError
        .flatMap(errorsInside)
        .every((validation) => validation.noIncrementalUpdates),
      message: { key: 'form_filler.error_validation_inside_subform', params: [targetType] },
      severity: 'error',
      source: FrontendValidationSource.Component,
      category: ValidationMask.Required,
      noIncrementalUpdates: true, // Validations for subform data is not updated incrementally in the main form
    };

    validations.push(validation);
  }

  return validations;
}

export function validateSubformForNode(ctx: ComponentValidationContext<'Subform'>): ComponentValidation[] {
  const targetType = getUiFolderSettings(ctx.component.layoutSet)?.defaultDataType;
  const dataTypeDefinition = targetType
    ? getApplicationMetadata().dataTypes.find((x) => x.id === targetType)
    : undefined;
  const elements = targetType ? ctx.instanceData.filter((dataElement) => dataElement.dataType === targetType) : [];
  const { otherDataElementBackendValidations, otherDataElementComponentValidations } = ctx.formState.validation;
  const errorsInside = (dataElementId: string) =>
    [
      ...Object.values(otherDataElementBackendValidations[dataElementId] ?? {}).flat(),
      ...(otherDataElementComponentValidations[dataElementId] ?? []),
    ].filter((v) => v.severity === 'error');

  return validateSubform({
    targetType,
    elements,
    errorsInside,
    minCount: dataTypeDefinition?.minCount,
    maxCount: dataTypeDefinition?.maxCount,
  });
}
