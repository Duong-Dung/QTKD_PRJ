import { apiRequest } from './api';
import type { PagedResult } from '../types/identity';
import type { AuditLogDto, GetAuditLogsParams } from '../types/audit';

export const auditService = {
  async getEntityLogs(entityType: string, entityId: string): Promise<AuditLogDto[]> {
    return apiRequest<AuditLogDto[]>(
      `/api/v1/audit/entity/${encodeURIComponent(entityType)}/${encodeURIComponent(entityId)}`,
    );
  },

  async getLogs(params: GetAuditLogsParams = {}): Promise<PagedResult<AuditLogDto>> {
    const qs = new URLSearchParams();
    if (params.entityType) qs.set('entityType', params.entityType);
    if (params.entityId) qs.set('entityId', params.entityId);
    if (params.action) qs.set('action', params.action);
    if (params.actor) qs.set('actor', params.actor);
    if (params.fromDate) qs.set('fromDate', params.fromDate);
    if (params.toDate) qs.set('toDate', params.toDate);
    qs.set('pageIndex', String(params.pageIndex ?? 1));
    qs.set('pageSize', String(params.pageSize ?? 20));
    return apiRequest<PagedResult<AuditLogDto>>(`/api/v1/audit/logs?${qs.toString()}`);
  },
};
