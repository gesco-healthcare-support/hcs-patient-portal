import { RestService, Rest } from '@abp/ng.core';
import { Injectable, inject } from '@angular/core';
import type { IActionResult } from '../microsoft/asp-net-core/mvc/models';

@Injectable({
  providedIn: 'root',
})
export class CaseTrackerFormsService {
  private restService = inject(RestService);
  apiName = 'Default';
  

  getDoctorPacket = (officeId: string, ifNoneMatch: string, cancellationToken: any, config?: Partial<Rest.Config>) =>
    this.restService.request<any, IActionResult>({
      method: 'GET',
      url: `/api/integration/offices/${officeId}/forms/doctor-packet`,
    },
    { apiName: this.apiName,...config });
  

  getOffices = (cancellationToken: any, config?: Partial<Rest.Config>) =>
    this.restService.request<any, IActionResult>({
      method: 'GET',
      url: '/api/integration/offices',
    },
    { apiName: this.apiName,...config });
  

  getPatientPacket = (officeId: string, ifNoneMatch: string, cancellationToken: any, config?: Partial<Rest.Config>) =>
    this.restService.request<any, IActionResult>({
      method: 'GET',
      url: `/api/integration/offices/${officeId}/forms/patient-packet`,
    },
    { apiName: this.apiName,...config });
}