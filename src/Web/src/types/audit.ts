export interface AuditLogDto {
  id: string;
  entityType: string;
  entityId: string;
  action: string;
  actor: string;
  timestamp: string;
  beforeJson?: string | null;
  afterJson?: string | null;
  note?: string | null;
  correlationId?: string | null;
}

export interface GetAuditLogsParams {
  entityType?: string;
  entityId?: string;
  action?: string;
  actor?: string;
  fromDate?: string;
  toDate?: string;
  pageIndex?: number;
  pageSize?: number;
}
