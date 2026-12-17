export enum FeatureFlag {
  AddComponentModal = 'addComponentModal',
  AiAssistant = 'aiAssistant',
  AppBuilder = 'appBuilder',
  BrokerFileTransfer = 'brokerFileTransfer',
  ComponentConfigBeta = 'componentConfigBeta',
  CustomTemplates = 'customTemplates',
  NewCodeLists = 'newCodeLists',
  NextV9 = 'nextV9',
  EnableAltinn2RolesPolicyEditor = 'enableAltinn2RolesPolicyEditor',
  ShouldOverrideAppLibCheck = 'shouldOverrideAppLibCheck',
}

export const experimentalFeatureFlags: readonly FeatureFlag[] = [
  FeatureFlag.AddComponentModal,
  FeatureFlag.NewCodeLists,
];
