export type PriceListStatus =
  | 'Draft'
  | 'Submitted'
  | 'Approved'
  | 'Rejected'
  | 'Effective'
  | 'Superseded'
  | 'Expired'
  | 'RevisionRequested';

export interface ServiceCategoryDto {
  id: string;
  code: string;
  name: string;
  description?: string | null;
}

export interface ServiceCatalogItemDto {
  id: string;
  code: string;
  name: string;
  serviceCategoryId: string;
  serviceCategoryCode: string;
  serviceCategoryName: string;
  unitOfMeasureId: string;
  defaultUnit: string;
  defaultUnitPrice: number;
  vatRate: number;
}

export interface UnitOfMeasureDto {
  id: string;
  code: string;
  name: string;
  symbol?: string | null;
}

export interface PricingCatalogDto {
  categories: ServiceCategoryDto[];
  services: ServiceCatalogItemDto[];
  units: UnitOfMeasureDto[];
}

export interface PriceItemDto {
  id: string;
  serviceCatalogItemId?: string | null;
  unitOfMeasureId?: string | null;
  serviceCode: string;
  serviceName: string;
  unit: string;
  unitPrice: number;
  vatRate: number;
  minQuantity?: number | null;
  note?: string | null;
}

export interface PriceListDto {
  id: string;
  code: string;
  name: string;
  customerId?: string | null;
  contractId: string;
  serviceCategoryId?: string | null;
  serviceCategory: string;
  validFrom: string;
  validTo: string;
  currency: string;
  version: number;
  previousVersionId?: string | null;
  status: number | PriceListStatus;
  statusName: PriceListStatus;
  isUsed: boolean;
  description?: string | null;
  rejectionReason?: string | null;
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
