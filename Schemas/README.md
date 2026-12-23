# JSON schemas

This folder contains JSON schemas for the various YAML files. Generate them by running
`dotnet run` in `UvA.Workflow.SchemaGenerator`. The generator exits with code 1 when it
updates schemas and code 0 when they are already current.

The generator and validator use the API's `AddWorkflowUserSources` registrations.
Each provider registers its name and YAML settings type in its own project.

`PropertyDefinition.json` defines property types, and `Condition.json` defines
conditions, including standalone YAML files in `Conditions/`. Other schemas use
relative `$ref`s to share these definitions. Keep the schema files together when
serving or copying them.

The API serves these files at `/Schemas/{name}.json`. After regenerating schemas,
rebuild the API to copy them into its output directory.

Use at most one check field per condition. Use `and:` or `or:` for a list of
conditions. Each list can contain nested groups, inline checks, and names of
reusable conditions.

Text properties use `control: TextArea`, `Email`, or `Phone`. Omit `control` for
ordinary text. Choice and reference properties
use controls such as `control: RadioList`; embedded objects use `control: InlineEditing`
or `Modal`. The old `multiline`, `variant`, and property `layout` settings are rejected. Form, page, and email layouts retain their existing formats.

File properties declare `prefix`, `allowedTypes`, and `maximumSize` directly. The filename prefix supports templates; omitted limits allow PDF files up to 10,000,000 bytes. For file arrays, the size limit applies to the combined uploaded files. Nested `fileSettings` objects are no longer supported.
