import { describe, expect, it } from 'vitest';
import {
  updateComponentWithSubform,
  filterOutTableColumn,
  getComponentsForSubformTable,
  findComponentForTableColumn,
  findDataModelBindingKey,
} from './editSubformTableColumnsUtils';
import type { FormItem } from '@altinn/ux-editor/types/FormItem';
import { ComponentType } from '@altinn/ux-editor/types/ComponentType';
import type { TableColumn } from '../types/TableColumn';
import { componentMocks } from '../../../../testing/componentMocks';
import type { IFormLayouts } from '@altinn/ux-editor/types/global';
import { layoutMock } from '@altinn/ux-editor/testing/layoutMock';

// Mock data for testing
const mockTableColumn1: TableColumn = {
  headerContent: 'Header 1',
  cellContent: { query: 'query 1', default: 'default 1' },
};
const mockTableColumn2: TableColumn = {
  headerContent: 'Header 2',
  cellContent: { query: 'query 2' },
};
const mockTableColumn3: TableColumn = {
  headerContent: 'Header 3',
  cellContent: { query: 'query 3', default: 'default 3' },
};

const subformComponentMock = componentMocks[ComponentType.Subform];

const formLayouts: IFormLayouts = {
  [componentMocks[ComponentType.Input].id]: {
    ...layoutMock,
    components: {
      ['componentId1']: {
        ...componentMocks[ComponentType.Input],
        textResourceBindings: { title: 'mockTitleId' },
        dataModelBindings: { simpleBinding: { field: 'mockDataModelBinding', dataType: '' } },
      },
      ['componentId2']: {
        ...componentMocks[ComponentType.Input],
        textResourceBindings: { title: 'mockTitleId2' },
      },
      ['componentId3']: {
        ...componentMocks[ComponentType.Input],
        dataModelBindings: { simpleBinding: { field: 'mockDataModelBinding3', dataType: '' } },
      },
      ['componentId4']: {
        ...componentMocks[ComponentType.Input],
        textResourceBindings: { title: 'mockDescriptionId' },
        dataModelBindings: {
          simpleBinding: { dataType: 'mockDataModel', field: 'mockDataModelBinding4' },
        },
      },
    },
    order: {
      ['container1']: ['componentId1', 'componentId2', 'componentId3', 'componentId4'],
    },
  },
};

describe('editSubformTableColumnsUtils', () => {
  describe('updateComponentWithSubform', () => {
    it('should add table columns to the component', () => {
      const tableColumnsToAdd = [mockTableColumn2, mockTableColumn3];

      const updatedComponent = updateComponentWithSubform(subformComponentMock, tableColumnsToAdd);

      expect(updatedComponent.tableColumns).toEqual([
        subformComponentMock.tableColumns[0],
        mockTableColumn2,
        mockTableColumn3,
      ]);
    });

    it('should handle case where the component has no initial tableColumns', () => {
      const componentWithoutColumns: FormItem<ComponentType.Subform> = {
        ...subformComponentMock,
        tableColumns: undefined,
      };

      const tableColumnsToAdd = [mockTableColumn2];

      const updatedComponent = updateComponentWithSubform(
        componentWithoutColumns,
        tableColumnsToAdd,
      );

      expect(updatedComponent.tableColumns).toEqual([mockTableColumn2]);
    });

    it('should return the same component if tableColumnsToAdd is an empty array', () => {
      const updatedComponent = updateComponentWithSubform(subformComponentMock, []);

      expect(updatedComponent.tableColumns).toEqual([subformComponentMock.tableColumns[0]]);
    });
  });

  describe('filterOutTableColumn', () => {
    it('should filter out the specified table column', () => {
      const tableColumns = [mockTableColumn1, mockTableColumn2, mockTableColumn3];

      const updatedTableColumns = filterOutTableColumn(tableColumns, mockTableColumn2);

      expect(updatedTableColumns).toEqual([mockTableColumn1, mockTableColumn3]);
    });

    it('should return the same array if tableColumnToRemove is not found', () => {
      const tableColumns = [mockTableColumn1, mockTableColumn3];

      const updatedTableColumns = filterOutTableColumn(tableColumns, mockTableColumn2);

      expect(updatedTableColumns).toEqual(tableColumns);
    });

    it('should return an empty array if the only column is removed', () => {
      const tableColumns = [mockTableColumn1];

      const updatedTableColumns = filterOutTableColumn(tableColumns, mockTableColumn1);

      expect(updatedTableColumns).toEqual([]);
    });

    it('should return the same array if it is empty', () => {
      const updatedTableColumns = filterOutTableColumn([], mockTableColumn1);

      expect(updatedTableColumns).toEqual([]);
    });
  });

  describe('getComponentsForSubformTable', () => {
    const defaultDataModel = 'mockDataModel';

    it('Should return components with a title and either a matching default data model or no data model', () => {
      const availableComponents = getComponentsForSubformTable(formLayouts, defaultDataModel);
      expect(availableComponents.length).toEqual(2);
    });

    it('should return an empty array if no components have title and data model bindings', () => {
      const noAvailableComponentsInFormLayouts: IFormLayouts = {
        [componentMocks[ComponentType.Input].id]: {
          ...layoutMock,
          components: {
            ['componentId1']: {
              ...componentMocks[ComponentType.Input],
            },
          },
          order: {
            ['container1']: ['componentId1'],
          },
        },
      };

      const availableComponents = getComponentsForSubformTable(
        noAvailableComponentsInFormLayouts,
        defaultDataModel,
      );
      expect(availableComponents.length).toEqual(0);
    });
  });

  describe('findComponentForTableColumn', () => {
    const nameComponent: FormItem = {
      ...componentMocks[ComponentType.Input],
      id: 'name',
      textResourceBindings: { title: 'nameTitle' },
      dataModelBindings: { simpleBinding: { field: 'name', dataType: '' } },
    };
    const ageComponent: FormItem = {
      ...componentMocks[ComponentType.Input],
      id: 'age',
      textResourceBindings: { title: 'ageTitle' },
      dataModelBindings: { simpleBinding: { field: 'age', dataType: '' } },
    };
    const nicknameComponent: FormItem = {
      ...componentMocks[ComponentType.Input],
      id: 'nickname',
      textResourceBindings: { title: 'nicknameTitle' },
      dataModelBindings: { simpleBinding: { field: 'name', dataType: '' } },
    };
    const components = [nameComponent, ageComponent, nicknameComponent];

    it('should return the component that is bound to the field of the column', () => {
      const tableColumn: TableColumn = { headerContent: 'custom', cellContent: { query: 'age' } };

      expect(findComponentForTableColumn(components, tableColumn)).toBe(ageComponent);
    });

    it('should return the component with the title of the column when several are bound to its field', () => {
      const tableColumn: TableColumn = {
        headerContent: 'nicknameTitle',
        cellContent: { query: 'name' },
      };

      expect(findComponentForTableColumn(components, tableColumn)).toBe(nicknameComponent);
    });

    it('should return the first component bound to the field when none has the title of the column', () => {
      const tableColumn: TableColumn = { headerContent: 'custom', cellContent: { query: 'name' } };

      expect(findComponentForTableColumn(components, tableColumn)).toBe(nameComponent);
    });

    it('should return undefined when no component is bound to the field of the column', () => {
      const tableColumn: TableColumn = { headerContent: 'custom', cellContent: { query: 'email' } };

      expect(findComponentForTableColumn(components, tableColumn)).toBeUndefined();
    });

    it('should return undefined when the column has no field', () => {
      const emptyColumn: TableColumn = { headerContent: '', cellContent: { query: '' } };
      const valueColumn: TableColumn = { headerContent: 'custom', cellContent: { value: 'name' } };

      expect(findComponentForTableColumn(components, emptyColumn)).toBeUndefined();
      expect(findComponentForTableColumn(components, valueColumn)).toBeUndefined();
    });
  });

  describe('findDataModelBindingKey', () => {
    const addressComponent: FormItem = {
      ...componentMocks[ComponentType.Address],
      dataModelBindings: {
        address: { field: 'address', dataType: '' },
        postPlace: { field: 'postPlace', dataType: '' },
      },
    };

    it('should return the key of the binding to the field', () => {
      expect(findDataModelBindingKey(addressComponent, 'postPlace')).toBe('postPlace');
    });

    it('should return undefined when the component is not bound to the field', () => {
      expect(findDataModelBindingKey(addressComponent, 'zipCode')).toBeUndefined();
    });
  });
});
