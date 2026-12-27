import React, { useCallback, useEffect, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import {
  AlertTriangle,
  Calendar,
  CheckCircle2,
  Loader2,
  Lock,
  Plus,
  Unlock,
  X,
} from 'lucide-react';
import { productionService } from '../services/productionService';
import { ApiError } from '../services/api';
import { useAuth } from '../auth/AuthContext';
import type { BillingPeriodDto, BillingPeriodOverlapResult } from '../types/production';

interface ContractPeriodsTabProps {
  contractId: string;
  contractCode: string;
  contractStatus: string;
  contractEffectiveFrom?: string;
  contractEffectiveTo?: string;
  onNotify?: (title: string, desc: string) => void;
  hideCreateButton?: boolean;
  externalCreateOpen?: boolean;
  onExternalCreateOpenChange?: (open: boolean) => void;
  onPeriodsChanged?: () => void;
  onSelectPeriod?: (period: BillingPeriodDto) => void;
}

export const ContractPeriodsTab: React.FC<ContractPeriodsTabProps> = ({
  contractId,
  contractStatus,
  contractEffectiveFrom = '',
  contractEffectiveTo = '',
  onNotify,
  hideCreateButton = false,
  externalCreateOpen,
  onExternalCreateOpenChange,
  onPeriodsChanged,
  onSelectPeriod,
}) => {
  const navigate = useNavigate();
  const [periods, setPeriods] = useState<BillingPeriodDto[]>([]);
  const [isLoading, setIsLoading] = useState(false);
  const [errorBanner, setErrorBanner] = useState<string | null>(null);

  // Inline create period form state
  const [internalCreateOpen, setInternalCreateOpen] = useState(false);
  const isCreateOpen = externalCreateOpen ?? internalCreateOpen;
  const setCreateOpen = (open: boolean) => {
    setInternalCreateOpen(open);
    onExternalCreateOpenChange?.(open);
  };

  const [name, setName] = useState('');
  const [fromDate, setFromDate] = useState(contractEffectiveFrom);
  const [toDate, setToDate] = useState(contractEffectiveTo);
  const [overlapWarning, setOverlapWarning] = useState<BillingPeriodOverlapResult | null>(null);
  const [createError, setCreateError] = useState<string | null>(null);
  const [isSubmitting, setIsSubmitting] = useState(false);

  // Unlock period modal (TASK-83)
  const [unlockTarget, setUnlockTarget] = useState<BillingPeriodDto | null>(null);
  const [unlockReason, setUnlockReason] = useState('');
  const [unlockError, setUnlockError] = useState<string | null>(null);

  const { user, hasPermission } = useAuth();
  const isContractApproved = contractStatus === 'Approved' || contractStatus === 'Active';
  const canCreatePeriod =
    user?.department?.code?.toUpperCase() === 'KT' && hasPermission('production.manage');
  const todayStr = (() => {
    const now = new Date();
    return new Date(now.getTime() - now.getTimezoneOffset() * 60_000).toISOString().slice(0, 10);
  })();
  const isContractCurrentlyActive =
    (contractStatus === 'Approved' || contractStatus === 'Active') &&
    (!contractEffectiveTo || contractEffectiveTo >= todayStr);
  const latestPeriodToDate = periods.reduce<string | null>(
    (max, p) => (!max || p.toDate > max ? p.toDate : max),
    null,
  );
  const needsNewPeriodNotice =
    canCreatePeriod && isContractCurrentlyActive && !isLoading
      ? periods.length === 0
        ? 'missing'
        : latestPeriodToDate && latestPeriodToDate < todayStr
          ? 'expired'
          : null
      : null;

  const loadPeriods = useCallback(async () => {
    setIsLoading(true);
    setErrorBanner(null);
    try {
      const list = await productionService.getPeriodsByContract(contractId);
      setPeriods(list);
    } catch (err) {
      setErrorBanner(err instanceof Error ? err.message : 'Không thể tải danh sách kỳ thanh toán.');
    } finally {
      setIsLoading(false);
    }
  }, [contractId]);

  useEffect(() => {
    void loadPeriods();
  }, [loadPeriods]);

  // Reset form fields whenever opened
  useEffect(() => {
    if (isCreateOpen) {
      setName('');
      setFromDate(contractEffectiveFrom);
      setToDate(contractEffectiveTo);
      setOverlapWarning(null);
      setCreateError(null);
    }
  }, [isCreateOpen, contractEffectiveFrom, contractEffectiveTo]);

  useEffect(() => {
    if (!isCreateOpen || !fromDate || !toDate || fromDate > toDate) {
      setOverlapWarning(null);
      return;
    }

    let cancelled = false;
    const timer = setTimeout(async () => {
      try {
        const res = await productionService.checkOverlap({
          contractId,
          fromDate,
          toDate,
        });
        if (!cancelled) {
          setOverlapWarning(res.hasOverlap ? res : null);
        }
      } catch {
        // Ignore transient preview check errors
      }
    }, 250);

    return () => {
      cancelled = true;
      clearTimeout(timer);
    };
  }, [isCreateOpen, contractId, fromDate, toDate]);

  const handleCreatePeriod = async (e: React.FormEvent) => {
    e.preventDefault();
    setCreateError(null);

    if (!name.trim()) {
      setCreateError('Vui lòng nhập tên kỳ thanh toán.');
      return;
    }
    if (!fromDate || !toDate) {
      setCreateError('Vui lòng chọn đầy đủ Từ ngày và Đến ngày.');
      return;
    }
    if (fromDate > toDate) {
      setCreateError('Từ ngày không được lớn hơn Đến ngày.');
      return;
    }
    if (overlapWarning?.hasOverlap) {
      setCreateError(overlapWarning.message || 'Kỳ thanh toán bị chồng thời gian với kỳ khác.');
      return;
    }

    setIsSubmitting(true);
    try {
      const created = await productionService.createPeriod({
        contractId,
        name: name.trim(),
        fromDate,
        toDate,
      });

      setCreateOpen(false);
      onNotify?.('Tạo kỳ thành công', `Đã tạo kỳ ${created.name} (${created.fromDate} - ${created.toDate}).`);
      await loadPeriods();
      onPeriodsChanged?.();
    } catch (err) {
      const msg = err instanceof ApiError || err instanceof Error ? err.message : 'Không thể tạo kỳ.';
      setCreateError(msg);
    } finally {
      setIsSubmitting(false);
    }
  };

  const handleClosePeriod = async (period: BillingPeriodDto) => {
    setErrorBanner(null);
    try {
      const closed = await productionService.closePeriod(period.id);
      onNotify?.('Chốt kỳ thành công', `Kỳ ${closed.name} đã chuyển sang trạng thái Đã chốt (Closed).`);
      await loadPeriods();
      onPeriodsChanged?.();
    } catch (err) {
      setErrorBanner(err instanceof Error ? err.message : 'Không thể chốt kỳ.');
    }
  };

  const handleUnlockPeriod = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!unlockTarget) return;
    setUnlockError(null);
    setIsSubmitting(true);
    try {
      const unlocked = await productionService.unlockPeriod(unlockTarget.id, unlockReason);
      setUnlockTarget(null);
      setUnlockReason('');
      onNotify?.('Mở khóa kỳ thành công', `Kỳ ${unlocked.name} đã được mở lại (Open).`);
      await loadPeriods();
      onPeriodsChanged?.();
    } catch (err) {
      const msg = err instanceof ApiError || err instanceof Error ? err.message : 'Không thể mở khóa kỳ.';
      setUnlockError(msg);
    } finally {
      setIsSubmitting(false);
    }
  };

  return (
    <div className="space-y-4">
      <div className="flex flex-col sm:flex-row sm:items-center sm:justify-between gap-3">
        <div>
          <h3 className="text-sm font-bold text-[#111827]">
            Kỳ sản lượng &amp; Chốt kỳ thanh toán
          </h3>
        </div>

        {!hideCreateButton && (
          <button
            type="button"
            disabled={!isContractApproved || !canCreatePeriod}
            title={
              !canCreatePeriod
                ? 'Chỉ tài khoản phòng Khai thác (KT) mới được tạo kỳ thanh toán.'
                : !isContractApproved
                  ? 'Hợp đồng phải được phê duyệt trước khi tạo kỳ.'
                  : undefined
            }
            onClick={() => setCreateOpen(!isCreateOpen)}
            className="inline-flex items-center gap-1.5 h-9 px-3.5 rounded-lg bg-[#2563EB] hover:bg-blue-700 disabled:bg-slate-300 disabled:cursor-not-allowed text-white text-xs font-semibold shadow-sm"
          >
            <Plus className="w-3.5 h-3.5" />
            <span>Tạo kỳ</span>
          </button>
        )}
      </div>

      {/* Inline create period form */}
      {isCreateOpen && canCreatePeriod && (
        <form
          onSubmit={(e) => void handleCreatePeriod(e)}
          className="rounded-xl border border-blue-200 bg-blue-50/40 p-4 space-y-3"
        >
          <div className="flex items-center justify-between gap-2">
            <h4 className="text-xs font-bold text-slate-900">Thông tin kỳ thanh toán mới</h4>
            <button
              type="button"
              onClick={() => setCreateOpen(false)}
              className="p-1 text-slate-400 hover:text-slate-700"
              title="Đóng"
            >
              <X className="w-4 h-4" />
            </button>
          </div>

          {createError && (
            <div className="p-2.5 rounded-lg bg-rose-50 border border-rose-200 text-xs text-rose-700">
              {createError}
            </div>
          )}

          {overlapWarning?.hasOverlap && (
            <div className="p-2.5 rounded-lg bg-amber-50 border border-amber-300 text-xs text-amber-900 flex items-start gap-2">
              <AlertTriangle className="w-4 h-4 text-amber-600 shrink-0 mt-0.5" />
              <span>{overlapWarning.message}</span>
            </div>
          )}

          <div className="grid grid-cols-1 sm:grid-cols-12 gap-3 text-xs sm:items-end">
            <div className="sm:col-span-5">
              <label className="block font-semibold text-slate-700 mb-1">Tên kỳ *</label>
              <input
                type="text"
                required
                placeholder="Ví dụ: Kỳ tháng 12/2026"
                value={name}
                onChange={(e) => setName(e.target.value)}
                className="w-full h-9 px-3 rounded-lg border border-slate-200 bg-white focus:border-blue-500 focus:outline-none"
              />
            </div>

            <div className="sm:col-span-3">
              <label className="block font-semibold text-slate-700 mb-1">Từ ngày *</label>
              <input
                type="date"
                required
                value={fromDate}
                onChange={(e) => setFromDate(e.target.value)}
                className="w-full h-9 px-3 rounded-lg border border-slate-200 bg-white focus:border-blue-500 focus:outline-none"
              />
            </div>

            <div className="sm:col-span-3">
              <label className="block font-semibold text-slate-700 mb-1">Đến ngày *</label>
              <input
                type="date"
                required
                value={toDate}
                onChange={(e) => setToDate(e.target.value)}
                className="w-full h-9 px-3 rounded-lg border border-slate-200 bg-white focus:border-blue-500 focus:outline-none"
              />
            </div>

            <div className="sm:col-span-1 flex sm:justify-end">
              <button
                type="submit"
                disabled={isSubmitting || Boolean(overlapWarning?.hasOverlap)}
                className="inline-flex h-9 w-full sm:w-auto items-center justify-center gap-1.5 rounded-lg bg-[#2563EB] hover:bg-blue-700 disabled:opacity-50 px-3.5 text-xs font-semibold text-white whitespace-nowrap"
              >
                {isSubmitting ? (
                  <Loader2 className="w-3.5 h-3.5 animate-spin" />
                ) : (
                  <CheckCircle2 className="w-3.5 h-3.5" />
                )}
                <span>Lưu</span>
              </button>
            </div>
          </div>
        </form>
      )}

      {!canCreatePeriod && (
        <div className="flex items-center gap-2 rounded-lg border border-slate-200 bg-slate-50 px-3.5 py-2.5 text-xs text-slate-600">
          <Lock className="w-3.5 h-3.5 shrink-0 text-slate-500" />
          <span>Chỉ tài khoản phòng Khai thác có quyền quản lý sản lượng mới được tạo kỳ thanh toán.</span>
        </div>
      )}

      {needsNewPeriodNotice === 'missing' && !isCreateOpen && (
        <div className="flex items-start gap-2 rounded-lg border border-amber-200 bg-amber-50 px-3.5 py-2.5 text-xs text-amber-900">
          <AlertTriangle className="w-4 h-4 shrink-0 text-amber-600 mt-0.5" />
          <span>
            Hợp đồng đang hoạt động nhưng <strong>chưa có kỳ thanh toán nào</strong>. Vui lòng tạo kỳ thanh toán và nhập sản lượng.
          </span>
        </div>
      )}

      {needsNewPeriodNotice === 'expired' && latestPeriodToDate && !isCreateOpen && (
        <div className="flex items-start gap-2 rounded-lg border border-amber-200 bg-amber-50 px-3.5 py-2.5 text-xs text-amber-900">
          <AlertTriangle className="w-4 h-4 shrink-0 text-amber-600 mt-0.5" />
          <span>
            Tất cả kỳ thanh toán của hợp đồng này đã hết hạn (kỳ gần nhất kết thúc ngày{' '}
            <strong>{latestPeriodToDate.split('-').reverse().join('/')}</strong>). Vui lòng tạo kỳ thanh toán tiếp theo.
          </span>
        </div>
      )}

      {errorBanner && (
        <div className="p-3 rounded-lg bg-rose-50 border border-rose-200 text-xs text-rose-700 flex items-center justify-between gap-2">
          <span>{errorBanner}</span>
          <button type="button" onClick={() => setErrorBanner(null)} className="p-0.5">
            <X className="w-3.5 h-3.5" />
          </button>
        </div>
      )}

      {isLoading ? (
        <div className="py-10 text-center text-xs text-[#6B7280]">Đang tải danh sách kỳ...</div>
      ) : periods.length === 0 ? (
        <div className="py-8 text-center border border-dashed border-[#E5E7EB] rounded-xl bg-[#F8FAFC]">
          <Calendar className="w-7 h-7 text-[#9CA3AF] mx-auto mb-1.5" />
          <p className="text-xs font-semibold text-[#111827]">Chưa có kỳ thanh toán nào</p>
          <p className="text-[11px] text-[#6B7280] mt-1">
            {canCreatePeriod
              ? 'Nhấn “Tạo kỳ” để khai báo thông tin kỳ thanh toán mới.'
              : 'Phòng Khai thác chưa tạo kỳ thanh toán cho hợp đồng này.'}
          </p>
        </div>
      ) : (
        <div className="space-y-3">
          {periods.map((period) => {
            const isClosed = period.statusName === 'Closed' || period.isLocked;
            return (
              <div
                key={period.id}
                role="button"
                tabIndex={0}
                onClick={() => {
                  if (onSelectPeriod) {
                    onSelectPeriod(period);
                  } else {
                    navigate('/production', {
                      state: {
                        contractId,
                        from: period.fromDate,
                        to: period.toDate,
                      },
                    });
                  }
                }}
                onKeyDown={(e) => {
                  if (e.key === 'Enter' || e.key === ' ') {
                    e.preventDefault();
                    if (onSelectPeriod) {
                      onSelectPeriod(period);
                    } else {
                      navigate('/production', {
                        state: {
                          contractId,
                          from: period.fromDate,
                          to: period.toDate,
                        },
                      });
                    }
                  }
                }}
                title="Bấm để xem sản lượng của kỳ này"
                className="border border-[#E5E7EB] hover:border-blue-300 hover:bg-blue-50/30 cursor-pointer rounded-xl bg-white p-4 space-y-3 shadow-sm transition-colors"
              >
                <div className="flex flex-col sm:flex-row sm:items-center sm:justify-between gap-3">
                  <div className="space-y-1">
                    <div className="flex flex-wrap items-center gap-2">
                      <span className="font-mono text-xs font-bold text-[#1E3A8A]">{period.periodCode}</span>
                      <span className="text-xs font-semibold text-[#111827]">{period.name}</span>
                      {isClosed ? (
                        <span className="inline-flex items-center gap-1 px-2.5 py-0.5 rounded text-xs font-semibold bg-amber-50 text-amber-800 border border-amber-200">
                          <Lock className="w-3 h-3" />
                          <span>Đã chốt (Closed)</span>
                        </span>
                      ) : (
                        <span className="inline-flex items-center gap-1 px-2.5 py-0.5 rounded text-xs font-semibold bg-emerald-50 text-emerald-700 border border-emerald-200">
                          <Unlock className="w-3 h-3" />
                          <span>Đang mở (Open)</span>
                        </span>
                      )}
                    </div>

                    <p className="text-[11px] text-[#4B5563]">
                      Khoảng thời gian: <strong>{period.fromDate}</strong> → <strong>{period.toDate}</strong>
                      {isClosed && period.closedByName && (
                        <>
                          {' '}
                          • Chốt bởi: <strong>{period.closedByName}</strong>
                        </>
                      )}
                    </p>
                  </div>

                  <div className="flex items-center gap-2">
                    {!isClosed ? (
                      <button
                        type="button"
                        onClick={(e) => {
                          e.stopPropagation();
                          void handleClosePeriod(period);
                        }}
                        className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-lg bg-[#1E3A8A] hover:bg-blue-900 text-white text-xs font-semibold"
                      >
                        <Lock className="w-3.5 h-3.5" />
                        <span>Chốt kỳ</span>
                      </button>
                    ) : (
                      <button
                        type="button"
                        onClick={(e) => {
                          e.stopPropagation();
                          setUnlockTarget(period);
                          setUnlockReason('');
                          setUnlockError(null);
                        }}
                        className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-lg border border-amber-300 bg-amber-50 hover:bg-amber-100 text-amber-900 text-xs font-semibold"
                      >
                        <Unlock className="w-3.5 h-3.5" />
                        <span>Mở khóa</span>
                      </button>
                    )}
                  </div>
                </div>

                {period.unlockLogs && period.unlockLogs.length > 0 && (
                  <div className="bg-[#F8FAFC] border border-[#E5E7EB] rounded-lg p-3 space-y-1.5">
                    <p className="text-[11px] font-bold text-[#4B5563] uppercase tracking-wider">
                      Nhật ký mở khóa ({period.unlockLogs.length})
                    </p>
                    {period.unlockLogs.map((log) => (
                      <div key={log.id} className="text-[11px] text-[#374151] flex flex-wrap gap-1.5">
                        <span className="font-semibold">{log.unlockedByName}</span>
                        <span className="text-[#9CA3AF]">•</span>
                        <span>Lý do: {log.reason}</span>
                      </div>
                    ))}
                  </div>
                )}
              </div>
            );
          })}
        </div>
      )}

      {/* Modal Mở khóa kỳ (bắt buộc lý do - TASK-83) */}
      {unlockTarget && (
        <div className="fixed inset-0 !m-0 z-50 flex items-center justify-center bg-slate-900/40 backdrop-blur-sm p-4">
          <form
            onSubmit={(e) => void handleUnlockPeriod(e)}
            className="bg-white rounded-xl max-w-md w-full p-6 shadow-2xl border border-[#E5E7EB] space-y-4"
          >
            <div className="flex items-center justify-between">
              <h3 className="text-sm font-bold text-[#111827]">
                Mở khóa kỳ {unlockTarget.name}
              </h3>
              <button
                type="button"
                onClick={() => setUnlockTarget(null)}
                className="p-1 text-[#9CA3AF] hover:text-[#111827]"
              >
                <X className="w-4 h-4" />
              </button>
            </div>

            {unlockError && (
              <div className="p-3 rounded-lg bg-rose-50 border border-rose-200 text-xs text-rose-700">
                {unlockError}
              </div>
            )}

            <div className="text-xs">
              <label className="block font-semibold text-[#4B5563] mb-1">
                Lý do mở khóa <span className="text-[#DC2626]">*</span>
              </label>
              <textarea
                rows={3}
                required
                value={unlockReason}
                onChange={(e) => setUnlockReason(e.target.value)}
                placeholder="Nhập lý do mở khóa kỳ đã chốt (bắt buộc ghi nhật ký)..."
                className="w-full p-3 border border-[#E5E7EB] rounded-lg focus:outline-none focus:border-[#2563EB]"
              />
            </div>

            <div className="flex items-center justify-end gap-2 pt-2 border-t border-[#E5E7EB]">
              <button
                type="button"
                onClick={() => setUnlockTarget(null)}
                className="px-3.5 py-2 text-xs font-semibold text-[#4B5563] hover:bg-[#F3F4F6] rounded-lg"
              >
                Đóng
              </button>
              <button
                type="submit"
                disabled={!unlockReason.trim() || isSubmitting}
                className="inline-flex items-center gap-1.5 px-4 py-2 text-xs font-semibold text-white bg-amber-600 hover:bg-amber-700 disabled:opacity-50 rounded-lg"
              >
                <Unlock className="w-3.5 h-3.5" />
                <span>Xác nhận mở khóa</span>
              </button>
            </div>
          </form>
        </div>
      )}
    </div>
  );
};
