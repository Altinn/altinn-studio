# Decide whether the data model describes the shape of Likert answers or the survey itself

- Status: Proposed
- Deciders: Team
- Date: 14.12.2026

## Result

Not decided. The direction follows from the answer to the core question below:

- If the data model describes the shape of the answers, choose A1.
- If the data model describes the survey itself, choose A3.

Whichever alternative is chosen, the table is delivered whole. The feature flag stays on until app-backend removes a
hidden table's answers, and validates required questions and allowed answers, for that alternative. For A1 that
means a component class and a validator in `Altinn.App.Core`. For A3 it means a validator for allowed answers, or a
decision that XSD validation is enough. Altinn Studio writes this once for all apps, and an app gets it when it
updates the package.

## Problem context

Service owners want subject experts to build surveys themselves. When an expert changes a survey, the receiver of
the data should not need to change a mapping or do other work. The receiver is the service owner's system that fetches
the submitted data element and reads it, for example into a statistics database.

The app builder makes a static Likert table, `UnstableStaticLikert`, behind a feature flag. The author writes a
heading, picks a scale and writes the questions. The questions are in the layout, not in the data model. This ADR
decides how the answers are stored in the data model.

[#22156](https://github.com/Altinn/altinn-studio/pull/22156) and
[#22413](https://github.com/Altinn/altinn-studio/pull/22413) implement A1. The review of #22156 proposed A3, and asked
whether A1 was chosen because a receiver reads surveys from many apps in one format. The same review named A2 as the
smallest fix if the shared list stays, and A4 as a way to give such a receiver one place to look.

All examples below store the same page: two tables, answered in Norwegian. "Hvor enig er du i dette?" has two
questions on a five-point scale with "Vet ikke" last. "Anbefaling" has one question answered Ja, Kanskje or Nei.

### The core question

All alternatives have an explicit data model. They are explicit about different things:

|                                   | The shape of the answers                            | The survey itself                                                             |
| --------------------------------- | --------------------------------------------------- | ----------------------------------------------------------------------------- |
| The schema describes              | Table, question, answer and text                    | Which questions exist and which answers are allowed                           |
| The schema changes                | Never because of questions                          | When questions or answer options change                                       |
| Which questions exist is found in | The data and the layout                             | The schema                                                                    |
| Elements say what they are        | Yes, fixed names such as `likert` and `questions`   | No, the role follows from the level in the tree                               |
| Fits when                         | Receivers read surveys from many apps in one format | A receiver or client must understand and validate the data without the layout |
| Alternative                       | A1, and A2 for the questions                        | A3 and A4                                                                     |

The platform has no rule for this today. That is what this ADR must decide.

### The platform today

- **Hidden data.** App-backend removes the data of a hidden component only where no visible component binds the same
  path
  ([`LayoutEvaluator.GetHiddenFieldsForRemoval`](../../src/App/backend/src/Altinn.App.Core/Internal/Expressions/LayoutEvaluator.cs)).
  `RemoveHiddenData` is on by default from app v9. App-frontend does not remove hidden data. It only skips validation
  of hidden components.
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

The drivers pull in different directions. D1 favors a data model that describes the shape of the answers (A1). D4, D5
and the required part of D3 are met with existing code when the data model describes the survey (A3). All
alternatives meet D2.

## Alternatives considered

- A1: One list that all tables share.
- A2: One list per table.
- A3: One field per question.
- A4: One field per question, with all tables under one fixed `likert` element.

### A1: One list that all tables share

The app builder adds the list `likert` with the first table, and questions never change the schema. Each element is a
table, found by `category`. Each question is a row, found by `id`. The app builder makes both keys from the text the
first time and keeps them when the text is reworded. App-frontend writes the question and answer texts in the language
in use.

Data model:

```json
"properties": {
  "likert": { "type": "array", "items": { "$ref": "#/$defs/Likert" } }
},
"$defs": {
  "Likert": { "type": "object", "properties": {
    "category":  { "type": "string" },
    "language":  { "type": "string" },
    "questions": { "type": "array", "items": { "$ref": "#/$defs/LikertQuestion" } }
  }},
  "LikertQuestion": { "type": "object", "properties": {
    "id":         { "type": "string" },
    "text":       { "type": "string" },
    "answer":     { "type": "string" },
    "answerText": { "type": "string" }
  }}
}
```

Layout. Both tables bind the whole list:

```json
{ "id": "UnstableStaticLikert-fTBZ1W", "type": "UnstableStaticLikert",
  "category": "hvor-enig-er-du-i",
  "dataModelBindings": { "group": "likert" },
  "questions": [
    { "key": "det-var-lett-a-finne", "title": "...question.det-var-lett-a-finne" },
    { "key": "jeg-fikk-svar-raskt",  "title": "...question.jeg-fikk-svar-raskt" } ] },
{ "id": "UnstableStaticLikert-k2Qx9P", "type": "UnstableStaticLikert",
  "category": "anbefaling",
  "dataModelBindings": { "group": "likert" },
  "questions": [
    { "key": "ville-du-anbefalt-tjenesten-til", "title": "...question.ville-du-anbefalt-tjenesten-til" } ] }
```

Submitted data:

```xml
<likert>
  <category>hvor-enig-er-du-i</category>
  <language>nb</language>
  <questions>
    <id>det-var-lett-a-finne</id>
    <text>Det var lett å finne frem i tjenesten</text>
    <answer>1</answer>
    <answerText>Helt enig</answerText>
  </questions>
  <questions>
    <id>jeg-fikk-svar-raskt</id>
    <text>Jeg fikk svar raskt</text>
    <answer>dontKnow</answer>
    <answerText>Vet ikke</answerText>
  </questions>
</likert>
<likert>
  <category>anbefaling</category>
  <language>nb</language>
  <questions>
    <id>ville-du-anbefalt-tjenesten-til</id>
    <text>Ville du anbefalt tjenesten til andre?</text>
    <answer>ja</answer>
    <answerText>Ja</answerText>
  </questions>
</likert>
```

### A2: One list per table

As A1, but each table gets its own field, so `category` is not needed. The app builder adds the field when the author
adds a table. A new table changes the schema, a new question does not.

Data model. The two types are the same as in A1, without `category`:

```json
"properties": {
  "hvorEnigErDuIDette": { "$ref": "#/$defs/Likert" },
  "anbefaling":         { "$ref": "#/$defs/Likert" }
}
```

Layout. Each table binds its own field:

```json
{ "id": "UnstableStaticLikert-fTBZ1W", "type": "UnstableStaticLikert",
  "dataModelBindings": {
    "questions": "hvorEnigErDuIDette.questions",
    "language":  "hvorEnigErDuIDette.language" },
  "questions": [ ...as in A1 ] }
```

Submitted data:

```xml
<hvorEnigErDuIDette>
  <language>nb</language>
  <questions>
    <id>det-var-lett-a-finne</id>
    <text>Det var lett å finne frem i tjenesten</text>
    <answer>1</answer>
    <answerText>Helt enig</answerText>
  </questions>
  <questions>
    <id>jeg-fikk-svar-raskt</id>
    <text>Jeg fikk svar raskt</text>
    <answer>dontKnow</answer>
    <answerText>Vet ikke</answerText>
  </questions>
</hvorEnigErDuIDette>
<anbefaling>
  <language>nb</language>
  <questions>
    <id>ville-du-anbefalt-tjenesten-til</id>
    <text>Ville du anbefalt tjenesten til andre?</text>
    <answer>ja</answer>
    <answerText>Ja</answerText>
  </questions>
</anbefaling>
```

### A3: One field per question

Each table is an object in the schema, and each question is a field in it. Each table has one type that all its
questions refer to, so the allowed answers are defined once, as an `enum`. The app builder adds a field when the author
adds a question, and removes it when the author removes the question. It names the field from the first text and keeps
the name when the text is reworded.

Data model:

```json
"properties": {
  "hvorEnigErDuIDette": { "type": "object", "properties": {
    "detVarLettAaFinneFremITjenesten": { "$ref": "#/$defs/HvorEnigErDuIDetteSporsmal" },
    "jegFikkSvarRaskt":                { "$ref": "#/$defs/HvorEnigErDuIDetteSporsmal" }
  }},
  "anbefaling": { "type": "object", "properties": {
    "villeDuAnbefaltTjenestenTilAndre": { "$ref": "#/$defs/AnbefalingSporsmal" }
  }}
},
"$defs": {
  "HvorEnigErDuIDetteSporsmal": { "type": "object", "properties": {
    "svar":      { "type": "string", "enum": ["1", "2", "3", "4", "5", "dontKnow"] },
    "svartekst": { "type": "string" },
    "sporsmal":  { "type": "string" }
  }},
  "AnbefalingSporsmal": { "type": "object", "properties": {
    "svar":      { "type": "string", "enum": ["ja", "kanskje", "nei"] },
    "svartekst": { "type": "string" },
    "sporsmal":  { "type": "string" }
  }}
}
```

Layout. Each question has its own binding to its `svar` field, and the table has a `group` binding to the object.
`answerTextField` and `questionTextField` name the fields under each question where app-frontend writes the texts:

```json
{
  "id": "UnstableStaticLikert-fTBZ1W",
  "type": "UnstableStaticLikert",
  "dataModelBindings": {
    "group": "hvorEnigErDuIDette",
    "detVarLettAaFinneFremITjenesten": "hvorEnigErDuIDette.detVarLettAaFinneFremITjenesten.svar",
    "jegFikkSvarRaskt": "hvorEnigErDuIDette.jegFikkSvarRaskt.svar"
  },
  "answerTextField": "svartekst",
  "questionTextField": "sporsmal",
  "questions": [
    {
      "field": "detVarLettAaFinneFremITjenesten",
      "title": "...question.detVarLettAaFinneFremITjenesten"
    },
    { "field": "jegFikkSvarRaskt", "title": "...question.jegFikkSvarRaskt" }
  ]
}
```

Submitted data:

```xml
<hvorEnigErDuIDette>
  <detVarLettAaFinneFremITjenesten>
    <svar>1</svar>
    <svartekst>Helt enig</svartekst>
    <sporsmal>Det var lett å finne frem i tjenesten</sporsmal>
  </detVarLettAaFinneFremITjenesten>
  <jegFikkSvarRaskt>
    <svar>dontKnow</svar>
    <svartekst>Vet ikke</svartekst>
    <sporsmal>Jeg fikk svar raskt</sporsmal>
  </jegFikkSvarRaskt>
</hvorEnigErDuIDette>
<anbefaling>
  <villeDuAnbefaltTjenestenTilAndre>
    <svar>ja</svar>
    <svartekst>Ja</svartekst>
    <sporsmal>Ville du anbefalt tjenesten til andre?</sporsmal>
  </villeDuAnbefaltTjenestenTilAndre>
</anbefaling>
```

### A4: One field per question under one fixed element

As A3, but all tables sit under one fixed `likert` element. The receiver has one place to look, and the schema still
names each question.

Data model. The question types are the same as in A3:

```json
"properties": {
  "likert": { "type": "object", "properties": {
    "hvorEnigErDuIDette": { "type": "object", "properties": {
      "detVarLettAaFinneFremITjenesten": { "$ref": "#/$defs/HvorEnigErDuIDetteSporsmal" },
      "jegFikkSvarRaskt":                { "$ref": "#/$defs/HvorEnigErDuIDetteSporsmal" }
    }},
    "anbefaling": { "type": "object", "properties": {
      "villeDuAnbefaltTjenestenTilAndre": { "$ref": "#/$defs/AnbefalingSporsmal" }
    }}
  }}
}
```

Layout. As A3, with `likert.` in front of every binding, such as
`"jegFikkSvarRaskt": "likert.hvorEnigErDuIDette.jegFikkSvarRaskt.svar"`.

Submitted data:

```xml
<likert>
  <hvorEnigErDuIDette>
    <detVarLettAaFinneFremITjenesten>
      <svar>1</svar>
      <svartekst>Helt enig</svartekst>
      <sporsmal>Det var lett å finne frem i tjenesten</sporsmal>
    </detVarLettAaFinneFremITjenesten>
    <jegFikkSvarRaskt>
      <svar>dontKnow</svar>
      <svartekst>Vet ikke</svartekst>
      <sporsmal>Jeg fikk svar raskt</sporsmal>
    </jegFikkSvarRaskt>
  </hvorEnigErDuIDette>
  <anbefaling>
    <villeDuAnbefaltTjenestenTilAndre>
      <svar>ja</svar>
      <svartekst>Ja</svartekst>
      <sporsmal>Ville du anbefalt tjenesten til andre?</sporsmal>
    </villeDuAnbefaltTjenestenTilAndre>
  </anbefaling>
</likert>
```

## Pros and cons

### At a glance

|                                      | A1: one shared list                           | A2: one list per table                        | A3: one field per question              | A4: fields under one element                      |
| ------------------------------------ | --------------------------------------------- | --------------------------------------------- | --------------------------------------- | ------------------------------------------------- |
| Where a question's identity is       | In values (`category`, `id`)                  | Table in element name, question in `id`       | In element names                        | In element names                                  |
| What an element is                   | Explicit, fixed element names                 | Table implicit, question explicit             | Implicit, from the level in tree        | Container explicit, tables and questions implicit |
| New question                         | New row, same schema                          | New row, same schema                          | New field, new schema                   | New field, new schema                             |
| New table                            | New list element, same schema                 | New field, new schema                         | New object, new schema                  | New object, new schema                            |
| Receiver work on a change            | None                                          | On a new table                                | On a new table or question              | On a new table or question                        |
| Allowed questions and answers        | Only in the layout                            | Only in the layout                            | In the schema                           | In the schema                                     |
| Removing a hidden table's answers    | Needs a component class                       | Works with existing code                      | Works with existing code                | Works with existing code                          |
| Required per question in app-backend | Needs a validator or a `BaseComponent` change | Needs a validator or a `BaseComponent` change | Works with existing code                | Works with existing code                          |
| Allowed answer values in app-backend | Needs a validator                             | Needs a validator                             | Only with XSD validation on             | Only with XSD validation on                       |
| Expressions that use an answer       | Not possible, the path is not stable          | Not possible, the path is not stable          | Possible                                | Possible                                          |
| Order in the data                    | The order of the answers                      | Tables fixed, questions as answered           | Fixed, by the schema                    | Fixed, by the schema                              |
| Language stored                      | Per table                                     | Per table                                     | No                                      | No                                                |
| New platform code                    | Mostly in app-backend                         | App-backend (validation) and app builder      | Mostly in app builder and layout schema | Mostly in app builder and layout schema           |

### A1: One list that all tables share

- Good, because it fulfills D1: one parser works for all surveys and all versions.
- Good, because the role of each element is explicit, and question and answer texts are in the data (D2).
- Bad, because it does not fulfill D4 with existing code. Every table binds the whole list, so a hidden table's
  answers are kept while another table is shown. A component class in app-backend must report only the table's own
  row. It finds that row by reading `category` in the data, so which data a table owns depends on values in the data,
  not only on its bindings. No component class does that today.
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
  silently. Two tables with the same `category` own the same row, so a visible table keeps the answers of a hidden
  one.
- Bad, because rules cannot refer to an answer: its path depends on the order of the answers.

### A2: One list per table

- Good, because it fulfills D4 with existing code: each table binds its own path.
- Good, because a new question does not change the schema, and the same parser reads every table.
- Good, because it matches the 15 apps in production, where each table has its own list.
- Bad, because it does not fully fulfill D1: a new table gives a new element name and a new XSD.
- Bad, because the role of a table is implicit. Only the schema says that `<hvorEnigErDuIDette>` is a Likert table.
- Bad, because it does not fulfill D3 with existing code. Each table binds its own list, so one answer satisfies the
  required check for the whole table. Checking each question needs a validator, as in A1.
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
- Bad, because it keeps the cons of A3: the `enum` that app-backend does not enforce by default, answers lost in
  drafts, and one binding name per question.
- Bad, because the schema still changes when questions are added or removed (D1).
- Bad, because the role of the questions is still implicit.

## Open questions

1. What should the data model describe: the shape of the answers (A1) or the survey itself (A3)? Are there receivers
   that read surveys from several apps in the same format, and who are they? Or can receivers handle work on a new
   table (A2) or a new question (A3)?
2. Who builds the app-backend support for the chosen alternative?
3. Should unanswered questions be in the data, so that the receiver sees what was asked?
4. Should the table's heading and scale be stored with the answers?
5. Should the language be stored per table or per question, and should texts be written again on a language switch?
6. Should the existing `Likert` and the new table share one format in time?
