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

export interface WorkflowStepTimelineDto {
  stepInstanceId: string;
  stepOrder: number;
  stepName: string;
  status: string;
  assigneeUserId: string;
  assigneeName: string;
  actedByUserId?: string | null;
  actedByName?: string | null;
  actedAt?: string | null;
  comment?: string | null;
}

export interface WorkflowHistoryItemDto {
  id: string;
  action: string;
  actorUserId: string;
  actorName: string;
  fromStatus?: string | null;
  toStatus?: string | null;
  comment?: string | null;
  occurredAt: string;
}

export interface WorkflowTimelineDto {
  instanceId: string;
  entityType: string;
  entityId: string;
  status: string;
  currentStepOrder: number;
  startedAt: string;
  completedAt?: string | null;
  steps: WorkflowStepTimelineDto[];
  history: WorkflowHistoryItemDto[];
}
