import { mapEnumToOptions } from '@abp/ng.core';

export enum DocumentStatus {
  Uploaded = 1,
  Accepted = 2,
  Rejected = 3,
  Pending = 4,
  Scanning = 5,
  Quarantined = 6,
  UploadLost = 7,
}

export const documentStatusOptions = mapEnumToOptions(DocumentStatus);
