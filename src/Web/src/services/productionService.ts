import { apiRequest } from './api';
import type {
  BillingPeriodDto,
  BillingPeriodOverlapResult,
  CreateBillingPeriodRequest,
} from '../types/production';

export const productionService = {
  async getPeriodsByContract(contractId: string): Promise<BillingPeriodDto[]> {
    const qs = new URLSearchParams({ contractId });
    return apiRequest<BillingPeriodDto[]>(`/api/v1/production/periods?${qs.toString()}`);
  },

  async checkOverlap(params: {
    contractId: string;
    fromDate: string;
    toDate: string;
    excludeId?: string;
  }): Promise<BillingPeriodOverlapResult> {
    const qs = new URLSearchParams({
      contractId: params.contractId,
      fromDate: params.fromDate,
      toDate: params.toDate,
    });
    if (params.excludeId) qs.set('excludeId', params.excludeId);
    return apiRequest<BillingPeriodOverlapResult>(
      `/api/v1/production/periods/check-overlap?${qs.toString()}`,
    );
  },

  async createPeriod(payload: CreateBillingPeriodRequest): Promise<BillingPeriodDto> {
    return apiRequest<BillingPeriodDto>('/api/v1/production/periods', {
      method: 'POST',
      body: JSON.stringify(payload),
    });
  },

  async closePeriod(periodId: string): Promise<BillingPeriodDto> {
    return apiRequest<BillingPeriodDto>(`/api/v1/production/periods/${periodId}/close`, {
      method: 'POST',
    });
  },

  async unlockPeriod(periodId: string, reason: string): Promise<BillingPeriodDto> {
    return apiRequest<BillingPeriodDto>(`/api/v1/production/periods/${periodId}/unlock`, {
      method: 'POST',
      body: JSON.stringify({ reason }),
    });
  },
};
