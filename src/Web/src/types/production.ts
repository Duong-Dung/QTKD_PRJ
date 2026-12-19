export type BillingPeriodStatus = 'Open' | 'Closed';

export interface BillingPeriodUnlockLogDto {
  id: string;
  unlockedByUserId: string;
  unlockedByName: string;
  unlockedAt: string;
  reason: string;
}

export interface BillingPeriodDto {
  id: string;
  contractId: string;
  periodCode: string;
  name: string;
  fromDate: string;
  toDate: string;
  status: number | BillingPeriodStatus;
  statusName: BillingPeriodStatus;
  isLocked: boolean;
  closedAt?: string | null;
  closedByName?: string | null;
  createdAt: string;
  unlockLogs: BillingPeriodUnlockLogDto[];
}

export interface CreateBillingPeriodRequest {
  contractId: string;
  periodCode?: string;
  name: string;
  fromDate: string;
  toDate: string;
}

export interface BillingPeriodOverlapResult {
  hasOverlap: boolean;
  message?: string | null;
  conflictingPeriods: BillingPeriodDto[];
}
