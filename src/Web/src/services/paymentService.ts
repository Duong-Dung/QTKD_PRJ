import { apiRequest, getWorkflowTimeline } from './api';
import type {
  CreatePaymentAdjustmentRequest,
  CreatePaymentStatementRequest,
  PaymentCalculationPreviewDto,
  PaymentStatementDto,
} from '../types/payment';
import type { WorkflowTimelineDto } from '../types/workflow';

export const paymentService = {
  async getByContract(contractId: string): Promise<PaymentStatementDto[]> {
    const qs = new URLSearchParams({ contractId });
    return apiRequest<PaymentStatementDto[]>(`/api/v1/payments?${qs.toString()}`);
  },

  async getById(id: string): Promise<PaymentStatementDto> {
    return apiRequest<PaymentStatementDto>(`/api/v1/payments/${id}`);
  },

  async create(payload: CreatePaymentStatementRequest): Promise<PaymentStatementDto> {
    return apiRequest<PaymentStatementDto>('/api/v1/payments', {
      method: 'POST',
      body: JSON.stringify(payload),
    });
  },

  async preview(payload: CreatePaymentStatementRequest): Promise<PaymentCalculationPreviewDto> {
    return apiRequest<PaymentCalculationPreviewDto>('/api/v1/payments/preview', {
      method: 'POST',
      body: JSON.stringify(payload),
    });
  },

  async reconcile(id: string, confirmationNote: string): Promise<PaymentStatementDto> {
    return apiRequest<PaymentStatementDto>(`/api/v1/payments/${id}/reconcile`, {
      method: 'POST',
      body: JSON.stringify({ confirmationNote }),
    });
  },

  async submit(id: string, comment?: string): Promise<PaymentStatementDto> {
    const idempotencyKey = `pay-submit-${id}-${Date.now()}`;
    return apiRequest<PaymentStatementDto>(`/api/v1/payments/${id}/submit`, {
      method: 'POST',
      headers: {
        'Idempotency-Key': idempotencyKey,
      },
      body: JSON.stringify({ comment }),
    });
  },

  async cancel(id: string, reason: string): Promise<PaymentStatementDto> {
    return apiRequest<PaymentStatementDto>(`/api/v1/payments/${id}/cancel`, {
      method: 'POST',
      body: JSON.stringify({ reason }),
    });
  },

  async createAdjustment(id: string, payload: CreatePaymentAdjustmentRequest): Promise<PaymentStatementDto> {
    return apiRequest<PaymentStatementDto>(`/api/v1/payments/${id}/adjustments`, {
      method: 'POST',
      body: JSON.stringify(payload),
    });
  },

  async getWorkflowTimeline(statementId: string): Promise<WorkflowTimelineDto | null> {
    try {
      return await getWorkflowTimeline('PaymentStatement', statementId);
    } catch {
      return null;
    }
  },
};
