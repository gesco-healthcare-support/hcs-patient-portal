import type { FullAuditedEntityDto } from '@abp/ng.core';
import type { DocumentStatus } from './document-status.enum';
import type { UploadSessionStatus } from './upload-session-status.enum';
import type { PacketKind } from './packet-kind.enum';
import type { PacketGenerationStatus } from './packet-generation-status.enum';
import type { RequiredDocumentState } from './required-document-state.enum';
import type { PatientPortalDocumentSource } from './patient-portal-document-source.enum';
import type { IFormFile } from '../microsoft/asp-net-core/http/models';

export interface AppointmentDocumentDto extends FullAuditedEntityDto<string> {
  tenantId?: string | null;
  appointmentId?: string;
  documentName?: string;
  fileName?: string;
  blobName?: string;
  contentType?: string | null;
  fileSize?: number;
  uploadedByUserId?: string;
  status?: DocumentStatus;
  rejectionReason?: string | null;
  responsibleUserId?: string | null;
  rejectedByUserId?: string | null;
  appointmentDocumentTypeId?: string | null;
  otherDocumentTypeName?: string | null;
  isPanelStrikeList?: boolean;
}

export interface AppointmentDocumentUploadSessionCreateDto {
  fileName: string;
  fileSize?: number;
  documentName?: string | null;
  appointmentDocumentTypeId?: string | null;
  otherDocumentTypeName?: string | null;
  isPanelStrikeList?: boolean;
  replaceDocumentId?: string | null;
}

export interface AppointmentDocumentUploadSessionDto {
  sessionId?: string;
  chunkSize?: number;
  totalChunks?: number;
}

export interface AppointmentDocumentUploadSessionStatusDto {
  sessionId?: string;
  status?: UploadSessionStatus;
  fileName?: string;
  fileSize?: number;
  chunkSize?: number;
  totalChunks?: number;
  receivedChunks?: number[];
  missingChunks?: number[];
}

export interface AppointmentPacketDto extends FullAuditedEntityDto<string> {
  tenantId?: string | null;
  appointmentId?: string;
  kind?: PacketKind;
  blobName?: string;
  status?: PacketGenerationStatus;
  generatedAt?: string;
  regeneratedAt?: string | null;
  errorMessage?: string | null;
}

export interface DownloadTicketDto {
  ticket?: string;
  expiresInSeconds?: number;
}

export interface MissingRequiredDocumentDto {
  documentId?: string;
  name?: string;
  state?: RequiredDocumentState;
}

export interface MissingRequiredDocumentsResultDto {
  requiredCount?: number;
  missing?: MissingRequiredDocumentDto[];
}

export interface PatientPortalDocumentDto {
  id?: string;
  source?: PatientPortalDocumentSource;
  fileName?: string;
  contentType?: string;
  createdAt?: string;
  packetKind?: PacketKind | null;
  uploadStatus?: DocumentStatus | null;
}

export interface RejectDocumentInput {
  reason: string;
}

export interface UploadAppointmentDocumentForm {
  documentName?: string | null;
  appointmentDocumentTypeId?: string | null;
  otherDocumentTypeName?: string | null;
  file?: IFormFile;
  isPanelStrikeList?: boolean | null;
}
