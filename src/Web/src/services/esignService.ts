import { apiRequest } from './api';
import type {
  ESignWebhookResultDto,
  EsignSessionDto,
  RetryESignRequest,
  SendESignRequest,
  SimulateESignCallbackRequest,
} from '../types/esign';

export const esignService = {
  async getSessionsByDocument(
    documentId: string,
    documentType = 'PaymentStatement',
  ): Promise<EsignSessionDto[]> {
    const qs = new URLSearchParams({ documentType });
    return apiRequest<EsignSessionDto[]>(
      `/api/v1/esign/documents/${documentId}/sessions?${qs.toString()}`,
    );
  },

  async getSessionById(sessionId: string): Promise<EsignSessionDto> {
    return apiRequest<EsignSessionDto>(`/api/v1/esign/sessions/${sessionId}`);
  },

  async sendForSigning(payload: SendESignRequest): Promise<EsignSessionDto> {
    return apiRequest<EsignSessionDto>('/api/v1/esign/sessions', {
      method: 'POST',
      body: JSON.stringify({
        documentType: 'PaymentStatement',
        ...payload,
      }),
    });
  },

  async retrySigning(
    sessionId: string,
    payload?: RetryESignRequest,
  ): Promise<EsignSessionDto> {
    return apiRequest<EsignSessionDto>(`/api/v1/esign/sessions/${sessionId}/retry`, {
      method: 'POST',
      body: JSON.stringify(payload ?? {}),
    });
  },

  async simulateCallback(
    sessionId: string,
    payload: SimulateESignCallbackRequest,
  ): Promise<ESignWebhookResultDto> {
    return apiRequest<ESignWebhookResultDto>(
      `/api/v1/esign/sessions/${sessionId}/simulate-callback`,
      {
        method: 'POST',
        body: JSON.stringify(payload),
      },
    );
  },
};
