import type { LargeUploadsSetInput, LargeUploadsStateDto } from './models';
import { RestService, Rest } from '@abp/ng.core';
import { Injectable, inject } from '@angular/core';

@Injectable({
  providedIn: 'root',
})
export class LargeUploadsService {
  private restService = inject(RestService);
  apiName = 'Default';
  

  get = (officeId: string, config?: Partial<Rest.Config>) =>
    this.restService.request<any, LargeUploadsStateDto>({
      method: 'GET',
      url: `/api/app/large-uploads/${officeId}`,
    },
    { apiName: this.apiName,...config });
  

  set = (officeId: string, input: LargeUploadsSetInput, config?: Partial<Rest.Config>) =>
    this.restService.request<any, LargeUploadsStateDto>({
      method: 'PUT',
      url: `/api/app/large-uploads/${officeId}`,
      body: input,
    },
    { apiName: this.apiName,...config });
}