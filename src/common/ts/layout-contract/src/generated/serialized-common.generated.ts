import { IRawDataModelBinding } from './common.generated';

export interface IDataModelBindingsLikert {
  answer: IRawDataModelBinding;
  questions: IRawDataModelBinding;
}

export interface IDataModelBindingsList {
  list: IRawDataModelBinding;
}

export interface IDataModelBindingsOptionsSimple {
  simpleBinding: IRawDataModelBinding;
  label?: IRawDataModelBinding;
  metadata?: IRawDataModelBinding;
}

export interface IDataModelBindingsSimple {
  simpleBinding: IRawDataModelBinding;
}

// Source hash: c6d365fb2a15418d46e5c45bb7d4104a1d5ee34c02a1f367d8586a4003108922
