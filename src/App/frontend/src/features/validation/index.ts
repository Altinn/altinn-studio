import type { Expression, ExprVal, ExprValToActual, ExprValToActualOrExpr } from 'src/features/expressions/types';
import type { TextReference } from 'src/features/language/useLanguage';
import type { RowContext } from 'src/utils/layout/rowContext';

export enum FrontendValidationSource {
  EmptyField = '__empty_field__',
  Schema = '__schema__',
  Component = '__component__',
  Expression = '__expression__',
  InvalidData = '__invalid_data__',
}

export type ValidationSeverity = 'error' | 'warning' | 'info' | 'success';

export enum BuiltInValidationIssueSources {
  File = 'File',
  MimeTypeValidator = 'MimeTypeValidator',
  DataAnnotations = 'DataAnnotations',
  Required = 'Required',
  Expression = 'Expression',
  DefaultTaskValidator = 'Altinn.App.Core.Features.Validation.Default.DefaultTaskValidator-*',
}

export const IgnoredValidators: BuiltInValidationIssueSources[] = [
  BuiltInValidationIssueSources.DataAnnotations,
  BuiltInValidationIssueSources.Required,
  BuiltInValidationIssueSources.Expression,
];

export enum BackendValidationSeverity {
  Error = 1,
  Warning = 2,
  Informational = 3,
  Success = 5,
}

// prettier-ignore
export enum ValidationMask {
  Schema                = 0b0000000000000001,
  Component             = 0b0000000000000010,
  Expression            = 0b0000000000000100,
  CustomBackend         = 0b0000000000001000,
  Invalid               = 0b0000000000010000, // Input that cannot be saved
  Required              = 0b0100000000000000,
  AllExceptRequired     = 0b0011111111111111, // All frontend validations except required
  All                   = 0b0111111111111111, // All frontend validations
  Backend               = 0b1000000000000000, // All backend validations except custom backend validations
  AllIncludingBackend   = 0b1111111111111111, // All validations including backend validations that overlap with frontend validations
}
export type ValidationMaskKeys = keyof typeof ValidationMask;

/* ValidationMaskCollectionKeys are used to group commonly used validation masks together. */
export type ValidationMaskCollectionKeys = Extract<
  ValidationMaskKeys,
  'All' | 'AllExceptRequired' | 'All_Including_Backend'
>;

/* ValidationCategoryKeys are ValidationMasks that represent a single validation category.*/
export type ValidationCategoryKey = Exclude<ValidationMaskKeys, ValidationMaskCollectionKeys>;
/*  A value of 0 represents a validation to be shown immediately */
export type ValidationCategory = (typeof ValidationMask)[ValidationCategoryKey] | 0;

/*
 * Visibility setting used for selecting errors for nodes.
 * 'visible' = Select all validations with a ValidationMask matching the nodes current visibility
 * 'showAll' = Matches both current visibility and all backend validations, needed for "showAllUnboundValidations"
 * number = Select all validations with a ValidationMask matching the mask (number, because you can OR multiple masks together in any combination)
 */
export type NodeVisibility = 'visible' | 'showAll' | number;

export type ValidationSliceState = {
  state: ValidationState;
  otherDataElementBackendValidations: DataModelValidations;
  otherDataElementComponentValidations: Record<string, BackendComponentValidation[]>;
  formMask: number;
  pageMasks: Record<string, number>;
  rowMasks: Record<string, number>;
  setFormMask: (mask: number | undefined) => void;
  setPageMask: (pageKey: string, mask: number | undefined) => void;
  setRowMask: (rowId: string, mask: number | undefined) => void;

  /**
   * If there are no frontend errors, but process/next still returns validation errors,
   * this will show all unbound backend errors (i.e., validations we could not tie to a specific component).
   */
  setShowAllUnboundValidations: (showAllErrors: boolean) => void;
  showAllUnboundValidations: boolean;

  /**
   * The issues of a process/next that loads the form again. The form store made from the new bootstrap shows them.
   */
  issuesAfterReload: BackendValidationIssue[] | undefined;
  setIssuesAfterReload: (issues: BackendValidationIssue[] | undefined) => void;
};

export type ValidationState = {
  task: BaseValidation[];
  component: BackendComponentValidation[];
};

export type DataModelValidations = {
  [dataElementId: string]: FieldValidations;
};

export type FieldValidations = {
  [field: string]: FieldValidation[];
};

/**
 * Validation format returned by backend single patch API
 */
export type BackendValidationIssueGroups = {
  [validator: string]: BackendValidationIssue[];
};

/**
 * Validation format returned by backend multi patch API
 */
export type BackendValidationIssuesWithSource = {
  source: string;
  issues: BackendValidationIssue[];
};

export function backendValidationIssueGroupListToObject(
  groupList: BackendValidationIssuesWithSource[],
): BackendValidationIssueGroups {
  return Object.fromEntries(groupList.map(({ source, issues }) => [source, issues]));
}

export type BackendFieldValidatorGroups = {
  [validator: string]: FieldValidation[];
};

export type BaseValidation<Severity extends ValidationSeverity = ValidationSeverity> = {
  message: TextReference;
  severity: Severity;
  category: ValidationCategory;
  source: string;
  noIncrementalUpdates?: boolean;
};

/**
 * Validation message associated with a field in the datamodel
 * Typically generated by backend validators or expression validators.
 */
export type FieldValidation<Severity extends ValidationSeverity = ValidationSeverity> = BaseValidation<Severity> & {
  field: string;
  dataElementId: string;
  // When showing all backend validations we want to associate the validations to nodes if we can, and show the rest as unclickable
  // In order to avoid showing the same validation multiple times we need a unique identifier.
  backendValidationId?: string;
  // Indexed id of the component the backend linked this validation to. When set, the validation is shown only on
  // that component instead of on every component bound to the field.
  componentId?: string;
};

/**
 * Backend validation linked to a component, but not to any field in the data model
 */
export type BackendComponentValidation<Severity extends ValidationSeverity = ValidationSeverity> =
  BaseValidation<Severity> & {
    // Indexed id of the component
    componentId: string;
    dataElementId?: string;
    backendValidationId: string;
  };

export function hasBackendValidationId<T extends AnyValidation>(
  validation: T,
): validation is T & { backendValidationId: string } {
  return 'backendValidationId' in validation && typeof validation.backendValidationId === 'string';
}

/**
 * Validation message associated with a component in the layout
 * Typically generated by built-in frontend validators
 */
export type ComponentValidation<Severity extends ValidationSeverity = ValidationSeverity> = BaseValidation<Severity> & {
  bindingKey?: string;
};

/**
 * Validation message associated with an attachment
 */
export type AttachmentValidation<Severity extends ValidationSeverity = ValidationSeverity> =
  BaseValidation<Severity> & {
    attachmentId: string;
  };

/**
 * Validation message associated with a subform
 */
export type SubformValidation<Severity extends ValidationSeverity = ValidationSeverity> = BaseValidation<Severity> & {
  subformDataElementIds: string[];
  // Whether all errors inside the subforms come from validators that do not run on save
  checkedOnlyOnSubmit: boolean;
};

export function isSubformValidation<V extends BaseValidation>(validation: V): validation is V & SubformValidation {
  return 'subformDataElementIds' in validation;
}

export type AnyValidation<Severity extends ValidationSeverity = ValidationSeverity> =
  | FieldValidation<Severity>
  | ComponentValidation<Severity>
  | AttachmentValidation<Severity>
  | SubformValidation<Severity>
  | BackendComponentValidation<Severity>;

/**
 * The same as NodeValidation, but with a nodeId instead of a node.
 */
// eslint-disable-next-line @typescript-eslint/no-explicit-any
export type NodeRefValidation<Validation extends AnyValidation<any> = AnyValidation<any>> = Validation & {
  baseComponentId: string;
  nodeId: string;
  /** Present for a validation on the repeating row object itself. */
  rowContext?: RowContext;
};

export type ValidationsProcessedLast = {
  incremental: BackendValidationIssueGroups | undefined;
  initial: BackendValidationIssue[] | undefined;
};

/**
 * This format is used by the backend to send validation issues to the frontend.
 */
export interface BackendValidationIssue {
  code?: string;
  description?: string;
  field?: string;
  dataElementId?: string;
  componentId?: string; // Base component id the issue should be shown beside
  rowIndexes?: number[]; // Repeating group row indexes for componentId
  severity: BackendValidationSeverity;
  source: string;
  noIncrementalUpdates?: boolean; // true if it will not be validated on PATCH, should be ignored when trying to submit
  customTextKey?: string;
  customTextParameters?: Record<string, string>;
  showImmediately?: boolean; // Not made available
  actLikeRequired?: boolean; // Not made available
}

/**
 * Expression validation object.
 */
export type IExpressionValidation = {
  message: ExprValToActualOrExpr<ExprVal.String>;
  condition: Expression | ExprValToActual;
  severity: ValidationSeverity;
  showImmediately: boolean;
};

/**
 * Expression validations for all fields.
 */
export type IExpressionValidations = {
  [field: string]: IExpressionValidation[];
};

/**
 * Expression validation or definition with references resolved.
 */
export type IExpressionValidationRefResolved = {
  message: string;
  condition: Expression | ExprValToActual;
  severity?: ValidationSeverity;
  showImmediately?: boolean;
};

/**
 * Unresolved expression validation or definition from the configuration file.
 */
export type IExpressionValidationRefUnresolved =
  | IExpressionValidationRefResolved
  | {
      // If extending using a reference, assume that message and condition are inherited if undefined. This must be verified at runtime.
      message?: string;
      condition?: Expression | ExprValToActual;
      severity?: ValidationSeverity;
      showImmediately?: boolean;
      ref: string;
    };

/**
 * Expression validation configuration file type.
 */
export type IExpressionValidationConfig = {
  validations: { [field: string]: (IExpressionValidationRefUnresolved | string)[] };
  definitions: { [name: string]: IExpressionValidationRefUnresolved };
};
