import { mapEnumToOptions } from '@abp/ng.core';

export enum UploadSessionStatus {
  Open = 1,
  Completed = 2,
  Aborted = 3,
  Expired = 4,
}

export const uploadSessionStatusOptions = mapEnumToOptions(UploadSessionStatus);
