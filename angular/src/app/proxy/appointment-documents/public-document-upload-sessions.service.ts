import type { AppointmentDocumentDto, AppointmentDocumentUploadSessionCreateDto, AppointmentDocumentUploadSessionDto, AppointmentDocumentUploadSessionStatusDto } from './models';
import { RestService, Rest } from '@abp/ng.core';
import { Injectable, inject } from '@angular/core';

@Injectable({
  providedIn: 'root',
})
export class PublicDocumentUploadSessionsService {
  private restService = inject(RestService);
  apiName = 'Default';
  

  abort = (documentId: string, verificationCode: string, sessionId: string, config?: Partial<Rest.Config>) =>
    this.restService.request<any, void>({
      method: 'DELETE',
      url: `/api/public/appointment-documents/${documentId}/upload-by-code/${verificationCode}/sessions/${sessionId}`,
    },
    { apiName: this.apiName,...config });
  

  complete = (documentId: string, verificationCode: string, sessionId: string, config?: Partial<Rest.Config>) =>
    this.restService.request<any, AppointmentDocumentDto>({
      method: 'POST',
      url: `/api/public/appointment-documents/${documentId}/upload-by-code/${verificationCode}/sessions/${sessionId}/complete`,
    },
    { apiName: this.apiName,...config });
  

  create = (documentId: string, verificationCode: string, input: AppointmentDocumentUploadSessionCreateDto, config?: Partial<Rest.Config>) =>
    this.restService.request<any, AppointmentDocumentUploadSessionDto>({
      method: 'POST',
      url: `/api/public/appointment-documents/${documentId}/upload-by-code/${verificationCode}/sessions`,
      body: input,
    },
    { apiName: this.apiName,...config });
  

  get = (documentId: string, verificationCode: string, sessionId: string, config?: Partial<Rest.Config>) =>
    this.restService.request<any, AppointmentDocumentUploadSessionStatusDto>({
      method: 'GET',
      url: `/api/public/appointment-documents/${documentId}/upload-by-code/${verificationCode}/sessions/${sessionId}`,
    },
    { apiName: this.apiName,...config });
  

  uploadChunk = (documentId: string, verificationCode: string, sessionId: string, index: number, config?: Partial<Rest.Config>) =>
    this.restService.request<any, void>({
      method: 'PUT',
      url: `/api/public/appointment-documents/${documentId}/upload-by-code/${verificationCode}/sessions/${sessionId}/chunks/${index}`,
    },
    { apiName: this.apiName,...config });
}