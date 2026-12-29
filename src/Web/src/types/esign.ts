export type EsignSessionStatusName =
  | 'Pending'
  | 'Signing'
  | 'Signed'
  | 'Failed'
  | 'Cancelled'
  | string;

export interface EsignSessionDto {
  id: string;
  documentId: string;
  documentType: string;
  documentCode: string;
  documentHash: string;
  providerSessionId?: string | null;
  providerName: string;
  signerName: string;
  signerEmail: string;
  callbackUrl: string;
  status: number;
  statusName: EsignSessionStatusName;
  attemptNumber: number;
  previousSessionId?: string | null;
  sentAt?: string | null;
  signedAt?: string | null;
  failureReason?: string | null;
  lastWebhookEventId?: string | null;
  processedWebhookCount: number;
  createdAt: string;
  updatedAt?: string | null;
}

export interface SendESignRequest {
  documentId: string;
  documentType?: string;
  signerName: string;
  signerEmail: string;
  callbackUrl?: string;
}

export interface RetryESignRequest {
  signerName?: string;
  signerEmail?: string;
  callbackUrl?: string;
}

export interface SimulateESignCallbackRequest {
  status: 'Signed' | 'Failed' | 'Cancelled';
  reason?: string;
  eventId?: string;
}

export interface ESignWebhookResultDto {
  sessionId: string;
  eventId: string;
  sessionStatus: string;
  isDuplicate: boolean;
  message: string;
}
