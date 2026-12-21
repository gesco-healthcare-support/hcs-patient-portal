import type { PagedAndSortedResultRequestDto } from '@abp/ng.core';

export interface ExternalLoginDto {
  id?: string;
  name?: string | null;
  surname?: string | null;
  email?: string | null;
  roles?: string[];
  firmName?: string | null;
  isActive?: boolean;
  emailConfirmed?: boolean;
  creationTime?: string;
}

export interface ExternalLoginSetActiveDto {
  isActive?: boolean;
}

export interface GetExternalLoginsInput extends PagedAndSortedResultRequestDto {
  filterText?: string | null;
  isActive?: boolean | null;
}
