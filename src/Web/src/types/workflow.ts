export type WorkflowEntityType =
  | "Contract"
  | "Addendum"
  | "PriceList"
  | "PaymentStatement";

export type WorkflowAssigneeType = "User" | "RoleInDepartment";

export interface WorkflowStepDefinitionDto {
  id?: string;
  stepOrder: number;
  name: string;
  assigneeType: WorkflowAssigneeType;
  assigneeUserId?: string | null;
  assigneeRoleId?: string | null;
  assigneeDepartmentId?: string | null;
  onReject: "Rejected" | "RevisionRequested";
}

export interface WorkflowDefinitionDto {
  id?: string;
  code: string;
  entityType: WorkflowEntityType;
  name: string;
  version: number;
  isActive: boolean;
  steps: WorkflowStepDefinitionDto[];
}

export interface WorkflowInboxItemDto {
  stepInstanceId: string;
  workflowInstanceId: string;
  entityType: WorkflowEntityType;
  entityId: string;
  stepOrder: number;
  stepName: string;
  status: string;
  entityCode: string | null;
  contractId: string | null;
  contractCode: string | null;
  customerId: string | null;
  customerName: string | null;
  documentSummaryAvailable: boolean;
  submittedByUserId: string;
  submittedByUsername: string | null;
  submittedByFullName: string | null;
  submittedAt: string;
  actedAt: string | null;
}

export interface WorkflowInboxResponse {
  items: WorkflowInboxItemDto[];
  pageIndex: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
  hasPreviousPage: boolean;
  hasNextPage: boolean;
}

export interface WorkflowTimelineStep {
  stepInstanceId?: string | null;
  stepDefinitionId?: string;
  stepOrder: number;
  stepName: string;
  status: string;
  approverUserId?: string;
  approverUsername?: string | null;
  approverFullName?: string | null;
  assigneeUserId?: string;
  assigneeUsername?: string | null;
  assigneeFullName?: string | null;
  plannedAssigneeUserId?: string | null;
  plannedAssigneeUsername?: string | null;
  plannedAssigneeFullName?: string | null;
  actedAt?: string | null;
  comment?: string | null;
}

export interface WorkflowTimelineDto {
  entityType: WorkflowEntityType;
  entityId: string;
  workflowInstanceId: string | null;
  workflowDefinitionCode: string | null;
  workflowDefinitionName: string | null;
  instanceStatus: string;
  currentStepOrder: number | null;
  completedSteps: WorkflowTimelineStep[];
  inProgressSteps: WorkflowTimelineStep[];
  remainingSteps: WorkflowTimelineStep[];
}

export interface ReviewContractDto {
  id: string;
  code: string;
  customerId: string;
  customerName: string | null;
  customerTaxCode?: string | null;
  contractType?: string | null;
  ownerName?: string | null;
  title: string;
  effectiveFrom: string;
  effectiveTo: string;
  contractValue: number;
  currency: string;
  paymentTerms: string | null;
  serviceTerms: string | null;
  status: string | number;
  statusName?: string;
  createdAt?: string | null;
}

export interface ReviewAddendumDto {
  id: string;
  code: string;
  contractId: string;
  changeType: string;
  changeTypeName?: string;
  description: string | null;
  effectiveFrom: string;
  newEffectiveTo: string | null;
  newPaymentTerms: string | null;
  status: string | number;
  statusName?: string;
  createdAt?: string | null;
}

export interface WorkflowAttachmentDto {
  id: string;
  contractId: string;
  fileName: string;
  contentType: string;
  sizeBytes: number;
  checksum: string | null;
  isMainDocument: boolean;
  createdAt: string;
  version?: number;
  previousAttachmentId?: string | null;
  isSuperseded?: boolean;
  changeNote?: string | null;
}

export interface WorkflowDecisionResultDto {
  workflowInstanceId: string;
  stepInstanceId: string;
  historyId: string;
  action: "Approve" | "Reject" | "RequestRevision";
  stepStatus: string;
  workflowStatus: string;
  currentStepOrder: number | null;
  currentStepInstanceId: string | null;
  currentAssigneeUserId: string | null;
  actedAt: string;
  completedAt: string | null;
  cancelledStepInstanceIds: string[];
}

export interface WorkflowSubmissionResultDto {
  workflowInstanceId: string;
  currentStepOrder: number;
  currentAssigneeUserId: string;
  status: string;
  isIdempotentReplay: boolean;
}

export interface WorkflowHistoryItemDto {
  id: string;
  workflowInstanceId: string;
  roundNumber: number;
  stepInstanceId: string | null;
  stepOrder: number | null;
  stepName: string | null;
  action: string;
  actorUserId: string;
  actorUsername: string | null;
  actorFullName: string | null;
  fromStatus: string | null;
  toStatus: string | null;
  comment: string | null;
  occurredAt: string;
}
