import { useCallback, useEffect, useState } from 'react';
import { createPortal } from 'react-dom';
import { Eye, Loader2, RefreshCw, Search, ShieldCheck, X } from 'lucide-react';
import { auditService } from '../services/auditService';
import type { AuditLogDto } from '../types/audit';
import type { PagedResult } from '../types/identity';
import { AuditDiffViewer } from '../components/AuditDiffViewer';

const ENTITY_OPTIONS = [
  { value: '', label: 'Tất cả đối tượng' },
  { value: 'Contract', label: 'Hợp đồng' },
  { value: 'ContractAddendum', label: 'Phụ lục hợp đồng' },
  { value: 'ContractAttachment', label: 'Tệp đính kèm' },
  { value: 'PriceList', label: 'Bảng giá' },
  { value: 'PriceItem', label: 'Dòng giá' },
  { value: 'PaymentStatement', label: 'Bảng thanh toán' },
  { value: 'PaymentLine', label: 'Dòng thanh toán' },
  { value: 'EsignSession', label: 'Phiên ký điện tử' },
];

const ACTION_OPTIONS = [
  { value: '', label: 'Tất cả hành động' },
  { value: 'Create', label: 'Tạo mới' },
  { value: 'Update', label: 'Cập nhật' },
  { value: 'Delete', label: 'Xóa' },
  { value: 'Transition', label: 'Chuyển trạng thái' },
  { value: 'Approve', label: 'Phê duyệt' },
  { value: 'Reject', label: 'Từ chối' },
  { value: 'AssignAccountant', label: 'Gán kế toán' },
];

function entityLabel(type: string) {
  return ENTITY_OPTIONS.find((x) => x.value === type)?.label ?? type;
}

function actionBadge(action: string): { label: string; className: string } {
  switch (action) {
    case 'Create':
      return { label: 'Tạo mới', className: 'border-blue-200 bg-blue-50 text-blue-700' };
    case 'Update':
      return { label: 'Cập nhật', className: 'border-indigo-200 bg-indigo-50 text-indigo-700' };
    case 'Delete':
      return { label: 'Xóa', className: 'border-rose-200 bg-rose-50 text-rose-700' };
    case 'Approve':
      return { label: 'Phê duyệt', className: 'border-emerald-200 bg-emerald-50 text-emerald-700' };
    case 'Reject':
      return { label: 'Từ chối', className: 'border-rose-200 bg-rose-50 text-rose-700' };
    case 'Transition':
      return { label: 'Chuyển trạng thái', className: 'border-amber-200 bg-amber-50 text-amber-800' };
    case 'AssignAccountant':
      return { label: 'Gán kế toán', className: 'border-purple-200 bg-purple-50 text-purple-700' };
    default:
      return { label: action, className: 'border-slate-200 bg-slate-100 text-slate-700' };
  }
}

function formatDateTime(value: string) {
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return value;
  return date.toLocaleString('vi-VN', {
    day: '2-digit',
    month: '2-digit',
    year: 'numeric',
    hour: '2-digit',
    minute: '2-digit',
    second: '2-digit',
  });
}

export default function AuditLogsPage() {
  const [entityType, setEntityType] = useState('');
  const [action, setAction] = useState('');
  const [actor, setActor] = useState('');
  const [fromDate, setFromDate] = useState('');
  const [toDate, setToDate] = useState('');
  const [pageIndex, setPageIndex] = useState(1);
  const [result, setResult] = useState<PagedResult<AuditLogDto> | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [selected, setSelected] = useState<AuditLogDto | null>(null);
  const pageSize = 15;

  const loadLogs = useCallback(async () => {
    setLoading(true);
    setError('');
    try {
      const data = await auditService.getLogs({
        entityType: entityType || undefined,
        action: action || undefined,
        actor: actor.trim() || undefined,
        fromDate: fromDate || undefined,
        toDate: toDate || undefined,
        pageIndex,
        pageSize,
      });
      setResult(data);
    } catch (err) {
      setResult(null);
      setError(
        err instanceof Error
          ? err.message
          : 'Không thể tải nhật ký kiểm toán. Vui lòng kiểm tra quyền truy cập.',
      );
    } finally {
      setLoading(false);
    }
  }, [action, actor, entityType, fromDate, pageIndex, toDate]);

  useEffect(() => {
    void loadLogs();
  }, [loadLogs]);

  useEffect(() => {
    if (!selected) return;
    const prevBody = document.body.style.overflow;
    const prevHtml = document.documentElement.style.overflow;
    document.body.style.overflow = 'hidden';
    document.documentElement.style.overflow = 'hidden';
    return () => {
      document.body.style.overflow = prevBody;
      document.documentElement.style.overflow = prevHtml;
    };
  }, [selected]);

  const items = result?.items ?? [];
  const totalPages = result ? Math.max(1, Math.ceil(result.totalCount / result.pageSize)) : 1;

  return (
    <div className="space-y-4">
      <div className="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-slate-200 bg-white px-4 py-3 shadow-sm">
        <div className="flex items-center gap-2">
          <ShieldCheck className="h-4 w-4 text-blue-600" />
          <h2 className="text-sm font-bold text-slate-900">
            Nhật ký kiểm toán hệ thống (Audit Trail)
          </h2>
          {result && (
            <span className="rounded-full bg-slate-100 px-2.5 py-0.5 text-[11px] font-semibold text-slate-600 tabular-nums">
              {result.totalCount} bản ghi
            </span>
          )}
        </div>
        <button
          type="button"
          disabled={loading}
          onClick={() => void loadLogs()}
          className="inline-flex items-center gap-1.5 rounded-lg border border-slate-200 bg-white px-3.5 py-2 text-xs font-semibold text-slate-700 hover:bg-slate-50 disabled:opacity-50"
        >
          <RefreshCw className={`h-3.5 w-3.5 ${loading ? 'animate-spin' : ''}`} />
          <span>Làm mới</span>
        </button>
      </div>

      {/* Filters */}
      <div className="rounded-xl border border-slate-200 bg-white p-4 shadow-sm">
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-5">
          <div>
            <label className="mb-1 block text-xs font-semibold text-slate-700">Đối tượng</label>
            <select
              value={entityType}
              onChange={(e) => {
                setEntityType(e.target.value);
                setPageIndex(1);
              }}
              className="h-9 w-full rounded-lg border border-slate-200 bg-white px-2.5 text-xs text-slate-700"
            >
              {ENTITY_OPTIONS.map((opt) => (
                <option key={opt.value || 'all'} value={opt.value}>
                  {opt.label}
                </option>
              ))}
            </select>
          </div>

          <div>
            <label className="mb-1 block text-xs font-semibold text-slate-700">Hành động</label>
            <select
              value={action}
              onChange={(e) => {
                setAction(e.target.value);
                setPageIndex(1);
              }}
              className="h-9 w-full rounded-lg border border-slate-200 bg-white px-2.5 text-xs text-slate-700"
            >
              {ACTION_OPTIONS.map((opt) => (
                <option key={opt.value || 'all'} value={opt.value}>
                  {opt.label}
                </option>
              ))}
            </select>
          </div>

          <div>
            <label className="mb-1 block text-xs font-semibold text-slate-700">
              Người thực hiện
            </label>
            <div className="relative">
              <Search className="absolute left-2.5 top-1/2 h-3.5 w-3.5 -translate-y-1/2 text-slate-400" />
              <input
                type="text"
                value={actor}
                onChange={(e) => {
                  setActor(e.target.value);
                  setPageIndex(1);
                }}
                placeholder="Tên hoặc ID..."
                className="h-9 w-full rounded-lg border border-slate-200 bg-white pl-8 pr-2.5 text-xs"
              />
            </div>
          </div>

          <div>
            <label className="mb-1 block text-xs font-semibold text-slate-700">Từ ngày</label>
            <input
              type="date"
              value={fromDate}
              onChange={(e) => {
                setFromDate(e.target.value);
                setPageIndex(1);
              }}
              className="h-9 w-full rounded-lg border border-slate-200 bg-white px-2.5 text-xs"
            />
          </div>

          <div>
            <label className="mb-1 block text-xs font-semibold text-slate-700">Đến ngày</label>
            <input
              type="date"
              value={toDate}
              onChange={(e) => {
                setToDate(e.target.value);
                setPageIndex(1);
              }}
              className="h-9 w-full rounded-lg border border-slate-200 bg-white px-2.5 text-xs"
            />
          </div>
        </div>
      </div>

      {error && (
        <div
          role="alert"
          className="rounded-xl border border-rose-200 bg-rose-50 px-4 py-3 text-xs text-rose-700"
        >
          {error}
        </div>
      )}

      {/* Table */}
      <div className="overflow-hidden rounded-xl border border-slate-200 bg-white shadow-sm">
        <div className="overflow-x-auto">
          <table className="w-full min-w-[760px] border-collapse text-left text-xs">
            <thead className="border-b border-slate-200 bg-slate-50 text-[11px] font-bold uppercase tracking-wider text-slate-500">
              <tr>
                <th className="px-5 py-3">Thời gian</th>
                <th className="px-4 py-3">Đối tượng</th>
                <th className="px-4 py-3">Hành động</th>
                <th className="px-4 py-3">Người thực hiện</th>
                <th className="px-4 py-3 text-right">Snapshot</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-100">
              {loading ? (
                <tr>
                  <td colSpan={5} className="px-5 py-12 text-center text-slate-500">
                    <span className="inline-flex items-center gap-2">
                      <Loader2 className="h-4 w-4 animate-spin text-blue-600" />
                      Đang tải nhật ký...
                    </span>
                  </td>
                </tr>
              ) : items.length === 0 ? (
                <tr>
                  <td colSpan={5} className="px-5 py-12 text-center text-slate-500">
                    Không có bản ghi nhật ký nào phù hợp bộ lọc.
                  </td>
                </tr>
              ) : (
                items.map((log) => {
                  const badge = actionBadge(log.action);
                  return (
                    <tr
                      key={log.id}
                      className="transition-colors hover:bg-blue-50/40"
                    >
                      <td className="px-5 py-3.5 whitespace-nowrap text-slate-600 tabular-nums">
                        {formatDateTime(log.timestamp)}
                      </td>
                      <td className="px-4 py-3.5">
                        <p className="font-semibold text-slate-900">
                          {entityLabel(log.entityType)}
                        </p>
                        <p className="font-mono text-[11px] text-slate-500 truncate max-w-[220px]">
                          {log.entityId}
                        </p>
                      </td>
                      <td className="px-4 py-3.5 whitespace-nowrap">
                        <span
                          className={`inline-flex rounded-full border px-2.5 py-0.5 text-[11px] font-semibold ${badge.className}`}
                        >
                          {badge.label}
                        </span>
                      </td>
                      <td className="px-4 py-3.5 text-slate-700">{log.actor}</td>
                      <td className="px-4 py-3.5 text-right whitespace-nowrap">
                        <button
                          type="button"
                          onClick={() => setSelected(log)}
                          className="inline-flex items-center gap-1 rounded-lg border border-blue-200 bg-blue-50 px-2.5 py-1 text-[11px] font-semibold text-blue-700 hover:bg-blue-100"
                        >
                          <Eye className="h-3 w-3" />
                          <span>Chi tiết</span>
                        </button>
                      </td>
                    </tr>
                  );
                })
              )}
            </tbody>
          </table>
        </div>

        {result && totalPages > 1 && (
          <div className="flex items-center justify-between border-t border-slate-100 px-5 py-3 text-xs">
            <span className="text-slate-500 tabular-nums">
              Trang {pageIndex} / {totalPages} · {result.totalCount} bản ghi
            </span>
            <div className="flex gap-2">
              <button
                type="button"
                disabled={pageIndex <= 1}
                onClick={() => setPageIndex((p) => p - 1)}
                className="rounded-lg border border-slate-200 px-3 py-1.5 font-semibold text-slate-700 hover:bg-slate-50 disabled:opacity-40"
              >
                Trước
              </button>
              <button
                type="button"
                disabled={pageIndex >= totalPages}
                onClick={() => setPageIndex((p) => p + 1)}
                className="rounded-lg border border-slate-200 px-3 py-1.5 font-semibold text-slate-700 hover:bg-slate-50 disabled:opacity-40"
              >
                Sau
              </button>
            </div>
          </div>
        )}
      </div>

      {/* Snapshot detail modal */}
      {selected &&
        createPortal(
          <div
            className="fixed inset-0 !m-0 z-[95] flex items-center justify-center bg-slate-950/60 p-4"
            onClick={() => setSelected(null)}
          >
            <div
              role="dialog"
              aria-modal="true"
              onClick={(e) => e.stopPropagation()}
              className="flex max-h-[90vh] w-full max-w-4xl flex-col overflow-hidden rounded-2xl bg-white shadow-2xl"
            >
              <div className="flex items-start justify-between gap-3 border-b border-slate-200 px-5 py-4">
                <div>
                  <h3 className="text-sm font-bold text-slate-900">
                    Chi tiết thay đổi — {entityLabel(selected.entityType)}
                  </h3>
                  <dl className="mt-2 space-y-1 text-xs text-slate-600">
                    <div className="flex flex-wrap items-baseline gap-x-2">
                      <dt className="w-28 shrink-0 text-slate-500">ID:</dt>
                      <dd className="font-mono text-slate-800 break-all">{selected.entityId}</dd>
                    </div>
                    <div className="flex flex-wrap items-baseline gap-x-2">
                      <dt className="w-28 shrink-0 text-slate-500">Người thực hiện:</dt>
                      <dd className="font-semibold text-slate-800">{selected.actor}</dd>
                    </div>
                    <div className="flex flex-wrap items-baseline gap-x-2">
                      <dt className="w-28 shrink-0 text-slate-500">Thời gian:</dt>
                      <dd className="tabular-nums text-slate-800">{formatDateTime(selected.timestamp)}</dd>
                    </div>
                  </dl>
                </div>
                <button
                  type="button"
                  onClick={() => setSelected(null)}
                  className="rounded-lg p-1.5 text-slate-400 hover:bg-slate-100 hover:text-slate-700"
                >
                  <X className="h-4 w-4" />
                </button>
              </div>
              <div className="flex-1 overflow-y-auto p-5 space-y-3">
                {selected.note && (
                  <p className="rounded-lg border border-slate-200 bg-slate-50 px-3 py-2 text-xs text-slate-700">
                    <strong>Ghi chú:</strong> {selected.note}
                  </p>
                )}
                <AuditDiffViewer
                  beforeJson={selected.beforeJson}
                  afterJson={selected.afterJson}
                />
              </div>
            </div>
          </div>,
          document.body,
        )}
    </div>
  );
}
