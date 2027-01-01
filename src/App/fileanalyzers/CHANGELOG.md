# Changelog

All notable changes to the Altinn.FileAnalyzers package will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).
Entries should describe only user-facing functionality in clear, user-friendly language; omit implementation details that do not affect how people use the product.
Section ordering: Added, Changed, Fixed, Removed, Security, Deprecated.

## [Unreleased]

### Changed

- Requires `Altinn.App.Core` 9.0.0-preview.19 or later. ([#22694](https://github.com/Altinn/altinn-studio/pull/22694))

## [9.0.0-preview.2] - 2026-12-18

### Changed

- The "file type not allowed" error from the MIME type validator is now in the user's language. Change it with the text key `validation_errors.file_content_type_not_allowed`, which can use parameters such as `filename`. ([#16705](https://github.com/Altinn/altinn-studio/issues/16705))
- Altinn.FileAnalyzers now targets .NET 11 and requires `Altinn.App.Core` 9.0.0-preview.10 or later. Move your app to `net11.0` and upgrade `Altinn.App.Core` before taking this version.

### Fixed

- The MIME type validator no longer rejects files such as `.xls`, `.ppt` and `.xml` whose content matches their extension, when the content type Studio sets for the extension, such as `application/vnd.ms-excel`, is allowed. ([#21700](https://github.com/Altinn/altinn-studio/pull/21700))

## [9.0.0-preview.1] - 2026-09-09

### Changed

- Altinn.FileAnalyzers now builds on version 9 of the Altinn app libraries and targets .NET 10. Upgrade your app to `Altinn.App.Core` 9 before taking this version; apps still on version 8 should stay on Altinn.FileAnalyzers 8.0.0.
