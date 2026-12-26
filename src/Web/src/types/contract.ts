export type ContractStatus =
  | 'Draft'
  | 'Submitted'
  | 'UnderReview'
  | 'PendingApproval'
  | 'RevisionRequested'
  | 'Approved'
  | 'Active'
  | 'Rejected'
  | 'Cancelled'
  | 'Expired'
  | 'Superseded';

export interface Customer {
  id: string;
  code: string;
  name: string;
  taxCode: string;
  status: 'Active' | 'Suspended';
}

export interface Attachment {
  id: string;
  fileName: string;
  contentType: string;
  sizeBytes: number;
  isMainDocument: boolean;
  uploadedAt: string;
  rawFile?: File;
  checksum?: string;
  version?: number;
  previousAttachmentId?: string | null;
  isSuperseded?: boolean;
  changeNote?: string | null;
}

export type AddendumChangeType =
  | 'PriceChange'
  | 'ExtendTerm'
  | 'PaymentTerms'
  | 'AddService';

export interface ContractAddendum {
  id: string;
  code: string;
  contractId: string;
  ownerUserId: string;
  changeType: AddendumChangeType;
  description?: string;
  effectiveFrom: string; // YYYY-MM-DD
  newEffectiveTo?: string; // YYYY-MM-DD
  newPaymentTerms?: string;
  status: ContractStatus;
  createdAt: string;
  updatedAt?: string;
}

export interface CreateAddendumPayload {
  changeType: AddendumChangeType;
  description?: string;
  effectiveFrom: string;
  newEffectiveTo?: string;
  newPaymentTerms?: string;
}

export interface ContractAccountantDto {
  contractId: string;
  paymentOwnerUserId?: string | null;
  paymentOwnerName?: string | null;
  paymentOwnerUsername?: string | null;
  updatedAt?: string | null;
}

export interface Contract {
  id: string;
  code: string;
  title: string;
  contractType?: string;
  customerId: string;
  customerName: string;
  customerTaxCode: string;
  effectiveFrom: string; // YYYY-MM-DD
  effectiveTo: string;   // YYYY-MM-DD
  contractValue: number;
  currency: string;
  paymentTerms: string;
  paymentTermDays?: number | string;
  paymentCycle?: string;
  serviceTerms: string;
  status: ContractStatus;
  ownerName: string;
  ownerId?: string;
  paymentOwnerUserId?: string | null;
  paymentOwnerName?: string | null;
  paymentOwnerUsername?: string | null;
  currentAssignee?: string;
  cancelledReason?: string;
  cancelledAt?: string;
  attachments: Attachment[];
  createdAt: string;
  updatedAt?: string;
}
