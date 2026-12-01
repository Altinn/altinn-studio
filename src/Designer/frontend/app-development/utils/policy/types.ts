export type Action =
  | 'read'
  | 'write'
  | 'delete'
  | 'confirm'
  | 'sign'
  | 'instantiate'
  | 'reject'
  | 'pay'
  | 'complete'
  | 'signature-access';

export type PolicyRule = {
  ruleId: string;
  description: string;
  subject: Array<string>;
  actions: Action[];
  resources: Array<string[]>;
};

export type Policy = {
  rules: PolicyRule[];
};
