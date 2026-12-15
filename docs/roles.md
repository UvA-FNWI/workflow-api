# Roles

Roles define what a user can see and do within a workflow instance. Every workflow has its own set of roles, defined as YAML files in `Common/Roles/`.

## How roles work

A role is assigned to a user in two ways:

| Type | How it's assigned | Example |
|------|-------------------|---------|
| **Global role** | Resolved by one or more configured external role providers | `Coordinator`, `Admin` |
| **Instance role** | Derived from `User`-typed properties on the workflow instance | `Student`, `Supervisor`, `Examiner` |

The special role `Registered` is automatically assigned to every authenticated user.

External role providers are optional integrations. The core does not assume a specific directory or institution. A deployment may choose to provide global roles from:
### Instance roles

When a workflow instance has a property of type `User` (e.g., `Student`, `Supervisor`), the system checks whether the current user matches the value. If so, the **property name becomes the role name**. This means:

- If the instance's `Student` property contains your user ID → you get the `Student` role
- If the instance's `Supervisor` property contains your user ID → you get the `Supervisor` role

### Inheritance

Roles can inherit permissions from other roles using `inheritFrom`:

```yaml
name: Secretary
inheritFrom: [Admin, BoardMember]
```

This means `Secretary` gets all the actions defined in `Admin` and `BoardMember`, plus any actions defined on `Secretary` itself.

## Creating a role

Create a YAML file in `Common/Roles/{RoleName}.yaml`:

```yaml
# yaml-language-server: $schema=../../../Schemas/Role.json
name: MyRole
title: { en: "My Role", nl: "Mijn Rol" }
actions:
  - type: View
```

### Available properties

| Property | Required | Description |
|----------|----------|-------------|
| `name` | ✅ | Identifier for the role. Must match the filename and be in **PascalCase** |
| `title` | | Display name shown in the UI. Can be a string or bilingual `{ en, nl }` |
| `inheritFrom` | | List of other role names to inherit actions from |
| `actions` | | List of permitted actions (see [Action types](#action-types) below) |
| `assignable` | | Whether users can be manually assigned this role |
| `shortName` | | Short abbreviation (e.g., for display in compact views) |
| `notifications` | | List of notification types this role receives (e.g., `NewInstanceMessage`) |

### Action types

Each action in the `actions` list has a `type` and optional scope:

| Action type | Description |
|-------------|-------------|
| `View` | Can view form submissions |
| `Preview` | Can explore explicitly granted forms with temporary answers, without reading saved responses or submitting |
| `Submit` | Can submit forms |
| `Edit` | Can edit existing submissions |
| `Undo` | Can undo eligible form submissions or executable actions. This reverses correlated workflow events and cancels pending jobs, but does not reverse completed external effects |
| `Execute` | Can trigger executable actions |
| `ViewAdminTools` | Can use workflow and instance admin tools, including operations such as recalculating steps |
| `AccessGlobalAdminTools` | Can open Develop, manage configuration, and view migration history |
| `ViewHidden` | Can view hidden properties |
| `ViewUsers` | Can view user information |
| `ViewStates` | Can view workflow state details |
| `Delete` | Can delete instances |
| `AddMessages` | Can add instance and field message threads |
| `ViewMessages` | Can read instance and field message threads |
| `AssignMessages` | Can assign messages |
| `CreateInstance` | Can create new workflow instances |
| `CreateRelatedInstance` | Can create related instances |
| `ImpersonateRoles` | Can act as a workflow role within an instance |
| `ImpersonateUsers` | Can act as another user |
| `ViewCorrespondence` | Can view correspondence on an instance |
| `ExportInstancePdf` | Can download PDF exports when enabled on the workflow type |
| `Preview` | Can open read-only form previews configured on the workflow type |

`AccessGlobalAdminTools` and `ImpersonateUsers` come from `Common/Roles/` in the default configuration, even in previews.
The validator rejects fields such as `condition`, `workflowDefinition`, `form`, and `steps` on both actions.

Actions can be scoped to specific forms or steps:

```yaml
actions:
  - type: View
    form: Request          # Only for the "Request" form
  - type: Submit
    form: Comment
    steps: [Review]        # Only during the "Review" step
```

For `Undo`, use `form` to scope form submissions or `name` to scope executable actions; `steps` can limit either operation type.

### Form previews

Grant preview access with a workflow action, using the same role and form matching
as View, Edit, Submit and Execute.

```yaml
# Project workflow Actions.yaml
globalActions:
  - roles: [SecondAssessor]
    type: Preview
    forms: [AssessmentExaminer]
    label:
      en: View assessment criteria
      nl: Bekijk beoordelingscriteria
```

The optional label changes the preview button text. A form uses the custom label
when its matching Preview actions agree on it. A button that opens multiple forms
uses the custom label when all those forms share it, and otherwise uses the default.

Preview global actions cannot be step-scoped. They remain available before and after
submission. The instance page still requires its normal View permission. Preview
opens each form separately and discards temporary answers on close or form switch.
It never saves, uploads, submits, creates users, or runs effects. Saved answers for
the selected form and its sources are excluded; already-readable project details
may supply conditions and defaults. Add grants explicitly to enable the feature.

### Hidden answers

Set `visibility: Hidden` on a property to hide its answer from roles without a
matching `ViewHidden` grant. For example, in the assessment entity:

```yaml
properties:
  - name: PreliminaryGrade
    type: Double!
    visibility: Hidden
```

In the parent workflow's actions, grant access to that property for selected roles:

```yaml
actions:
  - type: ViewHidden
    roles: [Reader, Supervisor]
    forms: [AssessmentFirstReader, AssessmentSecondReader]
    propertyDefinition: PreliminaryGrade
```

Students can keep their normal `View` access to those forms while the preliminary
grade remains hidden. Readers who enter the grade also need the `ViewHidden` grant.
Other hidden properties in the same form require their own grants.

Omit `propertyDefinition` to reveal all hidden answers in the specified forms.
Use `form: <All>` to target every form. A property-only grant without `form` or
`forms` applies to that property name across the workflow's forms; include forms
to distinguish answers in different assessments. `ViewHidden` supplements normal
form access and does not grant `View`, `Submit`, or `Edit` permissions.

Hidden answers have `isVisible: false` and no value, files, choices, validation
message, or change history. The same rule applies to historical summaries and
individual numeric assessment results. Historical access uses the viewer's current
roles and role preview, with permission conditions evaluated against the snapshot.
A combined hidden answer requires access
to the property in every contributing form. For `results.type: Source`, the answer
and its file references come from the configured source property, using a grant
on a form that targets that property. Numeric rows always require access to the
actual contributing forms, independently of source-answer access.
Internal calculations and aggregate grades are
unchanged. This controls form answer output; explicitly configured templates,
overview fields, exports, and other uses of the property need their own access
configuration.

### Persistent step actions

Set `persistent: true` to keep an action available during and after its linked step.
Buttons stay in the matching step cards. Define it in a step's `actions` (linked
automatically) or in `globalActions` with a `steps` list:

```yaml
actions:
  - type: View
    roles: [Reviewer]
    form: Request
    persistent: true
```

Roles, conditions and applicable hard deadlines, including parent deadlines, still
apply. Existing exemptions for `View` and actions without linked steps are unchanged.
Future steps remain unavailable, and resetting a step may remove access.

## Well-known roles

> ⚠️ **Important:** The following role names have special meaning in the frontend UI. If your workflow uses equivalent concepts, **use these exact names** to ensure correct UI behavior.

| Role name | Frontend behavior |
|-----------|-------------------|
| `Student` | The progress bar label says "Here's where you are in the process" instead of "This is how far the student is" |

## Naming conventions

- Use **PascalCase** for role names (e.g., `Student`, `Supervisor`, `SecondReviewer`)
- Use **English** names
- The filename must match the role name: `Student` → `Student.yaml`
- The `name` field inside the YAML must also match the filename

## Examples

### Minimal role (no special permissions)

```yaml
name: Student
```

### Role providers in practice

One deployment might fetch global roles from a university directory. Another might map them from Azure AD groups or a custom HR system. The workflow engine only cares about the resulting role names.

### Role with view permissions

```yaml
name: Examiner
actions:
  - type: View
```

### Role with admin access and inheritance

```yaml
name: SuperAdmin
title: SuperAdmin
inheritFrom: [Admin, BoardMember]
actions:
  - type: ViewAdminTools
  - type: ViewMessages
```

### Role with scoped form permissions

```yaml
name: LimitedMember
title: { en: "Board member (limited)", nl: "Bestuurslid (beperkt)" }
actions:
  - type: View
    form: Request
  - type: View
    form: Decision
  - type: Submit
    form: Comment
  - type: Edit
    form: Comment
```
