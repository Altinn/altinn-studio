# Adding a workflow engine command

A workflow step runs a command. A command follows the rules in [callbacks](workflow-engine-integration.md#callbacks)
and [in-flight workflows](workflow-engine-integration.md#in-flight-workflows). Paths below are relative to
[`Internal/WorkflowEngine`](../src/Altinn.App.Core/Internal/WorkflowEngine/README.md).

1. Create the command class under `Commands/`. Use `IUnitOfWorkCommand` or `UnitOfWorkCommandBase<TPayload>` to
   read or stage changes through a unit of work. Use `ISnapshotCommand` or `ISnapshotCommand<TPayload>` for
   work that needs no Storage access. A snapshot command can update only the workflow bookkeeping in
   `StateCarry`. Auxiliary steps require a snapshot command.
   A payload record derives from `CommandRequestPayload`. Set `DefaultStepOptions` to override the engine's
   timeout or retry strategy.
2. For a payload, register it in `Commands/_Base/CommandPayload.cs`: a `[JsonDerivedType]` with a type discriminator
   on `CommandRequestPayload`, and a `[JsonSerializable]` on `CommandPayloadJsonContext`. Mark the record
   `[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]`, so a pod defers a payload with a field it does
   not know. Once released, the payload only gains fields, each with a default, as
   [in-flight workflows](workflow-engine-integration.md#in-flight-workflows) explains.
3. Register the command with `services.AddTransient<IWorkflowEngineCommand, MyCommand>()` in
   `AddWorkflowEngineIntegration`, in `DependencyInjection/ServiceCollectionExtensions.cs`.
4. Add a step that runs the command to the right list in `WorkflowStepSet.cs`:
   - `AddStep` for a task-end, abandon or task-start step.
   - `AddPrimaryPostCommitStep` for work after the commit and the task start that the transition waits for, such
     as the process-end steps.
   - `AddAuxiliaryStep<MyCommand>` for an [auxiliary workflow](workflow-engine-integration.md#auxiliary-workflows)
     that never holds up the transition.
5. If the command adds a branch to `WorkflowStepSet`, extend the plan shapes in
   [`WorkflowEngineCommandRegistrationTests`](../test/Altinn.App.Core.Tests/Internal/WorkflowEngine/DependencyInjection/WorkflowEngineCommandRegistrationTests.cs).
   The test fails when a plan can name a command that is not registered.
