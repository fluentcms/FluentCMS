# The content type builder: decisions

The admin half of the content types plugin (issue #4313), drawn on 30 December 2026 for the maintainer's approval. It stands on [decision record 0017](../../docs/decisions/0017-runtime-content-types.md) and on the schema classes of the SDK and core: every option on a screen is a member of `SchemaType`, `SchemaField` or a setting descriptor of a field type. Nothing of the builder exists in the admin yet, so every screen and text is new. [`index.html`](index.html) lists each page with its states, in the groups whose names begin with "Content types".

## The screens

| File | Route | What it shows |
| --- | --- | --- |
| `types.html` | `types` | The list, by kind; the retired types; the export; deleting a type for good |
| `types-new.html` | `types/new` | Kind, names, locales and scope of a new type |
| `types-create.html` | `types/{name}` | The new type with its first fields, and creating it |
| `types-type.html` | `types/{name}` | The fields in order, the palette, moving, tabs and groups, the settings |
| `types-component.html` | `types/{name}` | The settings of a component, and why they are fixed |
| `types-form.html` | `types/{name}` | The same fields as the form an editor meets, with their widths |
| `types-field.html` | `types/{name}` | The form of one field, for each field type and each refusal |
| `types-review.html` | `types/{name}` | What a change does, a refused change, a failed save, a conflict |
| `types-retire.html` | `types/{name}` | The retired fields; retire, restore and delete for good |
| `types-retired.html` | `types/{name}` | A retired type, and a type while it is deleted |
| `types-import.html` | `types/import` | The import: file, plan, refusal, result |
| `types-read-only.html` | `types/{name}` | A type of the host's code |
| `types-reader.html`, `types-maker.html` | `types` | What `types.read` alone shows; what `types.manage` shows without `types.delete` and `types.import` |
| `types-states.html` | `types`, `types/{name}` | Loading, failed, nothing made yet, no match, limit reached, no such type |
| `types-narrow.html` | | Twelve of them at 390 |

The sample is the instance of the other mockups with eight types made in the admin. Case studies has 42 entries, 2 of them in the trash; the retired Press releases keeps 128. The plugin `acme-maps` and its field type are invented.

## Who sees what

| Permission | What it opens |
| --- | --- |
| `types.read` | The menu item, the list, every type and field to look at, and the export |
| `types.manage` | New type, every change, retire and restore |
| `types.delete` | "Delete for good…" on a retired field or type |
| `types.import` | "Import…" |

An action a caller may not take is left out, not greyed. Where that leaves a gap a person would wonder about, one line says it ("Your role cannot delete a field for good."). Without `types.read` there is no menu item.

## Decided

| # | Decided | Why |
| --- | --- | --- |
| T1 | The type is edited as a draft in the browser. "Review and save" shows the plan, and one request saves the type with all its fields, as one version. Leaving with changes asks first. | A saved change is live in every site at once. Each drag of a field would otherwise be a new version of the model and a new API for clients, and a save of several changes could stop halfway. |
| T2 | Every save shows the plan first, a harmless one too. It is sorted by consequence: refused, what to know first with its counts, what changes no entry. | The plan is the only moment before a live change, and a person who always sees it learns what is safe. |
| T3 | What the plan says of one switch also stands under that switch in the form of the field ("18 of the 42 entries have no value."). | The answer is wanted where the decision is taken, not after. |
| T4 | What an entry has fixed is shown, off, with "Fixed since the first entry." The type of a field stands over its form with what to do instead: add a new field with a name of its own and retire this one. | A control that vanished would be looked for, and one that failed at the save would be too late. |
| T5 | A new type is created with its first save, fields included. Until then it says "Not created yet". The page of a new type says what its first entry will fix. | A type without fields would be live and useless. |
| T6 | The list of fields has the parts of the entry form: above the tabs, each tab, its groups. Handle and arrow buttons move a field in its part; "Move to…" moves it to another tab or group. | The order, the tab and the group are one question: where does the editor meet the field? |
| T7 | A tab or a group is there as long as a field is in it. It is made by moving or adding a field to it, and there are no empty ones. | The schema has no tab of its own, only the name on each field. |
| T8 | "Form" beside "List" shows the same fields at their widths in the twelve columns. It is a sketch without controls. Choosing a box sets its width and place. | Widths make sense only side by side. The real form belongs to core, and an admin half cannot draw it. |
| T9 | A field opens in a wide drawer with General (what it is), Rules (what a value must hold to) and Form (where and when an editor meets it). A tab counts its problems. | The list stays in place behind it, and most visits need one of the three. |
| T10 | Core's field types get controls made for them. A type the builder does not know is drawn from its descriptors: the key as words, a control by kind, the server's message for a refused value. | A plugin's field type works on the first day, and the common ones read better than their keys. |
| T11 | `Hidden` and `ReadOnly` stand closed under "For a value that a program writes". | Nearly nobody who defines a type here needs them, and turning one on by mistake hides the field. |
| T12 | The builder edits conditions of one level: all of, or any of, some comparisons. A deeper one, which an import can bring, is shown in words and stays until it is replaced. | Nested groups would make the common case hard to read. |
| T13 | "Indexed" is called "Fast filters and sorting" in the form of the field, and the list says "Indexed". | Every field can be filtered; the index changes only the speed. |
| T14 | Retire is a plain primary button in a dialog that says what is lost now and kept. Only "Delete for good" is red. It stands only beside something already retired. | The two steps should not look alike, since only one of them cannot be undone. |
| T15 | Retire, restore and delete are requests of their own, outside the draft of T1. | They answer at once, and a retire hidden among other changes is easily missed. So a retire does not wait for "Review and save". |
| T16 | Deleting a type that has entries asks for its name to be typed. A field, or a component nothing holds, asks once. | It is the one action here that destroys whole entries. No other dialog of the folder asks for it: this is the one exception. |
| T17 | A retire that is refused opens a dialog that names each use and links to it. The action is not greyed. | A grey item cannot say why. |
| T18 | With a moved version the page compares by field. Changes that do not meet go together after another look at the plan. For a field both changed, the user chooses one side. Nobody's work is overwritten silently or lost. | The version covers every type, so a conflict is often about another one; then the page reads the new version and goes on without asking. |
| T19 | An import is a page with the same plan as a save. It is taken whole or not at all, and it names what stays as it is. | An import is the same act as a save, only larger. |
| T20 | "Content types" is the first item under Administration and stands for the whole instance (`InstanceOnly`). | Types are shared by all sites, and other settings there, such as roles, name them. |
| T21 | The target of a relation and the component of a component field are fixed once the type has an entry, like the type of the field. | The values that are stored would not fit another one. |
| T22 | An option or a block that entries hold may be removed. The plan counts the entries that hold it; they keep it until their next save, which asks for another. | It is a tightened rule like a shorter length, and it loses no value. |
| T23 | A component or a block is fixed once a type that holds it has an entry. Its settings name that type. | The check reads the schema and the counts of entries, never the values, so its answer is quick and does not change when one entry is edited. |
| T24 | A retired field keeps its name, and its former names, until it is deleted for good. A new or renamed field that takes one is refused in its form, which names the retired field and offers to restore it. | The values are stored for that field, and a restore can then never fail over its name. |
| T25 | The export needs `types.read` and no permission of its own. | The file holds nothing that this permission does not show. |

## The controls of a field

| Setting | Control |
| --- | --- |
| Label, name, help, placeholder, pattern | Text; the name is made from the label until it is written |
| `Multiple`, `Localizable`, `Required`, `Unique`, `Indexed`, `Searchable`, ordered | Switch |
| Lengths, minimum, maximum, `precision`, `scale` | Number; a length counts items for a list and blocks for a blocks field |
| `options` | A list in order, each line a text |
| `blocks`, `accept` | Checkboxes |
| `source`, `component`, the target of a relation | A choice of what exists |
| Default value | The control of the field type; None is a choice |
| A plugin's setting | `String` and `FieldReference`: text or a choice of fields; `Boolean`: switch; `Integer`, `Decimal`: number; `StringList`: a list in order |

## The keyboard

Tab goes through the fields: handle, name, up, down, menu. Space on a handle lifts a field, the arrows move it, Space drops it and Escape puts it back; a status says each step. Enter on a name opens its form, Escape closes it, and focus returns to the name. In the palette the search has focus and Tab goes to the types. Ctrl+S opens the plan. A dialog that destroys something opens on Cancel, or on the name to type. After a retire, focus goes to the next field.

## Rules of design.css

All under "The content types half" at the end of the file: `.admin-mark`, `.admin-parts` with `.admin-part`, `.admin-field-rows` with `.admin-field-row`, `.admin-box`, `.admin-palette`, `.admin-type-drawer`, `.admin-foot-space`, `.admin-lead`, `.admin-told`, `.admin-condition`, `.admin-condition-join`, `.admin-plan`, `.admin-plan-title`, and a distance for a line of text in `.admin-card-lead`. The table that stacks (`.admin-queue`) is the one of the workflows half. No icon, font or package is new.

## What the API still needs for these screens

- `POST /types` and `PATCH /types/{name}`: the type with all its fields in one request (T1); `POST /types/plan` answers for the same body.
- `GET /types/{name}`: how many entries, with published, drafts and trash; what refers to the type; the limits, with how much is used; whether a field's index is being built.
- `GET /types`: for a component or a block, in how many types it is held.
- `POST /types/plan`: each change with its field and its effect, the refusals with their codes, and the counts, those of a removed option or block among them; the same answer for an import.
- The 409 of a moved version: who saved and when, so that the page can name them.
- Retire: a refusal that lists every use. Delete: the id of its job.
