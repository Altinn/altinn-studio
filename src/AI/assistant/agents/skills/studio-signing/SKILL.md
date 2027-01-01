---
name: studio-signing
description: "Set up signing in an Altinn app end to end: choose the kind of signing, then make signatureConfig, the signature data types, the sign action and policy, ISigneeProvider, delegation, Correspondence and the signing components agree."
---

## Set up a signing task

When the user who filled in the form signs, or a role or an access package signs, this is all you need:

1. A `pdf` service task before the signing task, when the signature covers the PDF.
2. The task in `process.bpmn`:

   ```xml
   <bpmn:task id="SigningTask" name="Signering">
     <bpmn:incoming>Flow_1</bpmn:incoming>
     <bpmn:outgoing>Flow_2</bpmn:outgoing>
     <bpmn:extensionElements>
       <altinn:taskExtension>
         <altinn:taskType>signing</altinn:taskType>
         <altinn:actions>
           <altinn:action>sign</altinn:action>
         </altinn:actions>
         <altinn:signatureConfig>
           <altinn:dataTypesToSign>
             <altinn:dataType>ref-data-as-pdf</altinn:dataType>
           </altinn:dataTypesToSign>
           <altinn:signatureDataType>signatures</altinn:signatureDataType>
           <altinn:runDefaultValidator>true</altinn:runDefaultValidator>
         </altinn:signatureConfig>
       </altinn:taskExtension>
     </bpmn:extensionElements>
   </bpmn:task>
   ```

3. The data type for the signatures in `applicationmetadata.json`:

   ```json
   {
     "id": "signatures",
     "taskIds": ["SigningTask"],
     "allowedContentTypes": ["application/json"],
     "allowedContributors": ["app:owned"],
     "minCount": 1,
     "maxCount": 0,
     "actionRequiredToRead": "signature-access",
     "actionRequiredToWrite": "signature-access"
   }
   ```

   - `minCount` is the number of signatures that the task needs. `maxCount` `0` sets no limit.
   - v9 does not build without the two `actionRequiredTo` properties. Grant the action `signature-access` to the service
     owner only.
   - v8: write `"taskId": "SigningTask"`, and leave out the two properties unless the user wants them. They need
     `Altinn.App.Core` 8.7.2 and a Maskinporten client. Tell the user that without them, everyone who can read the
     instance can read the national identity numbers of those who sign.

4. Policy rules for the signing task: `read` and `sign` for those who sign, and `write` for the one who submits after
   the signing. `SigningActions` shows the submit button only to users with `write`, and the sign button to everyone
   with `sign`.
5. A UI folder for the signing task, with the form's data type and a page with `SigningDocumentList`, `SigneeList` and
   `SigningActions`. In v8, these need `Altinn.App.Api` 8.6.0.

To let users reject, add the action `reject` to the task and the policy, and a gateway after the task.

## Other kinds of signing

- **The form data names who signs.** Also needs an `ISigneeProvider`, `signeeProviderId`, `signeeStatesDataTypeId`, a
  Correspondence resource, and a policy rule that lets the app delegate. The user-controlled guide has these parts. The
  app gives each signee `read` and `sign`, so write no rule for them. Give the one who fills in the form `sign` only if
  they must sign too, because the app asks everyone with `sign` to sign. To let the signees reject, set
  `AdditionalActionsToDelegate = ["reject"]` on each signee, and add `reject` to the rule for delegation.
- **The user signs with the submit button.** The data task itself is the signing task, with an `ActionButton` for
  `sign`. It cannot sign a PDF of the form.
- **A system signs through the API.**

## Docs

- v8:
  [user-controlled](https://docs.altinn.studio/nb/altinn-studio/v8/guides/development/signing/runtime-delegated-signing/),
  [sign and submit](https://docs.altinn.studio/nb/altinn-studio/v8/guides/development/signing/sign-and-submit/),
  [API](https://docs.altinn.studio/nb/altinn-studio/v8/guides/development/signing/api-signing/),
  [reference](https://docs.altinn.studio/nb/altinn-studio/v8/reference/process/tasks/signing/)
- v9:
  [user-controlled](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/process/signing/how-to/runtime-delegated-signing/),
  [sign and submit](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/process/signing/how-to/sign-and-submit/),
  [API](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/process/signing/how-to/api-signing/),
  [reference](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/configuration/process/task-types/signing/)
