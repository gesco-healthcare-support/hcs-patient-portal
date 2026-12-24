import type { AppointmentDocumentDto, AppointmentDocumentUploadSessionCreateDto, AppointmentDocumentUploadSessionDto, AppointmentDocumentUploadSessionStatusDto } from './models';
import { RestService, Rest } from '@abp/ng.core';
import { Injectable, inject } from '@angular/core';

@Injectable({
  providedIn: 'root',
})
export class DocumentUploadSessionsService {
  private restService = inject(RestService);
  apiName = 'Default';
  

  abort = (appointmentId: string, sessionId: string, config?: Partial<Rest.Config>) =>
    this.restService.request<any, void>({
      method: 'DELETE',
      url: `/api/app/appointments/${appointmentId}/document-uploads/${sessionId}`,
    },
    { apiName: this.apiName,...config });
  

  complete = (appointmentId: string, sessionId: string, config?: Partial<Rest.Config>) =>
    this.restService.request<any, AppointmentDocumentDto>({
      method: 'POST',
      url: `/api/app/appointments/${appointmentId}/document-uploads/${sessionId}/complete`,
    },
    { apiName: this.apiName,...config });
  

  create = (appointmentId: string, input: AppointmentDocumentUploadSessionCreateDto, config?: Partial<Rest.Config>) =>
    this.restService.request<any, AppointmentDocumentUploadSessionDto>({
      method: 'POST',
      url: `/api/app/appointments/${appointmentId}/document-uploads`,
      body: input,
    },
    { apiName: this.apiName,...config });
  

  get = (appointmentId: string, sessionId: string, config?: Partial<Rest.Config>) =>
    this.restService.request<any, AppointmentDocumentUploadSessionStatusDto>({
      method: 'GET',
      url: `/api/app/appointments/${appointmentId}/document-uploads/${sessionId}`,
    },
    { apiName: this.apiName,...config });
  

  uploadChunk = (appointmentId: string, sessionId: string, index: number, config?: Partial<Rest.Config>) =>
    this.restService.request<any, void>({
      method: 'PUT',
      url: `/api/app/appointments/${appointmentId}/document-uploads/${sessionId}/chunks/${index}`,
    },
    { apiName: this.apiName,...config });
}