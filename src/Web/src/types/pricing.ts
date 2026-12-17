export type PriceListStatus =
  | 'Draft'
  | 'Submitted'
  | 'Approved'
  | 'Rejected'
  | 'Effective'
  | 'Superseded'
  | 'Expired';

export interface ServiceCatalogItemDto {
  id: string;
  code: string;
  name: string;
  serviceCategory: string;
  defaultUnit: string;
}

export interface UnitOfMeasureDto {
  id: string;
  code: string;
  name: string;
}

export interface PricingCatalogDto {
  services: ServiceCatalogItemDto[];
  units: UnitOfMeasureDto[];
}

export interface PriceItemDto {
  id: string;
  serviceCode: string;
  serviceName: string;
  unit: string;
  unitPrice: number;
}

export interface PriceListDto {
  id: string;
  code: string;
  name: string;
  customerId?: string | null;
  contractId: string;
  serviceCategory: string;
  validFrom: string;
  validTo: string;
  version: number;
  versionGroupId: string;
  previousVersionId?: string | null;
  status: number | PriceListStatus;
  statusName: PriceListStatus;
  isUsed: boolean;
  rejectReason?: string | null;
  createdAt: string;
  updatedAt?: string | null;
  items: PriceItemDto[];
}

export interface PriceListOverlapResult {
  hasOverlap: boolean;
  message?: string | null;
  conflictingPriceLists: PriceListDto[];
}

export interface PriceItemRequest {
  serviceCode: string;
  unit?: string;
  unitPrice: number;
}

export interface CreatePriceListRequest {
  contractId: string;
  code?: string;
  name: string;
  serviceCategory: string;
  validFrom: string;
  validTo: string;
  items: PriceItemRequest[];
}

export interface UpdatePriceListRequest {
  name: string;
  serviceCategory: string;
  validFrom: string;
  validTo: string;
  items: PriceItemRequest[];
}

export interface CreatePriceListVersionRequest {
  name?: string;
  validFrom?: string;
  validTo?: string;
  items?: PriceItemRequest[];
}
