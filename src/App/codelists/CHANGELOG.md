# Changelog

All notable changes to the Altinn.Codelists package will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).
Entries should describe only user-facing functionality in clear, user-friendly language; omit implementation details that do not affect how people use the product.
Section ordering: Added, Changed, Fixed, Removed, Security, Deprecated.

## [Unreleased]

### Changed

- Requires `Altinn.App.Core` 9.0.0-preview.19 or later. ([#22694](https://github.com/Altinn/altinn-studio/pull/22694))

## [9.0.0-preview.2] - 2026-11-11

### Changed

- Altinn.Codelists now targets .NET 11 and requires `Altinn.App.Core` 9.0.0-preview.10 or later. Move your app to `net11.0` and upgrade `Altinn.App.Core` before taking this version.

### Fixed

- Apps on `Altinn.App.Core` 9.0.0-preview.10 no longer fail at startup with a `TypeLoadException` for `GetAppOptions` when they call `AddAltinnCodelists()`.

### Fixed

- SSB code lists can recover from temporary service failures without leaving dropdowns empty until the next day. ([#21287](https://github.com/Altinn/altinn-studio/issues/21287))

## [9.0.0-preview.1] - 2026-09-09

### Changed

- Altinn.Codelists now builds on version 9 of the Altinn app libraries and targets .NET 10. Upgrade your app to `Altinn.App.Core` 9 before taking this version; apps still on version 8 should stay on Altinn.Codelists 8.0.3.
