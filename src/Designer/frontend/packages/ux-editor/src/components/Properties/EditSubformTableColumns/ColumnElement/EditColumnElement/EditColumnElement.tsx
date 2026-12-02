import type { ReactElement } from 'react';
import { useState } from 'react';
import classes from './EditColumnElement.module.css';
import { getTableColumnCellValue, type TableColumn } from '../../types/TableColumn';
import { useTranslation } from 'react-i18next';
import {
  StudioSuggestion,
  StudioActionCloseButton,
  StudioCard,
  StudioHeading,
  StudioDeleteButton,
  StudioDivider,
  type StudioSuggestionItem,
} from '@designer/components';
import { useStudioEnvironmentParams } from 'app-shared/hooks/useStudioEnvironmentParams';
import { useFormLayoutsQuery } from '../../../../../hooks/queries/useFormLayoutsQuery';
import type { FormItem } from '../../../../../types/FormItem';
import { EditColumnElementContent } from './EditColumnElementContent';
import {
  findComponentForTableColumn,
  findDataModelBindingKey,
  getComponentsForSubformTable,
  getDefaultDataModel,
} from '../../utils/editSubformTableColumnsUtils';
import { DataModelBindingsCombobox } from './DataModelBindingsCombobox';
import { useLayoutSetsQuery } from 'app-shared/hooks/queries/useLayoutSetsQuery';
import { getTextResourceId } from '../../../../../utils/textResourceUtils';

export type EditColumnElementProps = {
  tableColumn: TableColumn;
  columnNumber: number;
  onDeleteColumn: () => void;
  onChange: (tableColumn: TableColumn) => void;
  onClose: () => void;
  subformLayout: string;
};

export const EditColumnElement = ({
  tableColumn,
  columnNumber,
  onDeleteColumn,
  onChange,
  onClose,
  subformLayout,
}: EditColumnElementProps): ReactElement => {
  const { t } = useTranslation();
  const { org, app } = useStudioEnvironmentParams();
  const { data: formLayouts } = useFormLayoutsQuery(org, app, subformLayout);
  const { data: layoutSets } = useLayoutSetsQuery(org, app);

  const [selectedComponentId, setSelectedComponentId] = useState<string>();

  const selectComponent = (componentId: string) => {
    setSelectedComponentId(componentId);

    const selectedComponent = availableComponents.find((comp) => comp.id === componentId);

    const bindingKey = Object.keys(selectedComponent.dataModelBindings)[0];

    const binding = selectedComponent?.dataModelBindings?.[bindingKey];

    onChange({
      ...tableColumn,
      headerContent: getTextResourceId(selectedComponent.textResourceBindings?.title),
      cellContent: { query: binding.field },
    });
  };

  const clearComponent = () => {
    setSelectedComponentId(undefined);
    onChange({ ...tableColumn, cellContent: { query: '' } });
  };

  const handleBindingChange = (bindingComponent: FormItem, dataModelBindingKey: string) => {
    // The component picker finds its component by the column's field. Remember the component, so
    // that it stays chosen when its field is cleared and the column has no field to find it by.
    setSelectedComponentId(bindingComponent.id);
    const field = bindingComponent.dataModelBindings[dataModelBindingKey]?.field ?? '';
    onChange({ ...tableColumn, cellContent: { query: field } });
  };

  const subformDefaultDataModel = getDefaultDataModel(layoutSets, subformLayout);
  const availableComponents = getComponentsForSubformTable(formLayouts, subformDefaultDataModel);
  const cellValue = getTableColumnCellValue(tableColumn);
  const isSaveButtonDisabled = !tableColumn.headerContent || !cellValue;

  const component =
    availableComponents.find((comp) => comp.id === selectedComponentId) ??
    findComponentForTableColumn(availableComponents, tableColumn);
  const dataModelBindingKeys = Object.keys(component?.dataModelBindings ?? {});
  const hasMultipleDataModelBindings = dataModelBindingKeys.length > 1;
  const isTableColumnDefined = tableColumn.headerContent || cellValue;

  return (
    <StudioCard className={classes.wrapper}>
      <EditColumnElementHeader columnNumber={columnNumber} />
      <EditColumnElementComponentSelect
        components={availableComponents}
        onSelectComponent={selectComponent}
        onClearComponent={clearComponent}
        selectedId={component?.id}
      />
      {hasMultipleDataModelBindings && (
        <DataModelBindingsCombobox
          key={component.id}
          componentType={component?.type}
          dataModelBindings={component?.dataModelBindings}
          onDataModelBindingChange={(dataModelBindingKey: string) =>
            handleBindingChange(component, dataModelBindingKey)
          }
          initialDataModelBindingKey={
            findDataModelBindingKey(component, cellValue) ?? dataModelBindingKeys[0]
          }
        />
      )}
      {isTableColumnDefined && (
        <EditColumnElementContent
          subformLayout={subformLayout}
          tableColumn={tableColumn}
          onChange={onChange}
        />
      )}
      <div className={classes.buttons}>
        <StudioActionCloseButton
          data-size='sm'
          onClick={onClose}
          title={t('general.save')}
          disabled={isSaveButtonDisabled}
        />
        <StudioDeleteButton data-size='sm' title={t('general.delete')} onDelete={onDeleteColumn} />
      </div>
    </StudioCard>
  );
};

type EditColumnElementHeaderProps = {
  columnNumber: number;
};
const EditColumnElementHeader = ({ columnNumber }: EditColumnElementHeaderProps) => {
  const { t } = useTranslation();
  return (
    <>
      <StudioHeading data-size='2xs' className={classes.header}>
        {t('ux_editor.properties_panel.subform_table_columns.column_header', { columnNumber })}
      </StudioHeading>
      <StudioDivider className={classes.divider} color='subtle' />
    </>
  );
};

export type EditColumnElementComponentSelectProps = {
  components: FormItem[];
  onSelectComponent: (value: string) => void;
  onClearComponent: () => void;
  selectedId?: string;
};
export const EditColumnElementComponentSelect = ({
  components,
  onSelectComponent,
  onClearComponent,
  selectedId,
}: EditColumnElementComponentSelectProps) => {
  const { t } = useTranslation();

  const handleSelectedChange = (item: StudioSuggestionItem | null) => {
    if (item) onSelectComponent(item.value);
    else onClearComponent();
  };

  const selectedItem: StudioSuggestionItem = selectedId
    ? { value: selectedId, label: selectedId }
    : undefined;

  return (
    <StudioSuggestion
      clearButtonLabel={t('general.clear_selection')}
      label={t('ux_editor.properties_panel.subform_table_columns.choose_component')}
      description={t(
        'ux_editor.properties_panel.subform_table_columns.choose_component_description',
      )}
      emptyText={t(
        'ux_editor.properties_panel.subform_table_columns.no_components_available_message',
      )}
      filter={() => true}
      selected={selectedItem}
      onSelectedChange={handleSelectedChange}
      id='columncomponentselect'
    >
      {components.map((comp: FormItem) => (
        <StudioSuggestion.Option key={comp.id} value={comp.id}>
          <div>
            <div>{comp.id}</div>
            <div className={classes.optionDescription}>{comp.type}</div>
          </div>
        </StudioSuggestion.Option>
      ))}
    </StudioSuggestion>
  );
};
