import { useCallback, useEffect, useMemo, useState } from 'react';
import { useLocation, useNavigate } from 'react-router-dom';
import {
  AlertCircle,
  ArrowLeft,
  Calendar,
  CheckCircle2,
  Loader2,
  Plus,
  RefreshCw,
  Search,
} from 'lucide-react';
import { useAuth } from '../auth/AuthContext';
import { contractService } from '../services/contractService';
import { productionService } from '../services/productionService';
import type { Contract } from '../types/contract';
import type { BillingPeriodDto } from '../types/production';
import { StatusBadge } from '../components/StatusBadge';
import { ProductionRecordsTab } from '../components/ProductionRecordsTab';
import { ContractPeriodsTab } from '../components/ContractPeriodsTab';

type TabKey = 'pending' | 'processed';
type PendingFilter = 'all' | 'missing' | 'expired';
type ProcessedFilter = 'all' | 'open' | 'closed';

interface EnrichedContract {
  contract: Contract;
  periods: BillingPeriodDto[];
  latestPeriod: BillingPeriodDto | null;
  category: 'pending' | 'processed';
  pendingReason?: 'missing' | 'expired';
  processedStatus?: 'open' | 'closed';
}

function getTodayStr(): string {
  const now = new Date();
  return new Date(now.getTime() - now.getTimezoneOffset() * 60_000).toISOString().slice(0, 10);
}

function formatDate(raw?: string | null): string {
  if (!raw) return '—';
  const datePart = raw.slice(0, 10);
  const parts = datePart.split('-');
  if (parts.length !== 3) return raw;
  return `${parts[2]}/${parts[1]}/${parts[0]}`;
}

export default function ProductionWorkspacePage() {
  const [tab, setTab] = useState<TabKey>('pending');
  const [search, setSearch] = useState('');
  const [pendingFilter, setPendingFilter] = useState<PendingFilter>('all');
  const [processedFilter, setProcessedFilter] = useState<ProcessedFilter>('all');
  const [items, setItems] = useState<EnrichedContract[]>([]);
  const [isLoading, setIsLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const location = useLocation();
  const navigate = useNavigate();
  const { user, hasPermission } = useAuth();
  const canCreatePeriod =
    user?.department?.code?.toUpperCase() === 'KT' && hasPermission('production.manage');
  const [selectedContractId, setSelectedContractId] = useState<string | null>(null);
  const [selectedFromTab, setSelectedFromTab] = useState<TabKey>('pending');
  const [createPeriodOpen, setCreatePeriodOpen] = useState(false);
  const [selectedPeriodRange, setSelectedPeriodRange] = useState<{ from: string; to: string } | null>(null);

  useEffect(() => {
    const state = location.state as { contractId?: string; from?: string; to?: string } | null;
    if (!state?.contractId) return;
    setSelectedContractId(state.contractId);
    setSelectedFromTab('processed');
    if (state.from && state.to) {
      setSelectedPeriodRange({ from: state.from, to: state.to });
    }
    navigate(location.pathname, { replace: true, state: null });
  }, [location.pathname, location.state, navigate]);

  const loadData = useCallback(async () => {
    setIsLoading(true);
    setError(null);
    try {
      const paged = await contractService.getContracts({ pageSize: 100 });
      const activeContracts = (paged.items ?? []).filter(
        (c) => c.status === 'Approved' || c.status === 'Active',
      );
      const todayStr = getTodayStr();

      const periodResults = await Promise.allSettled(
        activeContracts.map((c) => productionService.getPeriodsByContract(c.id)),
      );

      const enriched: EnrichedContract[] = activeContracts.map((contract, idx) => {
        const res = periodResults[idx];
        const periods = res.status === 'fulfilled' ? res.value ?? [] : [];
        const sortedPeriods = [...periods].sort((a, b) =>
          b.toDate.localeCompare(a.toDate),
        );
        const latestPeriod = sortedPeriods[0] ?? null;

        if (!latestPeriod) {
          return {
            contract,
            periods,
            latestPeriod: null,
            category: 'pending',
            pendingReason: 'missing',
          };
        }

        if (latestPeriod.toDate < todayStr) {
          return {
            contract,
            periods,
            latestPeriod,
            category: 'pending',
            pendingReason: 'expired',
          };
        }

        const isClosed = latestPeriod.statusName === 'Closed' || latestPeriod.isLocked;
        return {
          contract,
          periods,
          latestPeriod,
          category: 'processed',
          processedStatus: isClosed ? 'closed' : 'open',
        };
      });

      setItems(enriched);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Không thể tải danh sách hợp đồng sản lượng.');
    } finally {
      setIsLoading(false);
    }
  }, []);

  useEffect(() => {
    void loadData();
  }, [loadData]);

  const pendingItems = useMemo(
    () => items.filter((item) => item.category === 'pending'),
    [items],
  );
  const processedItems = useMemo(
    () => items.filter((item) => item.category === 'processed'),
    [items],
  );

  const visibleItems = useMemo(() => {
    const base = tab === 'pending' ? pendingItems : processedItems;
    const q = search.trim().toLowerCase();

    return base.filter((item) => {
      if (tab === 'pending' && pendingFilter !== 'all' && item.pendingReason !== pendingFilter) {
        return false;
      }
      if (
        tab === 'processed' &&
        processedFilter !== 'all' &&
        item.processedStatus !== processedFilter
      ) {
        return false;
      }
      if (q) {
        const matchCode = item.contract.code?.toLowerCase().includes(q);
        const matchTitle = item.contract.title?.toLowerCase().includes(q);
        const matchCustomer = item.contract.customerName?.toLowerCase().includes(q);
        if (!matchCode && !matchTitle && !matchCustomer) return false;
      }
      return true;
    });
  }, [pendingFilter, pendingItems, processedFilter, processedItems, search, tab]);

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
              setCreatePeriodOpen(false);
              setSelectedPeriodRange(null);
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
                <span
                  className={`rounded-full px-2.5 py-0.5 text-[11px] font-semibold ${
                    selectedFromTab === 'pending'
                      ? 'bg-amber-50 text-amber-700 border border-amber-200'
                      : 'bg-emerald-50 text-emerald-700 border border-emerald-200'
                  }`}
                >
                  {selectedFromTab === 'pending' ? 'Chờ xử lý' : 'Đã xử lý'}
                </span>
              </div>
              <h2 className="mt-1 text-base font-bold text-slate-900">{c.title}</h2>
              <p className="mt-0.5 text-xs text-slate-500">
                Khách hàng: <strong className="text-slate-700">{c.customerName}</strong> · Hiệu lực:{' '}
                <strong className="text-slate-700">
                  {formatDate(c.effectiveFrom)} – {formatDate(c.effectiveTo)}
                </strong>
              </p>
            </div>

            <button
              type="button"
              disabled={!canCreatePeriod || (c.status !== 'Approved' && c.status !== 'Active')}
              title={
                !canCreatePeriod
                  ? 'Chỉ tài khoản phòng Khai thác (KT) mới được tạo kỳ thanh toán.'
                  : undefined
              }
              onClick={() => setCreatePeriodOpen((prev) => !prev)}
              className="inline-flex h-9 shrink-0 items-center gap-1.5 rounded-lg bg-blue-600 px-3.5 text-xs font-semibold text-white shadow-sm hover:bg-blue-700 disabled:cursor-not-allowed disabled:bg-slate-300"
            >
              <Plus className="h-3.5 w-3.5" />
              <span>Tạo kỳ</span>
            </button>
          </div>
        </div>

        <div className="rounded-xl border border-slate-200 bg-white p-6 shadow-sm space-y-8">
          <ContractPeriodsTab
            contractId={c.id}
            contractCode={c.code}
            contractStatus={c.status}
            contractEffectiveFrom={c.effectiveFrom.slice(0, 10)}
            contractEffectiveTo={c.effectiveTo.slice(0, 10)}
            hideCreateButton
            externalCreateOpen={createPeriodOpen}
            onExternalCreateOpenChange={setCreatePeriodOpen}
            onPeriodsChanged={() => void loadData()}
            onSelectPeriod={(period) => {
              setSelectedPeriodRange({ from: period.fromDate, to: period.toDate });
            }}
          />
          <div className="border-t border-slate-200 pt-6">
            <ProductionRecordsTab
              contractId={c.id}
              contractCode={c.code}
              contractStatus={c.status}
              initialFrom={selectedPeriodRange?.from}
              initialTo={selectedPeriodRange?.to}
            />
          </div>
        </div>
      </div>
    );
  }

  return (
    <div className="space-y-4">
      {/* Segmented tabs matching WorkflowInboxPage */}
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
            <span>Chờ xử lý</span>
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
            onClick={() => setTab('processed')}
            className={`inline-flex items-center gap-2 rounded-lg px-4 py-2 text-xs font-semibold transition-colors ${
              tab === 'processed'
                ? 'bg-blue-600 text-white shadow-sm'
                : 'text-slate-600 hover:bg-slate-100 hover:text-slate-900'
            }`}
          >
            <span>Đã xử lý</span>
            <span
              className={`rounded-full px-1.5 py-0.5 text-[10px] font-bold tabular-nums ${
                tab === 'processed'
                  ? 'bg-white/20 text-white'
                  : 'bg-slate-100 text-slate-600'
              }`}
            >
              {processedItems.length}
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
                placeholder="Tìm theo mã hợp đồng, tên hợp đồng, khách hàng..."
                className="w-full rounded-lg border border-slate-200 bg-white py-2 pl-9 pr-3 text-xs text-slate-900 placeholder-slate-400 focus:border-blue-500 focus:outline-none focus:ring-2 focus:ring-blue-500/20"
              />
            </div>
          </div>

          <div className="flex flex-wrap items-center gap-2">
            {tab === 'pending' ? (
              <select
                aria-label="Lọc nhanh chờ xử lý"
                value={pendingFilter}
                onChange={(e) => setPendingFilter(e.target.value as PendingFilter)}
                className="h-9 rounded-lg border border-slate-200 bg-white px-3 text-xs font-medium text-slate-700 focus:border-blue-500 focus:outline-none"
              >
                <option value="all">Tất cả chờ xử lý</option>
                <option value="missing">Chưa có kỳ thanh toán</option>
                <option value="expired">Kỳ thanh toán đã hết hạn</option>
              </select>
            ) : (
              <select
                aria-label="Lọc nhanh đã xử lý"
                value={processedFilter}
                onChange={(e) => setProcessedFilter(e.target.value as ProcessedFilter)}
                className="h-9 rounded-lg border border-slate-200 bg-white px-3 text-xs font-medium text-slate-700 focus:border-blue-500 focus:outline-none"
              >
                <option value="all">Tất cả đã xử lý</option>
                <option value="open">Kỳ đang mở (Open)</option>
                <option value="closed">Kỳ đã chốt (Closed)</option>
              </select>
            )}
            <span className="text-xs text-slate-500 tabular-nums">
              {visibleItems.length} hợp đồng
            </span>
          </div>
        </div>
      </div>

      {error && (
        <div role="alert" className="rounded-xl border border-rose-200 bg-rose-50 px-4 py-3 text-xs text-rose-700">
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
                ? 'Không có hợp đồng nào chờ xử lý sản lượng.'
                : 'Chưa có hợp đồng nào đã có kỳ thanh toán còn hiệu lực.'}
            </p>
          </div>
        ) : (
          <div className="overflow-x-auto">
            <table className="w-full min-w-[700px] border-collapse text-left text-xs">
              <thead className="border-b border-slate-200 bg-slate-50 text-[11px] font-bold uppercase tracking-wider text-slate-500">
                <tr>
                  <th className="px-5 py-3">Hợp đồng</th>
                  <th className="px-4 py-3">Khách hàng</th>
                  <th className="px-4 py-3">Hiệu lực</th>
                  <th className="px-4 py-3">Tình trạng kỳ</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-100">
                {visibleItems.map((item) => {
                  const { contract, latestPeriod, pendingReason, processedStatus } = item;
                  return (
                    <tr
                      key={contract.id}
                      onClick={() => {
                        setSelectedFromTab(tab);
                        setSelectedContractId(contract.id);
                      }}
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
                      <td className="px-4 py-3.5 text-slate-600 tabular-nums whitespace-nowrap">
                        {formatDate(contract.effectiveFrom)} – {formatDate(contract.effectiveTo)}
                      </td>
                      <td className="px-4 py-3.5 whitespace-nowrap">
                        {tab === 'pending' ? (
                          <div className="space-y-1">
                            <span className="inline-flex items-center gap-1 rounded-full border border-amber-200 bg-amber-50 px-2.5 py-0.5 text-[11px] font-semibold text-amber-800">
                              <AlertCircle className="h-3 w-3" />
                              {pendingReason === 'missing' ? 'Chưa có kỳ' : 'Hết hạn kỳ'}
                            </span>
                            {latestPeriod && (
                              <p className="text-[11px] text-slate-500 tabular-nums">
                                Gần nhất: {formatDate(latestPeriod.toDate)}
                              </p>
                            )}
                          </div>
                        ) : (
                          <div className="space-y-1">
                            <span
                              className={`inline-flex items-center gap-1 rounded-full border px-2.5 py-0.5 text-[11px] font-semibold ${
                                processedStatus === 'closed'
                                  ? 'border-slate-200 bg-slate-100 text-slate-700'
                                  : 'border-emerald-200 bg-emerald-50 text-emerald-700'
                              }`}
                            >
                              <CheckCircle2 className="h-3 w-3" />
                              {processedStatus === 'closed' ? 'Đã chốt' : 'Đang mở'}
                            </span>
                            {latestPeriod && (
                              <p className="text-[11px] text-slate-500 tabular-nums">
                                {formatDate(latestPeriod.fromDate)} – {formatDate(latestPeriod.toDate)}
                              </p>
                            )}
                          </div>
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
