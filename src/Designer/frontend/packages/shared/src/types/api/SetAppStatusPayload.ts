import type { BuildAppStatus } from '../AppStatus';

export type OtherAppMetadataChanges = 'Include' | 'Discard';

export type SetAppStatusPayload = {
  status: BuildAppStatus;
  otherChanges?: OtherAppMetadataChanges;
};
