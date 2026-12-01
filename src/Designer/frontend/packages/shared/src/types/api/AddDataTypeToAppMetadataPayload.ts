export type AddDataTypeToAppMetadataPayload = {
  dataTypeId: string;
  taskId: string;
  allowedContributors?: Array<string>;
  allowedContentTypes?: Array<string>;
  minCount?: number;
  actionRequiredToRead?: string;
  actionRequiredToWrite?: string;
};
