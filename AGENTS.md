# PenguinTools guidance

## Goal

Preserve the [CLI and library contracts](docs/architecture.md) outside the requested change.
Keep credentials, proprietary samples, private details and private links out of public artifacts.

## Deliverables

Include relevant tests and update the owning documentation for changed usage or contracts.
Use `MessageDescriptor`, `Msg` and `MsgKeys` for diagnostics with matching keys in both `locales/` catalogs.
Respect each project's SDK and [.editorconfig](.editorconfig). Use Conventional Commits.
Treat repositories under `External/` as separate dependencies.

## Acceptance criteria

Verify affected [builds](docs/development.md) and [tests](docs/testing.md), including representative
success and failure cases. Check changed diagnostics in both languages. Report fixture coverage skipped
because local samples are unavailable.
