import { apiRequest } from './api';
import type { PagedResult } from '../types/identity';
import type {
  CreatePriceListRequest,
  CreatePriceListVersionRequest,
  PriceListDto,
  PriceListOverlapResult,
  PricingCatalogDto,
  UpdatePriceListRequest,
} from '../types/pricing';
import type { WorkflowSubmissionResultDto } from '../types/workflow';
import { generateIdempotencyKey } from './contractService';

export const pricingService = {
  async getCatalog(): Promise<PricingCatalogDto> {
    return apiRequest<PricingCatalogDto>('/api/v1/pricing/catalog');
  },

  async getByContract(contractId: string, status?: string): Promise<PagedResult<PriceListDto>> {
    const params = new URLSearchParams({
      contractId,
      pageIndex: '1',
      pageSize: '50',
    });
    if (status && status !== 'all') {
      params.set('status', status);
    }
    return apiRequest<PagedResult<PriceListDto>>(`/api/v1/pricing?${params.toString()}`);
  },

  async getById(id: string): Promise<PriceListDto> {
    return apiRequest<PriceListDto>(`/api/v1/pricing/${id}`);
  },

  async create(payload: CreatePriceListRequest): Promise<PriceListDto> {
    return apiRequest<PriceListDto>('/api/v1/pricing', {
      method: 'POST',
      body: JSON.stringify(payload),
    });
  },

  async update(id: string, payload: UpdatePriceListRequest): Promise<PriceListDto> {
    return apiRequest<PriceListDto>(`/api/v1/pricing/${id}`, {
      method: 'PUT',
      body: JSON.stringify(payload),
    });
  },

  async getVersions(id: string): Promise<PriceListDto[]> {
    return apiRequest<PriceListDto[]>(`/api/v1/pricing/${id}/versions`);
  },

  async createNewVersion(
    id: string,
    payload: CreatePriceListVersionRequest = {},
  ): Promise<PriceListDto> {
    return apiRequest<PriceListDto>(`/api/v1/pricing/${id}/versions`, {
      method: 'POST',
      body: JSON.stringify(payload),
    });
  },

  async checkOverlap(params: {
    contractId: string;
    serviceCategory: string;
    validFrom: string;
    validTo: string;
    excludeId?: string;
  }): Promise<PriceListOverlapResult> {
    const qs = new URLSearchParams({
      contractId: params.contractId,
      serviceCategory: params.serviceCategory,
      validFrom: params.validFrom,
      validTo: params.validTo,
    });
    if (params.excludeId) qs.set('excludeId', params.excludeId);
    return apiRequest<PriceListOverlapResult>(`/api/v1/pricing/check-overlap?${qs.toString()}`);
  },

  async submit(id: string): Promise<WorkflowSubmissionResultDto> {
    return apiRequest<WorkflowSubmissionResultDto>(`/api/v1/pricing/price-lists/${id}/submit`, {
      method: 'POST',
      headers: { 'Idempotency-Key': generateIdempotencyKey() },
      body: JSON.stringify({}),
    });
  },

  async approve(id: string): Promise<PriceListDto> {
    return apiRequest<PriceListDto>(`/api/v1/pricing/${id}/approve`, { method: 'POST' });
  },
};
