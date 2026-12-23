import { apiDownloadBlob, apiRequest } from './api';
import type {
  BillingPeriodDto,
  BillingPeriodOverlapResult,
  CreateBillingPeriodRequest,
  ImportProductionCsvResultDto,
  ProductionRecordDto,
  ProductionTotalDto,
  SaveProductionRecordRequest,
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

  async getRecords(contractId: string, from: string, to: string): Promise<ProductionRecordDto[]> {
    const qs = new URLSearchParams({ contractId, from, to });
    return apiRequest<ProductionRecordDto[]>(`/api/v1/production/records?${qs.toString()}`);
  },

  async getTotals(contractId: string, from: string, to: string): Promise<ProductionTotalDto[]> {
    const qs = new URLSearchParams({ contractId, from, to });
    return apiRequest<ProductionTotalDto[]>(`/api/v1/production/records/totals?${qs.toString()}`);
  },

  async saveRecord(payload: SaveProductionRecordRequest, id?: string): Promise<ProductionRecordDto> {
    return apiRequest<ProductionRecordDto>(
      id ? `/api/v1/production/records/${id}` : '/api/v1/production/records',
      {
        method: id ? 'PUT' : 'POST',
        body: JSON.stringify(payload),
      },
    );
  },

  async deleteRecord(id: string): Promise<void> {
    return apiRequest<void>(`/api/v1/production/records/${id}`, { method: 'DELETE' });
  },

  async downloadCsvTemplate(): Promise<Blob> {
    return apiDownloadBlob('/api/v1/production/records/csv-template');
  },

  async importCsv(file: File): Promise<ImportProductionCsvResultDto> {
    const formData = new FormData();
    formData.append('file', file);
    return apiRequest<ImportProductionCsvResultDto>('/api/v1/production/records/import-csv', {
      method: 'POST',
      body: formData,
    });
  },
};
