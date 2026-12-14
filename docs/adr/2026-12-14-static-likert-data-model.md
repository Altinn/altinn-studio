# Decide whether the data model describes the shape of Likert answers or the survey itself

- Status: Proposed
- Deciders: Team
- Date: 14.12.2026

## Result

Not decided. The direction follows from the answer to the core question below:

- If the data model describes the shape of the answers, choose A1, on two conditions. App-backend removes a hidden
  table's answers before an app that hides tables uses the component. App-backend validates each question before the
  component loses the "unstable" label.
- If the data model describes the survey itself, choose A3.

## Problem context

Service owners want subject experts to build surveys themselves. When an expert changes a survey, the receiver of
the data should not need to change a mapping or do other work.

The app builder makes a static Likert table, `UnstableStaticLikert`, behind a feature flag
([#22156](https://github.com/Altinn/altinn-studio/pull/22156),
[#22413](https://github.com/Altinn/altinn-studio/pull/22413)). The author writes a heading, picks a scale and writes
the questions. The questions are in the layout, not in the data model. This ADR decides how the answers are stored in
the data model.

### The core question

All alternatives have an explicit data model. They are explicit about different things:

|                                   | The shape of the answers                            | The survey itself                                                             |
| --------------------------------- | --------------------------------------------------- | ----------------------------------------------------------------------------- |
| The schema describes              | Table, question, answer and text                    | Which questions exist and which answers are allowed                           |
| The schema changes                | Never because of questions                          | When questions or answer options change                                       |
| Which questions exist is found in | The data and the layout                             | The schema                                                                    |
| Elements say what they are        | Yes, fixed names such as `likert` and `questions`   | No, the role follows from the level in the tree                               |
| Fits when                         | Receivers read surveys from many apps in one format | A receiver or client must understand and validate the data without the layout |
| Alternative                       | A1, and A2 for the questions                        | A3                                                                            |

The platform has no rule for this today. That is what this ADR must decide.

### The platform today

- **Hidden data.** App-backend removes the data of a hidden component only where no visible component binds the same
  path
  ([`LayoutEvaluator.GetHiddenFieldsForRemoval`](../../src/App/backend/src/Altinn.App.Core/Internal/Expressions/LayoutEvaluator.cs)).
  `RemoveHiddenData` is on by default from app v9.
- **Required.** App-backend checks each binding of a required component: the value must exist and not be empty. For a
  list, that only means the list has one element.
- **Unknown component.** App-backend reads `UnstableStaticLikert` as `UnknownComponent`. It does not read the questions
  or the answer options in the layout.

15 apps in production use the existing `Likert`. All fill the rows from C# code, the questions are fixed per app
version, and each table has its own list.

## Decision drivers

- D1: A new question or table does not require changes by the receiver.
- D2: A receiver can read a submission without looking up the app, and follow a question over time.
- D3: App-backend enforces required questions and allowed answers, also for data submitted through the API.
- D4: Answers in a hidden table are not submitted.
- D5: Nice to have: The solution reuses what app-frontend and app-backend already do.

The drivers pull in different directions. D1 favors a data model that describes the shape of the answers (A1). D3, D4
and D5 are met with existing code when the data model describes the survey (A3). All alternatives meet D2.

## Alternatives considered

- A1: One list that all tables share.
- A2: One list per table.
- A3: One field per question.
- A4: One field per question, with all tables under one fixed `likert` element.

### A1: One list that all tables share

The app builder adds the list `likert` with the first table, and questions never change the schema. Each element is a
table, found by `category`. Each question is a row, found by `id`. The app builder makes both keys from the text the
first time and keeps them when the text is reworded.

```xml
<likert>
  <category>hvor-enig-er-du-i</category>
  <language>nb</language>
  <questions>
    <id>jeg-fikk-svar-raskt</id>
    <text>Jeg fikk svar raskt</text>
    <answer>dontKnow</answer>
    <answerText>Vet ikke</answerText>
  </questions>
</likert>
<likert>
  <category>anbefaling</category>
  ...
</likert>
```

### A2: One list per table

As A1, but each table gets its own field, so `category` is not needed. A new table changes the schema, a new question
does not.

```xml
<hvorEnigErDuIDette>
  <language>nb</language>
  <questions>
    <id>jeg-fikk-svar-raskt</id>
    ...
  </questions>
</hvorEnigErDuIDette>
```

### A3: One field per question

Each table is an object in the schema, and each question is a field in it. Each table has one type that all its
questions refer to, so the allowed answers are defined once, as an `enum`. Each question has its own binding to its
`svar` field, and the table has a `group` binding to the object. The app builder adds a field when the author adds a
question, and removes it when the author removes the question.

```xml
<hvorEnigErDuIDette>
  <jegFikkSvarRaskt>
    <svar>dontKnow</svar>
    <svartekst>Vet ikke</svartekst>
    <sporsmal>Jeg fikk svar raskt</sporsmal>
  </jegFikkSvarRaskt>
</hvorEnigErDuIDette>
```

### A4: One field per question under one fixed element

As A3, but all tables sit under one fixed `likert` element. The receiver has one place to look, and the schema still
names each question.

## Pros and cons

### A1: One list that all tables share

- Good, because it fulfills D1: one parser works for all surveys and all versions.
- Good, because the role of each element is explicit, and question and answer texts are in the data (D2).
- Bad, because it does not fulfill D4 with existing code. Every table binds the whole list, so a hidden table's
  answers are kept while another table is shown. A component class in app-backend must report only the table's own
  row.
- Bad, because it does not fulfill D3 with existing code. One answer in one table satisfies the required check for
  all tables. The component class cannot fix this alone: the required check reads the bindings directly, and
  `BaseComponent` has no validation method to override. It needs a new validator, or a new method on
  `BaseComponent`. App-backend checks no component's values against its `options` today.
- Bad, because it does not fulfill D5: it needs the most new code in app-backend.
- Bad, because rows created when the user answers leave unanswered questions out of the data, follow the order of the
  answers, and keep rows for questions removed in a newer app version. The rows should be created in layout order, and
  rows without a question removed.
- Bad, because `language` is stored per table while texts are written per answered question. After a language switch
  they can disagree.
- Bad, because the heading and the scale are not stored. A receiver that averages answers does not know whether 4 is
  out of 5 or out of 7.
- Bad, because only the app builder keeps `category` and `id` unique. A hand-edited layout with duplicates fails
  silently.
- Bad, because rules cannot refer to an answer: its path depends on the order of the answers.

### A2: One list per table

- Good, because it fulfills D4 with existing code: each table binds its own path.
- Good, because a new question does not change the schema, and the same parser reads every table.
- Good, because it matches the 15 apps in production, where each table has its own list.
- Bad, because it does not fully fulfill D1: a new table gives a new element name and a new XSD.
- Bad, because the role of a table is implicit. Only the schema says that `<hvorEnigErDuIDette>` is a Likert table.
- Bad, because it does not fulfill D3 with existing code, for the same reason as A1.
- Bad, because removing a table removes its field, and answers in drafts are lost.
- Bad, because the issues with rows, language, context and keys in A1 apply here too.
- Bad, because a later move to A1 changes the format receivers have built on, so A2 is a poor step on the way.

### A3: One field per question

- Good, because the schema describes the data. A client can see which questions exist and which answers are allowed
  without the layout.
- Good, because it fulfills D4 and D5: hiding a table removes only its own fields, with existing code.
- Good, because it fulfills D3 for required questions with existing code: each question has its own binding.
- Good, because rules can use an answer, for example to show a follow-up question.
- Good, because app-frontend writes the texts again when the user switches language.
- Bad, because it does not fulfill D1: each new question or table gives new element names and a new XSD.
- Bad, because the role is implicit and follows only from the level in the tree.
- Bad, because removing a question removes its field, and answers in drafts are lost. Removing an answer option gives
  drafts a value outside the `enum`.
- Bad, because app-backend does not enforce `enum` by default. The C# generator does not emit it. App-frontend
  enforces it, and app-backend only with XSD validation on.
- Bad, because the layout schema must allow one binding name per question, and reserve `group`.
- Bad, because the language the texts are written in is not stored.
- Bad, because a submission through the API has answers but no texts.

### A4: One field per question under one fixed element

- Good, because it keeps the pros of A3 and gives the receiver one place to look.
- Bad, because the schema still changes when questions are added or removed (D1).
- Bad, because the role of the questions is still implicit.

## Open questions

1. What should the data model describe: the shape of the answers (A1) or the survey itself (A3)? Are there receivers
   that read surveys from several apps in the same format, and who are they? Or can receivers handle work on a new
   table (A2) or a new question (A3)?
2. Who builds the app-backend support for A1, and must it be done before the feature flag is removed?
3. Should unanswered questions be in the data, so that the receiver sees what was asked?
4. Should the table's heading and scale be stored with the answers?
5. Should the language be stored per table or per question, and should texts be written again on a language switch?
6. Should the existing `Likert` and the new table share one format in time?
