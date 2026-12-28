# Use Storage-owned references to immutable data element content

- Status: Accepted
- Deciders: Team Altinn Studio
- Date: 20.05.2026

## Result

A2: Every content write goes to a new blob version that Storage records before the upload. The blob path contains the version id and is never overwritten. The data element keeps its id and points at its current version, and only the database commit moves that pointer.

## Problem context

A content write has two parts: upload the blob, then update the data element in the database. The database update should be a short transaction that can check the instance's current state and reject the write. The upload has to stay outside that transaction, because a transaction held open across a remote upload ties locks and connections to the upload's duration.

With one mutable blob path per data element, new content is readable as soon as the upload finishes. If the commit is then rejected, or Storage crashes or loses its database connection before it commits, callers may already have read content the database never accepted, and the metadata no longer describes the blob.

## Decision drivers

- B1: A rejected or failed commit must not expose its uploaded content.
- B2: The database decides which content is current.
- B3: No database transaction is held open during an upload.
- B4: Works with Azurite and avoids Azure-specific blob features.
- B5: Unreferenced content can be found and deleted.

## Alternatives considered

- A1: Use Azure Blob Storage version ids as content references.
- A2: Record a Storage-owned blob version before the upload and use it in the blob path.
- A3: Keep overwriting one blob path per data element.

## Pros and cons

### A1: Azure Blob Storage version ids

- Good, because it meets B1-B3: the database stores the Azure version id it committed.
- Bad, because the model depends on an Azure feature, which Azurite did not support when this was decided (B4).
- Bad, because cleanup has to list Azure versions and compare them with the database, since the newest Azure version is not necessarily the committed one (B5).

### A2: Storage-owned blob versions

- Good, because it meets B1-B4: new content is reachable only once the commit points at it, and the paths are ordinary blob paths.
- Good, because it meets B5: every version has a row, so versions that no data element points at can be found in the database.
- Bad, because Storage keeps a version table and versioned paths, and cleanup must handle rows whose blob is missing.

### A3: Overwrite one blob path

- Good, because it needs no version table and no cleanup of superseded versions.
- Bad, because it fails B1 and B2: a rejected write may already have been read, and a crash after the upload leaves metadata that describes content it did not commit.

## Implementation notes

- Storage inserts one row per version into `storage.dataelementblobversions`, detached (`detachedat` set), before the upload. The commit detaches the previous version, then attaches the new one and sets `dataelements.currentblobversion`. A partial unique index allows one attached version per data element.
- Storage writes blobs to `{appId}/{instanceGuid}/data-elements/{blobVersionId}`, where the id is a GUID in base64url. It returns the id as `DataElement.BlobVersionId`, and as the `ETag` on `GET` and `PUT …/data/{dataGuid}`. [Version-based admission](./2026-05-21-version-based-instance-mutation-admission.md) uses it as the data element's version.
- Storage deletes a staged blob straight away when its commit is rejected. Superseded versions, and the versions of elements deleted through the mutation endpoint, stay detached for workflow retries, and the instance's service owner can read them with `GET …/data/{dataGuid}/versions/{blobVersionId}`. The cleanup job deletes every version that has been detached for 7 days, which also catches staged blobs left by a crash. `DELETE …/data/{dataGuid}` removes the element's versions straight away.
- Data elements written before versioning keep the path `{appId}/{instanceGuid}/data/{dataElementId}` and have no `BlobVersionId` until their next content write, so that write cannot be fenced on a blob version.
