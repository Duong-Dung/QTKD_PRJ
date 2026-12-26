import { apiRequest } from './api';

export type AnnotationStatus = 'Open' | 'Resolved';

export interface AttachmentAnnotationDto {
  id: string;
  attachmentId: string;
  contractId: string;
  addendumId?: string | null;
  workflowInstanceId?: string | null;
  pageNumber: number;
  posX: number;
  posY: number;
  width?: number | null;
  height?: number | null;
  content: string;
  status: AnnotationStatus;
  authorUserId: string;
  authorName: string;
  resolvedByUserId?: string | null;
  resolvedByName?: string | null;
  resolvedAt?: string | null;
  createdAt: string;
}

export interface CreateAnnotationPayload {
  pageNumber: number;
  posX: number;
  posY: number;
  width?: number | null;
  height?: number | null;
  content: string;
  workflowInstanceId?: string | null;
}

function basePath(contractId: string, attachmentId: string, addendumId?: string | null) {
  return addendumId
    ? `/api/v1/contracts/${contractId}/addenda/${addendumId}/attachments/${attachmentId}/annotations`
    : `/api/v1/contracts/${contractId}/attachments/${attachmentId}/annotations`;
}

export const annotationService = {
  getOpenCounts(contractId: string, addendumId?: string | null) {
    const query = addendumId ? `?addendumId=${encodeURIComponent(addendumId)}` : '';
    return apiRequest<Record<string, number>>(
      `/api/v1/contracts/${contractId}/annotation-counts${query}`,
    );
  },

  list(contractId: string, attachmentId: string, addendumId?: string | null) {
    return apiRequest<AttachmentAnnotationDto[]>(
      basePath(contractId, attachmentId, addendumId),
    );
  },

  create(
    contractId: string,
    attachmentId: string,
    payload: CreateAnnotationPayload,
    addendumId?: string | null,
  ) {
    return apiRequest<AttachmentAnnotationDto>(
      basePath(contractId, attachmentId, addendumId),
      {
        method: 'POST',
        body: JSON.stringify(payload),
      },
    );
  },

  updateStatus(
    contractId: string,
    attachmentId: string,
    annotationId: string,
    status: AnnotationStatus,
    addendumId?: string | null,
  ) {
    return apiRequest<AttachmentAnnotationDto>(
      `${basePath(contractId, attachmentId, addendumId)}/${annotationId}/status`,
      {
        method: 'PATCH',
        body: JSON.stringify({ status }),
      },
    );
  },

  remove(
    contractId: string,
    attachmentId: string,
    annotationId: string,
    addendumId?: string | null,
  ) {
    return apiRequest<void>(
      `${basePath(contractId, attachmentId, addendumId)}/${annotationId}`,
      {
        method: 'DELETE',
      },
    );
  },
};
