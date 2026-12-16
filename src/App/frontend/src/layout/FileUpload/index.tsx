import { forwardRef } from 'react';
import type { JSX } from 'react';

import { Expressions } from '@app/layout-contract/generated/expressions.generated';

import { getApplicationMetadata } from 'src/features/applicationMetadata';
import { AttachmentReadModel } from 'src/features/attachments/hooks/attachmentReadModel';
import { attachmentSelector, makeAttachmentNode } from 'src/features/attachments/tools';
import { AttachmentSummaryComponent2 } from 'src/layout/FileUpload/AttachmentSummaryComponent2';
import { FileUploadDef } from 'src/layout/FileUpload/config.def.generated';
import { FileUploadComponent } from 'src/layout/FileUpload/FileUploadComponent';
import { FileUploadLayoutValidator } from 'src/layout/FileUpload/FileUploadLayoutValidator';
import { AttachmentSummaryComponent } from 'src/layout/FileUpload/Summary/AttachmentSummaryComponent';
import { validateMissingTagsForNode } from 'src/layout/FileUpload/Tag/useValidateMissingTag';
import { validateAttachmentDataElements } from 'src/layout/FileUpload/useValidateAttachmentDataElements';
import { validateMinNumberOfAttachmentsForNode } from 'src/layout/FileUpload/useValidateMinNumberOfAttachments';
import { validateFileUploaderDataBindings } from 'src/layout/FileUpload/utils/useFileUploaderDataBindingsValidation';
import { useEvalExpression } from 'src/utils/layout/useEvalExpression';
import type { LayoutLookups } from 'src/features/form/layout/makeLayoutLookups';
import type { AnyValidation, ComponentValidation } from 'src/features/validation';
import type {
  ComponentValidationContext,
  DataModelBindingValidationContext,
  PropsFromGenericComponent,
  ValidateComponent,
} from 'src/layout';
import type { CompExternal, ComponentLayoutValidationProps, IDataModelBindings } from 'src/layout/layout';
import type { SummaryRendererProps } from 'src/layout/LayoutComponent';
import type { Summary2Props } from 'src/layout/Summary2/SummaryComponent2/types';

export class FileUpload extends FileUploadDef implements ValidateComponent<'FileUpload'> {
  render = forwardRef<HTMLElement, PropsFromGenericComponent<'FileUpload'>>(
    function LayoutComponentFileUploadRender(props, _): JSX.Element | null {
      return <FileUploadComponent {...props} />;
    },
  );

  getOptionsEffectValueType() {
    return 'single' as const;
  }

  renderDefaultValidations(): boolean {
    return false;
  }

  useIsRequired(config: CompExternal<'FileUpload'>): boolean {
    const minimum = useEvalExpression(config.minNumberOfAttachments, Expressions.FileUpload.minNumberOfAttachments);
    return minimum > 0;
  }

  canBeRequired(config: CompExternal<'FileUpload'>): boolean {
    // An expression can evaluate to a minimum above zero.
    const minimum = config.minNumberOfAttachments;
    return typeof minimum !== 'number' || minimum > 0;
  }

  useDisplayData(baseComponentId: string): string {
    const attachments = AttachmentReadModel.useAttachmentsFor(baseComponentId);
    return attachments.map((a) => a.data.filename).join(', ');
  }

  renderSummary(props: SummaryRendererProps): JSX.Element | null {
    return <AttachmentSummaryComponent {...props} />;
  }

  renderSummary2(props: Summary2Props): JSX.Element | null {
    return <AttachmentSummaryComponent2 {...props} />;
  }

  renderLayoutValidators(props: ComponentLayoutValidationProps<'FileUpload'>): JSX.Element | null {
    return <FileUploadLayoutValidator {...props} />;
  }

  // This component does not use required-field validation; min attachments is handled as component validation.
  validateEmptyField(): ComponentValidation[] {
    return [];
  }

  validateComponent(ctx: ComponentValidationContext<'FileUpload'>): AnyValidation[] {
    const attachments = attachmentSelector(
      makeAttachmentNode({ ...ctx.component, indexedId: ctx.indexedId }),
      ctx.formState,
      ctx.instanceData,
      getApplicationMetadata(),
      ctx.taskId,
    );
    return [
      ...validateMinNumberOfAttachmentsForNode(ctx),
      ...validateMissingTagsForNode(ctx),
      ...validateAttachmentDataElements(attachments, ctx.formState.validation.otherDataElementBackendValidations),
    ];
  }

  isDataModelBindingsRequired(baseComponentId: string, layoutLookups: LayoutLookups): boolean {
    // Data model bindings are only required when the component is defined inside a repeating group
    const parentId = layoutLookups.componentToParent[baseComponentId];
    const parentLayout = parentId && parentId.type === 'node' ? layoutLookups.allComponents[parentId.id] : undefined;
    return parentLayout?.type === 'RepeatingGroup';
  }

  validateDataModelBindings(
    baseComponentId: string,
    bindings: IDataModelBindings<'FileUpload'>,
    context: DataModelBindingValidationContext,
  ): string[] {
    return validateFileUploaderDataBindings(baseComponentId, bindings, context);
  }
}
