---
name: studio-app-lib
description: "Custom C# in an Altinn app through the Altinn.App.Core interfaces: which one to implement for instantiation, data processing, validation, options, actions, gateways, signing, payment, process tasks and hooks, and how to register it."
---

Put the class in `App/logic/` and register it in `RegisterCustomAppServices` in `App/Program.cs`, such as
`services.AddTransient<IDataWriteProcessor, MyProcessor>();`. The app never runs a class that is not registered, and for
most interfaces nothing warns about it.

## Choose the interface

| Job | Interface | Runs for |
| --- | --- | --- |
| Set data in a new instance | `IInstantiationProcessor` | every new form data element, also a new subform entry, so check the type of the data |
| Refuse a new instance | `IInstantiationValidator` | every new instance |
| Change data when the user saves | `IDataWriteProcessor` | every save |
| Validate form data or attachments | `IFormDataValidator`, `IDataElementValidator` | `DataType` |
| Validate a task, or across data types | `ITaskValidator`, `IValidator` | `TaskId` |
| Options from code | `IAppOptionsProvider`, `IInstanceAppOptionsProvider` | `Id` is the `optionsId` |
| Rows for `List` | `IDataListProvider`, `IInstanceDataListProvider` | `Id` is the `dataListId` |
| Server action of a button | `IUserAction` | `Id` is the action in the task, the policy and the button |
| Choose the way out of a gateway | `IProcessExclusiveGateway` | `GatewayId`, if no flow of the gateway has a condition |
| Decide who signs | `ISigneeProvider` | `Id` is the `signeeProviderId` |
| Compute a payment | `IOrderDetailsCalculator` | every payment task |
| Work without a user in the process | `IServiceTask` | `Type` is the `taskType` |
| Show data from another system | `IExternalApiClient` | `Id` in the `externalApi` expression |
| Run code when a task starts or ends, or the process ends | v8: `IProcessTaskStart`, `IProcessTaskEnd`, `IProcessEnd`. v9: `IOnTaskStartingHandler`, `IOnTaskEndingHandler`, `IOnProcessEndedHandler` | v8: every task, so check the task ID. v9: the tasks in `ShouldRunForTask`, and the end of the process |

- Read the signature on the docs page of the interface, for the app's version. In v8 many methods end in `Async`. In v9
  they do not. On a computer with the app's NuGet packages, `Altinn.App.Core.xml` in the package has every signature.
- v8: `IProcessExclusiveGateway` has two `FilterAsync` methods. The build asks only for the old one, but write both. Put
  the logic in `(List<SequenceFlow>, Instance, IInstanceDataAccessor, ProcessGatewayInformation)`, and let the other one
  throw.
- v8: `IProcessEnd` has `Task End(Instance instance, List<InstanceEvent>? events)`.
- v9 runs hooks and service tasks again when they fail, so a second run must do no harm.
- Do not use `IPageOrder`, `IPdfFormatter` or `IInstanceValidator`, also when a v8 page recommends them. Hide pages with
  an expression.
- v8: `IServiceTask` needs `Altinn.App.Core` 8.9.0, `CustomTextParameters` 8.7.0, `ISigneeProvider` and `IProcessEnd`
  8.6.0, and `IDataWriteProcessor` and `IValidator` 8.5.0.

## Docs

- v8: [validators](https://docs.altinn.studio/nb/altinn-studio/v8/reference/logic/validation/csharp/),
  [data processing](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/data/dataprocessing/) (the v9 page,
  because `IDataWriteProcessor` is the same and the v8 page shows an old interface),
  [server actions](https://docs.altinn.studio/nb/altinn-studio/v8/reference/ux/components/custombutton/),
  [hooks](https://docs.altinn.studio/nb/altinn-studio/v8/reference/configuration/process/pre-post-hooks/),
  [service tasks](https://docs.altinn.studio/nb/altinn-studio/v8/guides/development/service-tasks/custom/)
- v9:
  [every interface, with a link to its page](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/extension-points/)
