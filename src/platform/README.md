# Platform services

Services that apps and other Altinn services call, and that all service owners share. They run in the
[platform cluster](../../docs/infrastructure/environments.md#platform-cluster) or in
[DIS Core](../../docs/infrastructure/environments.md#dis-core). The
[src folder ADR](../../docs/adr/2026-10-27-src-folder-organization.md) moves the rest of our platform services here
over time.

- [Storage](storage/README.md) stores the instances of apps, with their data elements and instance events.
- [Receipt](receipt/README.md) shows a user the receipt for an instance they have submitted.
- [Legacy PDF generator](legacy-pdf/README.md) makes PDFs of forms archived from Altinn 2 for Storage.
