import type { ExprValToActual, PropertyValueDefinition } from '@app/layout-contract';
import type { JSONSchema7 } from 'json-schema';

import { DescribableCodeGenerator } from 'src/codegen/CodeGenerator';
import { CodeGeneratorContext } from 'src/codegen/CodeGeneratorContext';
import { ExprVal } from 'src/features/expressions/types';
import type { ExpressionDescriptorEntry } from 'src/codegen/ExpressionDescriptors';

const toTsMap: { [key in ExprVal]: string } = {
  [ExprVal.Any]: 'ExprValToActualOrExpr<ExprVal.Any>',
  [ExprVal.Boolean]: 'ExprValToActualOrExpr<ExprVal.Boolean>',
  [ExprVal.Number]: 'ExprValToActualOrExpr<ExprVal.Number>',
  [ExprVal.String]: 'ExprValToActualOrExpr<ExprVal.String>',
  [ExprVal.Date]: 'ExprValToActualOrExpr<ExprVal.Date>',
  [ExprVal.List]: 'ExprValToActualOrExpr<ExprVal.List>',
  [ExprVal.Object]: 'ExprValToActualOrExpr<ExprVal.Object>',
};

const toSchemaMap: { [key in ExprVal]: JSONSchema7 } = {
  [ExprVal.Any]: { $ref: 'expression.schema.v1.json#/definitions/any' },
  [ExprVal.Boolean]: { $ref: 'expression.schema.v1.json#/definitions/boolean' },
  [ExprVal.Number]: { $ref: 'expression.schema.v1.json#/definitions/number' },
  [ExprVal.String]: { $ref: 'expression.schema.v1.json#/definitions/string' },
  [ExprVal.Date]: { $ref: 'expression.schema.v1.json#/definitions/string' },
  [ExprVal.List]: { $ref: 'expression.schema.v1.json#/definitions/list' },
  [ExprVal.Object]: { $ref: 'expression.schema.v1.json#/definitions/object' },
};

/**
 * Generates a type that can be either a pure boolean, number, or string, or an expression that evaluates to
 * one of those types. Be sure you implement support for evaluating the expression as well, because adding
 * this type will not automatically add support for evaluating the expression as well.
 */
export class GenerateExpressionOr<Val extends ExprVal> extends DescribableCodeGenerator<ExprValToActual<Val>> {
  constructor(public readonly valueType: Val) {
    super();
  }

  private expressionFallback?: ExprValToActual<Val>;

  /** Required expressions need a value to return when evaluation fails. */
  setFallback(value: ExprValToActual<Val>): this {
    this.ensureMutable();
    this.expressionFallback = value;
    return this;
  }

  getExpressionFallback(): ExprValToActual<Val> | undefined {
    if (this.internal.optional) {
      this.assertNoExplicitFallback();
    }
    const fallback = this.internal.optional ? this.internal.optional.default : this.expressionFallback;
    if (!this.internal.optional && fallback === undefined) {
      throw new Error(`Expression ${this.getName() ?? this.valueType} needs an explicit fallback in its declaration`);
    }
    return fallback;
  }

  assertNoExplicitFallback(): void {
    if (this.expressionFallback !== undefined) {
      throw new Error(`Optional expression ${this.getName() ?? this.valueType} cannot have an explicit fallback`);
    }
  }

  assertValidFallback(value: unknown): void {
    const matchesType: Record<ExprVal, boolean> = {
      [ExprVal.Boolean]: typeof value === 'boolean',
      [ExprVal.String]: typeof value === 'string',
      [ExprVal.Number]: typeof value === 'number',
      [ExprVal.Date]: value instanceof Date,
      [ExprVal.List]: Array.isArray(value),
      [ExprVal.Object]: typeof value === 'object' && value !== null && !Array.isArray(value),
      [ExprVal.Any]: true,
    };
    if (!matchesType[this.valueType]) {
      throw new Error(`Expression fallback must match the return type ${this.valueType}`);
    }
  }

  expressionDescriptors(): ExpressionDescriptorEntry[] {
    return [{ path: [], returnType: this.valueType, defaultValue: this.getExpressionFallback() }];
  }

  toTypeScriptDefinition(symbol: string | undefined): string {
    CodeGeneratorContext.curFile().addImport('ExprVal', '@app/layout-contract/expression-types');
    CodeGeneratorContext.curFile().addImport('ExprValToActualOrExpr', '@app/layout-contract/expression-types');
    return symbol ? `type ${symbol} = ${toTsMap[this.valueType]};` : toTsMap[this.valueType];
  }

  toJsonSchemaDefinition(): JSONSchema7 {
    return {
      ...this.getInternalJsonSchema(),
      ...toSchemaMap[this.valueType],
    };
  }

  toComponentCatalogDefinition(): PropertyValueDefinition {
    const definitions: Record<ExprVal, PropertyValueDefinition> = {
      [ExprVal.Any]: { type: 'any', expression: true },
      [ExprVal.Boolean]: { type: 'boolean', expression: true },
      [ExprVal.Number]: { type: 'number', expression: true },
      [ExprVal.String]: { type: 'string', expression: true },
      [ExprVal.Date]: { type: 'date', expression: true },
      [ExprVal.List]: { type: 'array', expression: true, items: { type: 'any' } },
      [ExprVal.Object]: {
        type: 'object',
        expression: true,
        properties: {},
        additionalProperties: { type: 'any' },
      },
    };
    return { ...definitions[this.valueType], ...this.componentCatalogMetadata() };
  }
}
