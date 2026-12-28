import { apiRequest } from './api';
import type { PagedResult } from '../types/identity';
import type {
  AddendumChangeType,
  Attachment,
  Contract,
  ContractAccountantDto,
  ContractAddendum,
  ContractStatus,
  CreateAddendumPayload,
  EffectiveContractTermsDto,
} from '../types/contract';

export interface BackendContractDto {
  id: string;
  code: string;
  customerId: string;
  customerName?: string;
  customerCode?: string;
  title: string;
  contractType?: string;
  effectiveFrom: string;
  effectiveTo: string;
  contractValue: number;
  currency: string;
  paymentTerms?: string;
  serviceTerms?: string;
  status: number | string;
  statusName?: string;
  ownerUserId?: string;
  paymentOwnerUserId?: string | null;
  paymentOwnerName?: string | null;
  paymentOwnerUsername?: string | null;
  revisionOfContractId?: string;
  cancelledReason?: string;
  cancelledAt?: string;
  extendedReason?: string;
  extendedAt?: string;
  createdAt: string;
  updatedAt?: string;
}

export interface AttachmentResponse {
  id: string;
  contractId: string;
  fileName: string;
  contentType: string;
  sizeBytes: number;
  checksum?: string;
  isMainDocument: boolean;
  createdAt: string;
  version?: number;
  previousAttachmentId?: string | null;
  isSuperseded?: boolean;
  changeNote?: string | null;
}

export interface CreateContractPayload {
  code?: string;
  customerId: string;
  title: string;
  contractType?: string;
  effectiveFrom: string;
  effectiveTo: string;
  contractValue: number;
  currency?: string;
  paymentTerms?: string;
  serviceTerms?: string;
  ownerUserId?: string;
}

export interface UpdateContractPayload {
  title: string;
  contractType?: string;
  effectiveFrom: string;
  effectiveTo: string;
  contractValue: number;
  currency?: string;
  paymentTerms?: string;
  serviceTerms?: string;
  ownerUserId?: string;
}

export interface SubmitContractPayload {
  comment?: string;
}

export interface ContractSubmitResultDto {
  contract: BackendContractDto;
  workflowInstanceId: string;
  currentStepOrder: number;
  currentAssigneeUserId: string;
  isIdempotentReplay: boolean;
}

export interface GetContractsFilter {
  keyword?: string;
  searchTerm?: string;
  status?: string;
  customerId?: string;
  pageIndex?: number;
  pageSize?: number;
}

const VALID_CONTRACT_STATUSES: readonly ContractStatus[] = [
  'Draft',
  'Submitted',
  'UnderReview',
  'PendingApproval',
  'RevisionRequested',
  'Approved',
  'Active',
  'Rejected',
  'Cancelled',
  'Expired',
  'Superseded',
];

const STATUS_MAP: Record<number, ContractStatus> = {
  0: 'Draft',
  1: 'Submitted',
  2: 'UnderReview',
  3: 'Approved',
  4: 'Active',
  5: 'Expired',
  6: 'Rejected',
  7: 'RevisionRequested',
  8: 'Cancelled',
};

export function parseContractStatus(status: number | string | undefined, statusName?: string): ContractStatus {
  if (statusName && (VALID_CONTRACT_STATUSES as readonly string[]).includes(statusName)) {
    return statusName as ContractStatus;
  }
  if (typeof status === 'number') {
    return STATUS_MAP[status] ?? 'Draft';
  }
  if (typeof status === 'string' && (VALID_CONTRACT_STATUSES as readonly string[]).includes(status)) {
    return status as ContractStatus;
  }
  return 'Draft';
}

export function generateIdempotencyKey(): string {
  if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') {
    return crypto.randomUUID();
  }
  return `idem-${Date.now()}-${Math.random().toString(36).slice(2, 12)}`;
}

export function mapBackendDtoToContract(dto: BackendContractDto, attachments: Attachment[] = []): Contract {
  return {
    id: dto.id,
    code: dto.code,
    title: dto.title,
    contractType: dto.contractType,
    customerId: dto.customerId,
    customerName: dto.customerName || 'Khách hàng',
    customerTaxCode: dto.customerCode || '',
    effectiveFrom: dto.effectiveFrom,
    effectiveTo: dto.effectiveTo,
    contractValue: dto.contractValue,
    currency: dto.currency || 'VND',
    paymentTerms: dto.paymentTerms || '',
    serviceTerms: dto.serviceTerms || '',
    status: parseContractStatus(dto.status, dto.statusName),
    ownerName: 'Cán bộ phụ trách',
    ownerId: dto.ownerUserId,
    paymentOwnerUserId: dto.paymentOwnerUserId ?? null,
    paymentOwnerName: dto.paymentOwnerName ?? null,
    paymentOwnerUsername: dto.paymentOwnerUsername ?? null,
    cancelledReason: dto.cancelledReason,
    cancelledAt: dto.cancelledAt,
    extendedReason: dto.extendedReason,
    extendedAt: dto.extendedAt,
    attachments,
    createdAt: dto.createdAt,
    updatedAt: dto.updatedAt,
  };
}

export function mapAttachmentResponseToAttachment(res: AttachmentResponse): Attachment {
  return {
    id: res.id,
    fileName: res.fileName,
    contentType: res.contentType,
    sizeBytes: res.sizeBytes,
    isMainDocument: res.isMainDocument,
    uploadedAt: res.createdAt.replace('T', ' ').substring(0, 16),
    checksum: res.checksum,
    version: res.version ?? 1,
    previousAttachmentId: res.previousAttachmentId ?? null,
    isSuperseded: res.isSuperseded ?? false,
    changeNote: res.changeNote ?? null,
  };
}

export const contractService = {
  async getContracts(filter: GetContractsFilter = {}): Promise<PagedResult<Contract>> {
    const params = new URLSearchParams();
    const searchVal = filter.keyword?.trim() || filter.searchTerm?.trim();
    if (searchVal) params.set('keyword', searchVal);
    if (filter.status && filter.status !== 'all') params.set('status', filter.status);
    if (filter.customerId) params.set('customerId', filter.customerId);
    params.set('pageIndex', String(filter.pageIndex ?? 1));
    params.set('pageSize', String(filter.pageSize ?? 50));

    const pagedDto = await apiRequest<PagedResult<BackendContractDto>>(
      `/api/v1/contracts?${params.toString()}`
    );

    return {
      items: pagedDto.items.map((dto) => mapBackendDtoToContract(dto)),
      pageIndex: pagedDto.pageIndex,
      pageSize: pagedDto.pageSize,
      totalCount: pagedDto.totalCount,
      totalPages: pagedDto.totalPages,
    };
  },

  async getContractById(id: string): Promise<Contract> {
    const dto = await apiRequest<BackendContractDto>(`/api/v1/contracts/${id}`);
    let attachments: Attachment[] = [];
    try {
      attachments = await contractService.getAttachments(id);
    } catch {
      // Bỏ qua nếu chưa nạp được attachments
    }
    return mapBackendDtoToContract(dto, attachments);
  },

  async createContract(payload: CreateContractPayload): Promise<BackendContractDto> {
    return apiRequest<BackendContractDto>('/api/v1/contracts', {
      method: 'POST',
      body: JSON.stringify(payload),
    });
  },

  async updateContract(id: string, payload: UpdateContractPayload): Promise<BackendContractDto> {
    return apiRequest<BackendContractDto>(`/api/v1/contracts/${id}`, {
      method: 'PUT',
      body: JSON.stringify(payload),
    });
  },

  async deleteContract(id: string): Promise<void> {
    await apiRequest<void>(`/api/v1/contracts/${id}`, { method: 'DELETE' });
  },

  async submitContract(
    id: string,
    payload: SubmitContractPayload = {},
    idempotencyKey: string = generateIdempotencyKey(),
  ): Promise<ContractSubmitResultDto> {
    const trimmedComment = payload.comment?.trim();
    return apiRequest<ContractSubmitResultDto>(`/api/v1/contracts/${id}/submit`, {
      method: 'POST',
      headers: {
        'Idempotency-Key': idempotencyKey,
      },
      body: JSON.stringify({
        comment: trimmedComment ? trimmedComment : undefined,
      }),
    });
  },

  async uploadAttachment(contractId: string, file: File, isMainDocument: boolean): Promise<AttachmentResponse> {
    const formData = new FormData();
    formData.append('File', file);
    formData.append('IsMainDocument', String(isMainDocument));

    return apiRequest<AttachmentResponse>(`/api/v1/contracts/${contractId}/attachments`, {
      method: 'POST',
      body: formData,
    });
  },

  async getAttachments(contractId: string): Promise<Attachment[]> {
    const list = await apiRequest<AttachmentResponse[]>(`/api/v1/contracts/${contractId}/attachments`);
    return list.map(mapAttachmentResponseToAttachment);
  },

  async uploadAddendumAttachment(
    contractId: string,
    addendumId: string,
    file: File,
    isMainDocument = true,
  ): Promise<AttachmentResponse> {
    const formData = new FormData();
    formData.append('File', file);
    formData.append('IsMainDocument', String(isMainDocument));

    return apiRequest<AttachmentResponse>(
      `/api/v1/contracts/${contractId}/addenda/${addendumId}/attachments`,
      {
        method: 'POST',
        body: formData,
      },
    );
  },

  async getAddendumAttachments(contractId: string, addendumId: string): Promise<Attachment[]> {
    const list = await apiRequest<AttachmentResponse[]>(
      `/api/v1/contracts/${contractId}/addenda/${addendumId}/attachments`,
    );
    return list.map(mapAttachmentResponseToAttachment);
  },

  async uploadNewAttachmentVersion(
    contractId: string,
    attachmentId: string,
    file: File,
    changeNote: string,
    addendumId?: string | null,
  ): Promise<Attachment> {
    const formData = new FormData();
    formData.append('File', file);
    if (changeNote.trim()) {
      formData.append('ChangeNote', changeNote.trim());
    }
    const url = addendumId
      ? `/api/v1/contracts/${contractId}/addenda/${addendumId}/attachments/${attachmentId}/new-version`
      : `/api/v1/contracts/${contractId}/attachments/${attachmentId}/new-version`;
    const res = await apiRequest<AttachmentResponse>(url, {
      method: 'POST',
      body: formData,
    });
    return mapAttachmentResponseToAttachment(res);
  },

  async deleteAttachment(
    contractId: string,
    attachmentId: string,
    addendumId?: string | null,
  ): Promise<void> {
    const url = addendumId
      ? `/api/v1/contracts/${contractId}/addenda/${addendumId}/attachments/${attachmentId}`
      : `/api/v1/contracts/${contractId}/attachments/${attachmentId}`;
    await apiRequest<void>(url, { method: 'DELETE' });
  },

  async getAddenda(contractId: string): Promise<ContractAddendum[]> {
    const list = await apiRequest<BackendAddendumDto[]>(`/api/v1/contracts/${contractId}/addenda`);
    return list.map(mapBackendAddendumToModel);
  },

  async createAddendum(contractId: string, payload: CreateAddendumPayload): Promise<ContractAddendum> {
    const dto = await apiRequest<BackendAddendumDto>(`/api/v1/contracts/${contractId}/addenda`, {
      method: 'POST',
      body: JSON.stringify({
        changeType: ADDENDUM_CHANGE_TYPE_TO_INT[payload.changeType],
        description: payload.description?.trim() || undefined,
        effectiveFrom: payload.effectiveFrom,
        newEffectiveTo: payload.newEffectiveTo?.trim() || undefined,
        newPaymentTerms: payload.newPaymentTerms?.trim() || undefined,
        priceItems: payload.priceItems && payload.priceItems.length > 0 ? payload.priceItems : undefined,
      }),
    });
    return mapBackendAddendumToModel(dto);
  },

  async updateAddendum(
    contractId: string,
    addendumId: string,
    payload: CreateAddendumPayload,
  ): Promise<ContractAddendum> {
    const dto = await apiRequest<BackendAddendumDto>(
      `/api/v1/contracts/${contractId}/addenda/${addendumId}`,
      {
        method: 'PUT',
        body: JSON.stringify({
          changeType: ADDENDUM_CHANGE_TYPE_TO_INT[payload.changeType],
          description: payload.description?.trim() || undefined,
          effectiveFrom: payload.effectiveFrom,
          newEffectiveTo: payload.newEffectiveTo?.trim() || undefined,
          newPaymentTerms: payload.newPaymentTerms?.trim() || undefined,
          priceItems: payload.priceItems?.length ? payload.priceItems : undefined,
        }),
      },
    );
    return mapBackendAddendumToModel(dto);
  },

  async deleteAddendum(contractId: string, addendumId: string): Promise<void> {
    await apiRequest<void>(`/api/v1/contracts/${contractId}/addenda/${addendumId}`, {
      method: 'DELETE',
    });
  },

  async extendContract(
    contractId: string,
    payload: { newEffectiveTo: string; reason: string }
  ): Promise<Contract> {
    const dto = await apiRequest<BackendContractDto>(`/api/v1/contracts/${contractId}/extend`, {
      method: 'POST',
      body: JSON.stringify({
        newEffectiveTo: payload.newEffectiveTo,
        reason: payload.reason.trim(),
      }),
    });
    return mapBackendDtoToContract(dto);
  },

  async cancelContract(contractId: string, reason: string): Promise<Contract> {
    const dto = await apiRequest<BackendContractDto>(`/api/v1/contracts/${contractId}/cancel`, {
      method: 'POST',
      body: JSON.stringify({ reason: reason.trim() }),
    });
    return mapBackendDtoToContract(dto);
  },

  async getEffectiveTerms(contractId: string): Promise<EffectiveContractTermsDto> {
    const dto = await apiRequest<
      Omit<EffectiveContractTermsDto, 'appliedAddenda'> & { appliedAddenda: BackendAddendumDto[] }
    >(`/api/v1/contracts/${contractId}/effective-terms`);
    return {
      ...dto,
      appliedAddenda: (dto.appliedAddenda || []).map(mapBackendAddendumToModel),
    };
  },

  async submitAddendum(
    contractId: string,
    addendumId: string,
    comment?: string,
    idempotencyKey: string = generateIdempotencyKey(),
  ): Promise<ContractAddendum> {
    const trimmedComment = comment?.trim();
    const dto = await apiRequest<BackendAddendumDto>(
      `/api/v1/contracts/${contractId}/addenda/${addendumId}/submit`,
      {
        method: 'POST',
        headers: {
          'Idempotency-Key': idempotencyKey,
        },
        body: JSON.stringify({
          comment: trimmedComment || undefined,
        }),
      },
    );
    return mapBackendAddendumToModel(dto);
  },

  async assignContractAccountant(
    contractId: string,
    paymentOwnerUserId: string
  ): Promise<ContractAccountantDto> {
    return apiRequest<ContractAccountantDto>(`/api/v1/contracts/${contractId}/accountant`, {
      method: 'PUT',
      body: JSON.stringify({ paymentOwnerUserId }),
    });
  },
};

interface BackendAddendumDto {
  id: string;
  code: string;
  contractId: string;
  ownerUserId: string;
  changeType: number | string;
  changeTypeName?: string;
  description?: string;
  effectiveFrom: string;
  newEffectiveTo?: string;
  newPaymentTerms?: string;
  status: number | string;
  statusName?: string;
  isApplied?: boolean;
  appliedAt?: string;
  priceItems?: {
    id?: string;
    serviceCode: string;
    serviceName: string;
    unit: string;
    newUnitPrice: number;
  }[];
  createdAt: string;
  updatedAt?: string;
}

const ADDENDUM_CHANGE_TYPE_MAP: Record<number, AddendumChangeType> = {
  0: 'PriceChange',
  1: 'ExtendTerm',
  2: 'PaymentTerms',
  3: 'AddService',
};

const ADDENDUM_CHANGE_TYPE_TO_INT: Record<AddendumChangeType, number> = {
  PriceChange: 0,
  ExtendTerm: 1,
  PaymentTerms: 2,
  AddService: 3,
};

function normalizeChangeType(changeType: number | string, changeTypeName?: string): AddendumChangeType {
  if (typeof changeType === 'number' && ADDENDUM_CHANGE_TYPE_MAP[changeType]) {
    return ADDENDUM_CHANGE_TYPE_MAP[changeType];
  }
  const candidate = (changeTypeName || String(changeType)) as AddendumChangeType;
  if (candidate in ADDENDUM_CHANGE_TYPE_TO_INT) {
    return candidate;
  }
  return 'PriceChange';
}

function mapBackendAddendumToModel(dto: BackendAddendumDto): ContractAddendum {
  return {
    id: dto.id,
    code: dto.code,
    contractId: dto.contractId,
    ownerUserId: dto.ownerUserId,
    changeType: normalizeChangeType(dto.changeType, dto.changeTypeName),
    description: dto.description,
    effectiveFrom: dto.effectiveFrom,
    newEffectiveTo: dto.newEffectiveTo,
    newPaymentTerms: dto.newPaymentTerms,
    status: parseContractStatus(dto.status, dto.statusName),
    isApplied: dto.isApplied,
    appliedAt: dto.appliedAt,
    priceItems: dto.priceItems || [],
    createdAt: dto.createdAt,
    updatedAt: dto.updatedAt,
  };
}
