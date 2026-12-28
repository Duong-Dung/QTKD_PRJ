export type PaymentStatementStatus =
  | 'Draft'
  | 'Calculated'
  | 'Reconciled'
  | 'Submitted'
  | 'Approved'
  | 'Rejected'
  | 'RevisionRequested'
  | 'Signing'
  | 'Signed'
  | 'Issued'
  | 'Cancelled';

export interface PaymentLineDto {
  id: string;
  serviceCode: string;
  serviceName: string;
  unit: string;
  unitPrice: number;
  quantity: number;
  amount: number;
  vatRate: number;
  vatAmount: number;
  lineTotal: number;
}

export interface PaymentStatementDto {
  id: string;
  statementNumber: string;
  contractId: string;
  customerId: string;
  periodId: string;
  periodCode: string;
  periodName: string;
  totalAmount: number;
  vatAmount: number;
  grandTotal: number;
  status: number | PaymentStatementStatus;
  statusName: PaymentStatementStatus;
  reconciledByUserId?: string | null;
  reconciledByName?: string | null;
  reconciledAt?: string | null;
  customerConfirmationNote?: string | null;
  cancelReason?: string | null;
  cancelledAt?: string | null;
  cancelledByUserId?: string | null;
  cancelledByName?: string | null;
  workflowInstanceId?: string | null;
  createdAt: string;
  lines: PaymentLineDto[];
  isAdjustment?: boolean;
  originalStatementId?: string | null;
  originalStatementNumber?: string | null;
  adjustmentReason?: string | null;
}

export interface CreatePaymentAdjustmentRequest {
  reason: string;
  lines?: CreatePaymentLineRequest[];
}

export interface PaymentCalculationPreviewDto {
  periodId: string;
  periodCode: string;
  periodName: string;
  totalAmount: number;
  vatAmount: number;
  grandTotal: number;
  lines: PaymentLineDto[];
}

export interface CreatePaymentLineRequest {
  serviceCode: string;
  serviceName: string;
  unit: string;
  unitPrice: number;
  quantity: number;
}

export interface CreatePaymentStatementRequest {
  contractId: string;
  periodId: string;
  lines?: CreatePaymentLineRequest[];
}
