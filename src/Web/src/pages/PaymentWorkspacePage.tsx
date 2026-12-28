import { useCallback, useEffect, useMemo, useState } from 'react';
import {
  AlertCircle,
  ArrowLeft,
  Calendar,
  CheckCircle2,
  Loader2,
  RefreshCw,
  Search,
} from 'lucide-react';
import { contractService } from '../services/contractService';
import { productionService } from '../services/productionService';
import { paymentService } from '../services/paymentService';
import type { Contract } from '../types/contract';
import type { BillingPeriodDto } from '../types/production';
import type { PaymentStatementDto } from '../types/payment';
import { StatusBadge } from '../components/StatusBadge';
import { ContractPaymentsTab } from '../components/ContractPaymentsTab';

type TabKey = 'pending' | 'history';
type PendingFilter = 'all' | 'assigned' | 'unassigned';
type HistoryFilter = 'all' | 'draft' | 'submitted' | 'approved' | 'rejected';

interface EnrichedPaymentContract {
  contract: Contract;
  closedPeriodsWithoutPayment: BillingPeriodDto[];
  activeStatements: PaymentStatementDto[];
  latestStatement: PaymentStatementDto | null;
}

function formatDate(raw?: string | null): string {
  if (!raw) return '—';
  const datePart = raw.slice(0, 10);
  const parts = datePart.split('-');
  if (parts.length !== 3) return raw;
  return `${parts[2]}/${parts[1]}/${parts[0]}`;
}

function formatMoney(value: number): string {
  return new Intl.NumberFormat('vi-VN').format(value) + ' đ';
}

function statementCategory(statusName: string): Exclude<HistoryFilter, 'all'> {
  if (statusName === 'Approved' || statusName === 'Signed' || statusName === 'Issued') {
    return 'approved';
  }
  if (statusName === 'Submitted' || statusName === 'Signing') {
    return 'submitted';
  }
  if (statusName === 'Rejected' || statusName === 'RevisionRequested') {
    return 'rejected';
  }
  return 'draft';
}

export default function PaymentWorkspacePage() {
  const [tab, setTab] = useState<TabKey>('pending');
  const [search, setSearch] = useState('');
  const [pendingFilter, setPendingFilter] = useState<PendingFilter>('all');
  const [historyFilter, setHistoryFilter] = useState<HistoryFilter>('all');
  const [items, setItems] = useState<EnrichedPaymentContract[]>([]);
  const [isLoading, setIsLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [selectedContractId, setSelectedContractId] = useState<string | null>(null);

  const loadData = useCallback(async () => {
    setIsLoading(true);
    setError(null);
    try {
      const paged = await contractService.getContracts({ pageSize: 100 });
      const activeContracts = (paged.items ?? []).filter(
        (c) => c.status === 'Approved' || c.status === 'Active',
      );

      const [periodResults, statementResults] = await Promise.all([
        Promise.allSettled(
          activeContracts.map((c) => productionService.getPeriodsByContract(c.id)),
        ),
        Promise.allSettled(
          activeContracts.map((c) => paymentService.getByContract(c.id)),
        ),
      ]);

      const enriched: EnrichedPaymentContract[] = activeContracts.map((contract, idx) => {
        const pRes = periodResults[idx];
        const sRes = statementResults[idx];
        const periods = pRes.status === 'fulfilled' ? pRes.value ?? [] : [];
        const statements = sRes.status === 'fulfilled' ? sRes.value ?? [] : [];

        const activeStatements = [...statements]
          .filter((s) => s.statusName !== 'Cancelled')
          .sort((a, b) => (b.createdAt || '').localeCompare(a.createdAt || ''));

        const coveredPeriodIds = new Set(activeStatements.map((s) => s.periodId));
        const closedPeriodsWithoutPayment = periods.filter(
          (p) =>
            (p.statusName === 'Closed' || p.isLocked) &&
            !coveredPeriodIds.has(p.id),
        );

        return {
          contract,
          closedPeriodsWithoutPayment,
          activeStatements,
          latestStatement: activeStatements[0] ?? null,
        };
      });

      setItems(enriched);
    } catch (err) {
      setError(
        err instanceof Error
          ? err.message
          : 'Không thể tải danh sách hợp đồng thanh toán.',
      );
    } finally {
      setIsLoading(false);
    }
  }, []);

  useEffect(() => {
    void loadData();
  }, [loadData]);

  const pendingItems = useMemo(
    () => items.filter((item) => item.closedPeriodsWithoutPayment.length > 0),
    [items],
  );
  const historyItems = useMemo(
    () => items.filter((item) => item.activeStatements.length > 0),
    [items],
  );

  const visibleItems = useMemo(() => {
    const base = tab === 'pending' ? pendingItems : historyItems;
    const q = search.trim().toLowerCase();

    return base.filter((item) => {
      if (tab === 'pending') {
        if (pendingFilter === 'assigned' && !item.contract.paymentOwnerUserId) return false;
        if (pendingFilter === 'unassigned' && item.contract.paymentOwnerUserId) return false;
      } else if (historyFilter !== 'all') {
        const latest = item.latestStatement;
        if (!latest || statementCategory(latest.statusName) !== historyFilter) return false;
      }

      if (q) {
        const matchCode = item.contract.code?.toLowerCase().includes(q);
        const matchTitle = item.contract.title?.toLowerCase().includes(q);
        const matchCustomer = item.contract.customerName?.toLowerCase().includes(q);
        const matchStatement = item.latestStatement?.statementNumber
          ?.toLowerCase()
          .includes(q);
        if (!matchCode && !matchTitle && !matchCustomer && !matchStatement) return false;
      }
      return true;
    });
  }, [historyFilter, historyItems, pendingFilter, pendingItems, search, tab]);

  const selectedItem = selectedContractId
    ? items.find((item) => item.contract.id === selectedContractId) ?? null
    : null;

  if (selectedItem) {
    const c = selectedItem.contract;
    return (
      <div className="space-y-4">
        <div className="flex items-center justify-between gap-3">
          <button
            type="button"
            onClick={() => {
              setSelectedContractId(null);
              void loadData();
            }}
            aria-label="Quay lại"
            title="Quay lại"
            className="inline-flex h-9 w-9 shrink-0 items-center justify-center rounded-lg border border-slate-200 bg-white text-slate-600 shadow-sm transition hover:bg-slate-50 hover:text-slate-900"
          >
            <ArrowLeft className="h-4 w-4" />
          </button>

          <button
            type="button"
            onClick={() => void loadData()}
            disabled={isLoading}
            className="inline-flex items-center gap-1.5 rounded-lg border border-slate-200 bg-white px-3 py-2 text-xs font-semibold text-slate-700 hover:bg-slate-50 disabled:opacity-50"
          >
            <RefreshCw className={`h-3.5 w-3.5 ${isLoading ? 'animate-spin' : ''}`} />
            <span>Làm mới</span>
          </button>
        </div>

        <div className="rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
          <div className="flex flex-wrap items-center justify-between gap-3">
            <div className="min-w-0">
              <div className="flex flex-wrap items-center gap-2">
                <span className="text-sm font-bold text-blue-700">{c.code}</span>
                <StatusBadge status={c.status} />
                {selectedItem.closedPeriodsWithoutPayment.length > 0 && (
                  <span className="rounded-full border border-amber-200 bg-amber-50 px-2.5 py-0.5 text-[11px] font-semibold text-amber-800">
                    {selectedItem.closedPeriodsWithoutPayment.length} kỳ chờ lập bảng thanh toán
                  </span>
                )}
              </div>
              <h2 className="mt-1 text-base font-bold text-slate-900">{c.title}</h2>
              <p className="mt-0.5 text-xs text-slate-500">
                Khách hàng: <strong className="text-slate-700">{c.customerName}</strong> · Hiệu lực:{' '}
                <strong className="text-slate-700">
                  {formatDate(c.effectiveFrom)} – {formatDate(c.effectiveTo)}
                </strong>
              </p>
            </div>
          </div>
        </div>

        <div className="rounded-xl border border-slate-200 bg-white p-6 shadow-sm">
          <ContractPaymentsTab
            contractId={c.id}
            contractCode={c.code}
            paymentOwnerUserId={c.paymentOwnerUserId}
            paymentOwnerName={c.paymentOwnerName}
          />
        </div>
      </div>
    );
  }

  return (
    <div className="space-y-4">
      {/* Segmented tabs matching ProductionWorkspacePage */}
      <div className="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-slate-200 bg-white p-2 shadow-sm">
        <div className="flex items-center gap-1.5">
          <button
            type="button"
            onClick={() => setTab('pending')}
            className={`inline-flex items-center gap-2 rounded-lg px-4 py-2 text-xs font-semibold transition-colors ${
              tab === 'pending'
                ? 'bg-blue-600 text-white shadow-sm'
                : 'text-slate-600 hover:bg-slate-100 hover:text-slate-900'
            }`}
          >
            <span>Chờ thực hiện</span>
            <span
              className={`rounded-full px-1.5 py-0.5 text-[10px] font-bold tabular-nums ${
                tab === 'pending'
                  ? 'bg-white/20 text-white'
                  : pendingItems.length > 0
                    ? 'bg-amber-100 text-amber-800'
                    : 'bg-slate-100 text-slate-600'
              }`}
            >
              {pendingItems.length}
            </span>
          </button>

          <button
            type="button"
            onClick={() => setTab('history')}
            className={`inline-flex items-center gap-2 rounded-lg px-4 py-2 text-xs font-semibold transition-colors ${
              tab === 'history'
                ? 'bg-blue-600 text-white shadow-sm'
                : 'text-slate-600 hover:bg-slate-100 hover:text-slate-900'
            }`}
          >
            <span>Lịch sử thực hiện</span>
            <span
              className={`rounded-full px-1.5 py-0.5 text-[10px] font-bold tabular-nums ${
                tab === 'history'
                  ? 'bg-white/20 text-white'
                  : 'bg-slate-100 text-slate-600'
              }`}
            >
              {historyItems.length}
            </span>
          </button>
        </div>

        <button
          type="button"
          onClick={() => void loadData()}
          disabled={isLoading}
          className="inline-flex items-center gap-1.5 rounded-lg border border-slate-200 bg-white px-3.5 py-2 text-xs font-semibold text-slate-700 hover:bg-slate-50 disabled:opacity-50"
        >
          <RefreshCw className={`h-3.5 w-3.5 ${isLoading ? 'animate-spin' : ''}`} />
          <span>Làm mới</span>
        </button>
      </div>

      {/* Search & quick filter */}
      <div className="rounded-xl border border-slate-200 bg-white p-4 shadow-sm">
        <div className="flex flex-col gap-3 md:flex-row md:items-end">
          <div className="flex-1">
            <label className="mb-1.5 block text-xs font-semibold text-slate-700">
              Tìm kiếm hợp đồng
            </label>
            <div className="relative">
              <Search className="absolute left-3 top-1/2 h-4 w-4 -translate-y-1/2 text-slate-400" />
              <input
                type="text"
                value={search}
                onChange={(e) => setSearch(e.target.value)}
                placeholder="Tìm theo mã hợp đồng, tên hợp đồng, khách hàng, mã bảng thanh toán..."
                className="w-full rounded-lg border border-slate-200 bg-white py-2 pl-9 pr-3 text-xs text-slate-900 placeholder-slate-400 focus:border-blue-500 focus:outline-none focus:ring-2 focus:ring-blue-500/20"
              />
            </div>
          </div>

          <div className="flex flex-wrap items-center gap-2">
            {tab === 'pending' ? (
              <select
                aria-label="Lọc nhanh chờ thực hiện"
                value={pendingFilter}
                onChange={(e) => setPendingFilter(e.target.value as PendingFilter)}
                className="h-9 rounded-lg border border-slate-200 bg-white px-3 text-xs font-medium text-slate-700 focus:border-blue-500 focus:outline-none"
              >
                <option value="all">Tất cả chờ thực hiện</option>
                <option value="assigned">Đã gán kế toán</option>
                <option value="unassigned">Chưa gán kế toán</option>
              </select>
            ) : (
              <select
                aria-label="Lọc nhanh lịch sử thực hiện"
                value={historyFilter}
                onChange={(e) => setHistoryFilter(e.target.value as HistoryFilter)}
                className="h-9 rounded-lg border border-slate-200 bg-white px-3 text-xs font-medium text-slate-700 focus:border-blue-500 focus:outline-none"
              >
                <option value="all">Tất cả trạng thái</option>
                <option value="draft">Chưa gửi duyệt</option>
                <option value="submitted">Đang trình duyệt</option>
                <option value="approved">Đã duyệt</option>
                <option value="rejected">Từ chối / Yêu cầu sửa</option>
              </select>
            )}
            <span className="text-xs text-slate-500 tabular-nums whitespace-nowrap">
              {visibleItems.length} hợp đồng
            </span>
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

      {/* Contracts table */}
      <div className="overflow-hidden rounded-xl border border-slate-200 bg-white shadow-sm">
        {isLoading ? (
          <div className="flex items-center justify-center gap-2 py-12 text-xs text-slate-500">
            <Loader2 className="h-4 w-4 animate-spin text-blue-600" />
            <span>Đang tải danh sách hợp đồng...</span>
          </div>
        ) : visibleItems.length === 0 ? (
          <div className="py-12 text-center">
            <Calendar className="mx-auto mb-2 h-8 w-8 text-slate-300" />
            <p className="text-xs font-semibold text-slate-700">
              {tab === 'pending'
                ? 'Không có hợp đồng nào có kỳ đã chốt chờ lập bảng thanh toán.'
                : 'Chưa có lịch sử lập bảng thanh toán nào.'}
            </p>
          </div>
        ) : (
          <div className="overflow-x-auto">
            <table className="w-full min-w-[760px] border-collapse text-left text-xs">
              <thead className="border-b border-slate-200 bg-slate-50 text-[11px] font-bold uppercase tracking-wider text-slate-500">
                <tr>
                  <th className="px-5 py-3">Hợp đồng</th>
                  <th className="px-4 py-3">Khách hàng</th>
                  <th className="px-4 py-3">Kế toán phụ trách</th>
                  <th className="px-4 py-3">
                    {tab === 'pending' ? 'Kỳ đã chốt chờ lập' : 'Bảng thanh toán gần nhất'}
                  </th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-100">
                {visibleItems.map((item) => {
                  const { contract, closedPeriodsWithoutPayment, latestStatement, activeStatements } = item;
                  return (
                    <tr
                      key={contract.id}
                      onClick={() => setSelectedContractId(contract.id)}
                      className="cursor-pointer transition-colors hover:bg-blue-50/40"
                    >
                      <td className="px-5 py-3.5">
                        <p className="font-bold text-blue-700">{contract.code}</p>
                        <p className="mt-0.5 text-[11px] text-slate-500 line-clamp-1">
                          {contract.title}
                        </p>
                      </td>
                      <td className="px-4 py-3.5 text-slate-700">
                        {contract.customerName || '—'}
                      </td>
                      <td className="px-4 py-3.5 text-slate-700">
                        {contract.paymentOwnerName ? (
                          <span className="font-medium text-slate-800">
                            {contract.paymentOwnerName}
                          </span>
                        ) : (
                          <span className="text-amber-700 font-medium">Chưa gán</span>
                        )}
                      </td>
                      <td className="px-4 py-3.5 whitespace-nowrap">
                        {tab === 'pending' ? (
                          <div className="space-y-1">
                            <span className="inline-flex items-center gap-1 rounded-full border border-amber-200 bg-amber-50 px-2.5 py-0.5 text-[11px] font-semibold text-amber-800">
                              <AlertCircle className="h-3 w-3" />
                              {closedPeriodsWithoutPayment.length} kỳ chưa lập
                            </span>
                            <p className="text-[11px] text-slate-500 tabular-nums">
                              {closedPeriodsWithoutPayment[0].periodCode} (
                              {formatDate(closedPeriodsWithoutPayment[0].fromDate)} –{' '}
                              {formatDate(closedPeriodsWithoutPayment[0].toDate)})
                            </p>
                          </div>
                        ) : latestStatement ? (
                          <div className="space-y-1">
                            <div className="flex items-center gap-2">
                              <span className="font-semibold text-slate-900">
                                {latestStatement.statementNumber}
                              </span>
                              <StatusBadge status={latestStatement.statusName} />
                            </div>
                            <p className="text-[11px] text-slate-500 tabular-nums inline-flex items-center gap-1">
                              <CheckCircle2 className="h-3 w-3 text-emerald-600" />
                              {formatMoney(latestStatement.grandTotal)} · {activeStatements.length} bảng
                            </p>
                          </div>
                        ) : (
                          <span className="text-slate-400">—</span>
                        )}
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        )}
      </div>
    </div>
  );
}
