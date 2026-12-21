import type { ExternalLoginDto, ExternalLoginSetActiveDto, GetExternalLoginsInput } from './models';
import { RestService, Rest } from '@abp/ng.core';
import type { PagedResultDto } from '@abp/ng.core';
import { Injectable, inject } from '@angular/core';

@Injectable({
  providedIn: 'root',
})
export class ExternalLoginsService {
  private restService = inject(RestService);
  apiName = 'Default';
  

  getList = (input: GetExternalLoginsInput, config?: Partial<Rest.Config>) =>
    this.restService.request<any, PagedResultDto<ExternalLoginDto>>({
      method: 'GET',
      url: '/api/app/external-logins',
      params: { filterText: input.filterText, isActive: input.isActive, sorting: input.sorting, skipCount: input.skipCount, maxResultCount: input.maxResultCount },
    },
    { apiName: this.apiName,...config });
  

  setActive = (id: string, input: ExternalLoginSetActiveDto, config?: Partial<Rest.Config>) =>
    this.restService.request<any, ExternalLoginDto>({
      method: 'PUT',
      url: `/api/app/external-logins/${id}/active`,
      body: input,
    },
    { apiName: this.apiName,...config });
}