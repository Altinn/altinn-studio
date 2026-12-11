import type { ReactNode } from 'react';

import {
  BaseTable,
  Description,
  getDescriptionId,
  getLabelId,
  HelpTextContainer,
  useIsMobileOrTablet,
} from '@app/form-component';
import { LayoutStyle } from '@app/layout-contract/generated/common.generated';
import { Expressions } from '@app/layout-contract/generated/expressions.generated';
import { Heading } from '@digdir/designsystemet-react';
import cn from 'classnames';

import type { PropsFromGenericComponent } from '..';

import { AltinnSpinner } from 'src/components/AltinnSpinner';
import { Lang } from 'src/features/language/Lang';
import { useOptionsFor } from 'src/features/options/useOptionsFor';
import { ComponentStructureWrapper } from 'src/layout/ComponentStructureWrapper';
import { GenericComponent } from 'src/layout/GenericComponent';
import classes from 'src/layout/Likert/LikertComponent.module.css';
import { makeLikertChildId } from 'src/layout/Likert/makeLikertChildId';
import { useLikertRows } from 'src/layout/Likert/rowUtils';
import { DataModelLocationProvider, useIndexedId } from 'src/utils/layout/DataModelLocation';
import { useComponentConfig, useDataModelBindingsFor } from 'src/utils/layout/hooks';
import { useEvalOptionalText } from 'src/utils/layout/useEvalExpression';
import type { IGenericComponentProps } from 'src/layout/GenericComponent';

interface LikertTitleProps {
  title: string;
  description?: string;
  help?: string;
  componentId: string;
  labelId: string;
  /** Shown after the title, such as whether the table must be answered. */
  indicator?: ReactNode;
}

export function LikertTitle({ title, description, help, componentId, labelId, indicator }: LikertTitleProps) {
  return (
    <>
      <div className={classes.likertTitleAndHelp}>
        <Heading
          id={labelId}
          level={2}
          data-size='sm'
        >
          <Lang id={title} />
          {indicator}
        </Heading>
        {help && (
          <HelpTextContainer
            id={componentId}
            title={title}
            helpText={<Lang id={help} />}
          />
        )}
      </div>
      <Description
        description={description && <Lang id={description} />}
        componentId={componentId}
      />
    </>
  );
}

export const LikertComponent = ({ baseComponentId }: PropsFromGenericComponent<'Likert'>) => {
  const config = useComponentConfig(baseComponentId, 'Likert');
  const dataModelBindings = useDataModelBindingsFor(baseComponentId, 'Likert');
  const componentId = useIndexedId(baseComponentId);
  const title = useEvalOptionalText(config.textResourceBindings?.title, Expressions.Likert.textResourceBindings.title);
  const description = useEvalOptionalText(
    config.textResourceBindings?.description,
    Expressions.Likert.textResourceBindings.description,
  );
  const help = useEvalOptionalText(config.textResourceBindings?.help, Expressions.Likert.textResourceBindings.help);
  const leftColumnHeader = useEvalOptionalText(
    config.textResourceBindings?.leftColumnHeader,
    Expressions.Likert.textResourceBindings.leftColumnHeader,
  );

  const groupBinding = dataModelBindings.questions;
  const mobileView = useIsMobileOrTablet();
  const rows = useLikertRows(baseComponentId);
  const { options: calculatedOptions, isFetching } = useOptionsFor(makeLikertChildId(baseComponentId), 'single');
  const indexedId = useIndexedId(baseComponentId);
  const labelId = getLabelId(indexedId);
  if (mobileView) {
    return (
      <ComponentStructureWrapper
        baseComponentId={baseComponentId}
        data-componentid={indexedId}
        data-componentbaseid={baseComponentId}
      >
        {title && (
          <div className={classes.likertHeading}>
            <LikertTitle
              title={title}
              description={description}
              help={help}
              componentId={indexedId}
              labelId={labelId}
            />
          </div>
        )}
        <div
          role='group'
          className={classes.likertMobileGroup}
          aria-labelledby={title ? labelId : undefined}
          aria-describedby={description ? getDescriptionId(indexedId) : undefined}
        >
          {rows.map((row) =>
            row ? (
              <DataModelLocationProvider
                key={row.index}
                groupBinding={groupBinding}
                rowIndex={row.index}
              >
                <GenericComponent baseComponentId={makeLikertChildId(baseComponentId)} />
              </DataModelLocationProvider>
            ) : null,
          )}
        </div>
      </ComponentStructureWrapper>
    );
  }
  return (
    <ComponentStructureWrapper
      baseComponentId={baseComponentId}
      data-componentid={indexedId}
      data-componentbaseid={baseComponentId}
    >
      {isFetching ? (
        <AltinnSpinner />
      ) : (
        <BaseTable
          id={componentId}
          border
          shadow
          headerBackground='tintedThead'
          headerDivider='light'
          headerPadding='medium'
          rowDivider='light'
          cellPadding='large'
          lookReachesNestedTables='all'
          className={classes.likertTable}
          aria-labelledby={title ? labelId : undefined}
          aria-describedby={description ? getDescriptionId(indexedId) : undefined}
        >
          {title && (
            <caption className={classes.likertHeading}>
              <LikertTitle
                title={title}
                description={description}
                help={help}
                componentId={indexedId}
                labelId={labelId}
              />
            </caption>
          )}
          <BaseTable.Head id={`likert-table-header-${componentId}`}>
            <BaseTable.Row>
              <BaseTable.HeaderCell scope='col'>
                <span
                  className={cn({
                    'sr-only': leftColumnHeader == null,
                  })}
                >
                  <Lang id={leftColumnHeader ?? 'likert.left_column_default_header_text'} />
                </span>
              </BaseTable.HeaderCell>
              {calculatedOptions.map((option, index) => {
                const divider = config.columns?.find((column) => column.value == option.value)?.divider;
                return (
                  <BaseTable.HeaderCell
                    key={option.value}
                    scope='col'
                    id={`${componentId}-likert-columnheader-${index}`}
                    className={cn({
                      [classes.likertCellDividerStart]: divider === 'before',
                      [classes.likertCellDividerEnd]: divider === 'after',
                      [classes.likertCellDividerBoth]: divider === 'both',
                    })}
                  >
                    <Lang id={option.label} />
                  </BaseTable.HeaderCell>
                );
              })}
            </BaseTable.Row>
          </BaseTable.Head>
          <BaseTable.Body>
            {rows.map((row) => {
              const override: IGenericComponentProps<'LikertItem'>['overrideItemProps'] = {
                layout: LayoutStyle.Table,
              };
              return row ? (
                <DataModelLocationProvider
                  key={row.index}
                  groupBinding={groupBinding}
                  rowIndex={row.index}
                >
                  <GenericComponent
                    baseComponentId={makeLikertChildId(baseComponentId)}
                    overrideDisplay={{ directRender: true }}
                    overrideItemProps={override}
                  />
                </DataModelLocationProvider>
              ) : null;
            })}
          </BaseTable.Body>
        </BaseTable>
      )}
    </ComponentStructureWrapper>
  );
};
