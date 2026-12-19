import React, { useCallback, useEffect, useRef, useState } from 'react';
import {
  AlertTriangle,
  Calendar,
  CheckCircle2,
  Download,
  FileSpreadsheet,
  Loader2,
  Lock,
  Plus,
  Unlock,
  Upload,
  X,
} from 'lucide-react';
import { productionService } from '../services/productionService';
import { ApiError } from '../services/api';
import type { BillingPeriodDto, BillingPeriodOverlapResult } from '../types/production';

interface ContractPeriodsTabProps {
  contractId: string;
  contractCode: string;
  contractStatus: string;
  contractEffectiveFrom?: string;
  contractEffectiveTo?: string;
  onNotify?: (title: string, desc: string) => void;
}

export const ContractPeriodsTab: React.FC<ContractPeriodsTabProps> = ({
  contractId,
  contractCode,
  contractStatus,
  contractEffectiveFrom = '',
  contractEffectiveTo = '',
  onNotify,
}) => {
  const [periods, setPeriods] = useState<BillingPeriodDto[]>([]);
  const [isLoading, setIsLoading] = useState(false);
  const [errorBanner, setErrorBanner] = useState<string | null>(null);

  // Create period modal
  const [showCreateModal, setShowCreateModal] = useState(false);
  const [name, setName] = useState('');
  const [periodCode, setPeriodCode] = useState('');
  const [fromDate, setFromDate] = useState(contractEffectiveFrom);
  const [toDate, setToDate] = useState(contractEffectiveTo);
  const [overlapWarning, setOverlapWarning] = useState<BillingPeriodOverlapResult | null>(null);
  const [createError, setCreateError] = useState<string | null>(null);
  const [isSubmitting, setIsSubmitting] = useState(false);

  // Unlock period modal (TASK-83)
  const [unlockTarget, setUnlockTarget] = useState<BillingPeriodDto | null>(null);
  const [unlockReason, setUnlockReason] = useState('');
  const [unlockError, setUnlockError] = useState<string | null>(null);

  // CSV bulk import state (TASK-79)
  const csvInputRef = useRef<HTMLInputElement | null>(null);
  const [isImportingCsv, setIsImportingCsv] = useState(false);
  const [csvSuccessMsg, setCsvSuccessMsg] = useState<string | null>(null);
  const [csvErrorSummary, setCsvErrorSummary] = useState<string | null>(null);
  const [csvRowErrors, setCsvRowErrors] = useState<string[]>([]);

  const isContractApproved = contractStatus === 'Approved' || contractStatus === 'Active';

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

  useEffect(() => {
    if (!showCreateModal || !fromDate || !toDate || fromDate > toDate) {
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
  }, [showCreateModal, contractId, fromDate, toDate]);

  const handleOpenCreate = () => {
    setName('');
    setPeriodCode('');
    setFromDate(contractEffectiveFrom);
    setToDate(contractEffectiveTo);
    setOverlapWarning(null);
    setCreateError(null);
    setShowCreateModal(true);
  };

  const handleCreatePeriod = async (e: React.FormEvent) => {
    e.preventDefault();
    setCreateError(null);
    setIsSubmitting(true);
    try {
      const created = await productionService.createPeriod({
        contractId,
        periodCode: periodCode.trim() || undefined,
        name,
        fromDate,
        toDate,
      });
      setShowCreateModal(false);
      onNotify?.('Tạo kỳ thành công', `Đã tạo kỳ ${created.name} (${created.fromDate} - ${created.toDate}).`);
      await loadPeriods();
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
    } catch (err) {
      const msg = err instanceof ApiError || err instanceof Error ? err.message : 'Không thể mở khóa kỳ.';
      setUnlockError(msg);
    } finally {
      setIsSubmitting(false);
    }
  };

  const handleDownloadCsvTemplate = async () => {
    setCsvErrorSummary(null);
    setCsvRowErrors([]);
    try {
      const blob = await productionService.downloadCsvTemplate();
      const url = URL.createObjectURL(blob);
      const a = document.createElement('a');
      a.href = url;
      a.download = 'production-import-template.csv';
      document.body.appendChild(a);
      a.click();
      a.remove();
      URL.revokeObjectURL(url);
    } catch (err) {
      setCsvErrorSummary(err instanceof Error ? err.message : 'Không thể tải file CSV mẫu.');
    }
  };

  const handleImportCsvFile = async (e: React.ChangeEvent<HTMLInputElement>) => {
    const file = e.target.files?.[0];
    e.target.value = '';
    if (!file) return;

    setIsImportingCsv(true);
    setCsvSuccessMsg(null);
    setCsvErrorSummary(null);
    setCsvRowErrors([]);

    try {
      const res = await productionService.importCsv(file);
      const msg = `Đã nhập thành công ${res.importedCount}/${res.totalRows} dòng sản lượng từ file "${file.name}".`;
      setCsvSuccessMsg(msg);
      onNotify?.('Nhập CSV sản lượng thành công', msg);
    } catch (err) {
      if (err instanceof ApiError) {
        setCsvErrorSummary(err.message);
        if (err.errors) {
          const lines = Object.values(err.errors).flat();
          setCsvRowErrors(lines);
        }
      } else {
        setCsvErrorSummary(err instanceof Error ? err.message : 'Không thể nhập file CSV sản lượng.');
      }
    } finally {
      setIsImportingCsv(false);
    }
  };

  return (
    <div className="space-y-5">
      <div className="flex flex-col sm:flex-row sm:items-center sm:justify-between gap-3">
        <div>
          <h3 className="text-sm font-bold text-[#111827]">
            Kỳ sản lượng &amp; Chốt kỳ thanh toán — {contractCode}
          </h3>
          <p className="text-xs text-[#4B5563] mt-0.5">
            Phòng Khai thác tạo kỳ không chồng chéo, chốt kỳ trước khi Kế toán lập bảng thanh toán (TASK-83).
          </p>
        </div>

        <button
          type="button"
          disabled={!isContractApproved}
          onClick={handleOpenCreate}
          className="inline-flex items-center gap-1.5 h-9 px-3.5 rounded-lg bg-[#2563EB] hover:bg-blue-700 disabled:bg-slate-300 disabled:cursor-not-allowed text-white text-xs font-semibold shadow-sm"
        >
          <Plus className="w-3.5 h-3.5" />
          <span>Tạo kỳ</span>
        </button>
      </div>

      {/* TASK-79: Nhập sản lượng hàng loạt từ file CSV */}
      <div className="rounded-xl border border-[#E5E7EB] bg-[#F8FAFC] p-4 space-y-3">
        <div className="flex flex-col sm:flex-row sm:items-center sm:justify-between gap-3">
          <div className="flex items-start gap-2.5">
            <FileSpreadsheet className="w-4 h-4 text-[#1E3A8A] mt-0.5 shrink-0" />
            <div>
              <h4 className="text-xs font-bold text-[#111827]">
                Nhập sản lượng hàng loạt từ file CSV (TASK-79)
              </h4>
              <p className="text-[11px] text-[#4B5563] mt-0.5">
                Kiểm tra toàn bộ từng dòng kèm số dòng, chặn ngày thuộc kỳ đã chốt; nếu có lỗi sẽ không nhập dòng nào.
              </p>
            </div>
          </div>

          <div className="flex items-center gap-2 shrink-0">
            <button
              type="button"
              onClick={handleDownloadCsvTemplate}
              className="inline-flex items-center gap-1.5 h-8 px-3 rounded-lg border border-[#CBD5E1] bg-white hover:bg-[#EFF6FF] text-xs font-semibold text-[#1E3A8A] transition-colors"
            >
              <Download className="w-3.5 h-3.5" />
              <span>Tải CSV mẫu</span>
            </button>

            <input
              ref={csvInputRef}
              type="file"
              accept=".csv,text/csv"
              className="hidden"
              onChange={handleImportCsvFile}
            />
            <button
              type="button"
              disabled={isImportingCsv}
              onClick={() => csvInputRef.current?.click()}
              className="inline-flex items-center gap-1.5 h-8 px-3 rounded-lg bg-[#0F766E] hover:bg-[#115E59] disabled:opacity-50 text-white text-xs font-semibold shadow-sm transition-colors"
            >
              {isImportingCsv ? (
                <Loader2 className="w-3.5 h-3.5 animate-spin" />
              ) : (
                <Upload className="w-3.5 h-3.5" />
              )}
              <span>{isImportingCsv ? 'Đang nhập...' : 'Nhập file CSV'}</span>
            </button>
          </div>
        </div>

        {csvSuccessMsg && (
          <div className="flex items-center justify-between gap-2 p-2.5 rounded-lg bg-emerald-50 border border-emerald-200 text-xs text-emerald-800">
            <div className="flex items-center gap-1.5">
              <CheckCircle2 className="w-3.5 h-3.5 shrink-0" />
              <span>{csvSuccessMsg}</span>
            </div>
            <button type="button" onClick={() => setCsvSuccessMsg(null)} className="p-0.5">
              <X className="w-3.5 h-3.5" />
            </button>
          </div>
        )}

        {csvErrorSummary && (
          <div className="p-3 rounded-lg bg-rose-50 border border-rose-200 text-xs text-rose-800 space-y-1.5">
            <div className="flex items-start justify-between gap-2">
              <div className="flex items-start gap-1.5 font-semibold">
                <AlertTriangle className="w-3.5 h-3.5 mt-0.5 shrink-0" />
                <span>{csvErrorSummary}</span>
              </div>
              <button
                type="button"
                onClick={() => {
                  setCsvErrorSummary(null);
                  setCsvRowErrors([]);
                }}
                className="p-0.5"
              >
                <X className="w-3.5 h-3.5" />
              </button>
            </div>
            {csvRowErrors.length > 0 && (
              <ul className="list-disc pl-5 space-y-0.5 text-[11px] max-h-40 overflow-y-auto">
                {csvRowErrors.map((lineErr, idx) => (
                  <li key={`${idx}-${lineErr}`}>{lineErr}</li>
                ))}
              </ul>
            )}
          </div>
        )}
      </div>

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
        <div className="py-10 text-center border border-dashed border-[#E5E7EB] rounded-xl bg-[#F8FAFC]">
          <Calendar className="w-8 h-8 text-[#9CA3AF] mx-auto mb-2" />
          <p className="text-xs font-semibold text-[#111827]">Chưa có kỳ thanh toán nào</p>
          <p className="text-[11px] text-[#6B7280] mt-1">
            Nhấn &ldquo;Tạo kỳ&rdquo; để khai báo kỳ đối soát sản lượng.
          </p>
        </div>
      ) : (
        <div className="space-y-3">
          {periods.map((period) => {
            const isClosed = period.statusName === 'Closed' || period.isLocked;
            return (
              <div
                key={period.id}
                className="border border-[#E5E7EB] rounded-xl bg-white p-4 space-y-3 shadow-sm"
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
                        onClick={() => void handleClosePeriod(period)}
                        className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-lg bg-[#1E3A8A] hover:bg-blue-900 text-white text-xs font-semibold"
                      >
                        <Lock className="w-3.5 h-3.5" />
                        <span>Chốt kỳ</span>
                      </button>
                    ) : (
                      <button
                        type="button"
                        onClick={() => {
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

      {/* Modal Tạo kỳ */}
      {showCreateModal && (
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-slate-900/40 backdrop-blur-sm p-4">
          <form
            onSubmit={(e) => void handleCreatePeriod(e)}
            className="bg-white rounded-xl max-w-md w-full p-6 shadow-2xl border border-[#E5E7EB] space-y-4"
          >
            <div className="flex items-center justify-between">
              <h3 className="text-sm font-bold text-[#111827]">Tạo kỳ thanh toán mới</h3>
              <button
                type="button"
                onClick={() => setShowCreateModal(false)}
                className="p-1 text-[#9CA3AF] hover:text-[#111827]"
              >
                <X className="w-4 h-4" />
              </button>
            </div>

            {createError && (
              <div className="p-3 rounded-lg bg-rose-50 border border-rose-200 text-xs text-rose-700">
                {createError}
              </div>
            )}

            {overlapWarning?.hasOverlap && (
              <div className="p-3 rounded-lg bg-amber-50 border border-amber-300 text-xs text-amber-900 flex items-start gap-2">
                <AlertTriangle className="w-4 h-4 text-amber-600 shrink-0 mt-0.5" />
                <div>
                  <p className="font-semibold">Cảnh báo kỳ bị chồng thời gian</p>
                  <p className="mt-0.5">{overlapWarning.message}</p>
                </div>
              </div>
            )}

            <div className="space-y-3 text-xs">
              <div>
                <label className="block font-semibold text-[#4B5563] mb-1">Tên kỳ *</label>
                <input
                  type="text"
                  required
                  placeholder="Ví dụ: Kỳ tháng 12/2026"
                  value={name}
                  onChange={(e) => setName(e.target.value)}
                  className="w-full h-9 px-3 rounded-lg border border-[#E5E7EB]"
                />
              </div>

              <div>
                <label className="block font-semibold text-[#4B5563] mb-1">Mã kỳ (tùy chọn)</label>
                <input
                  type="text"
                  placeholder="Ví dụ: 2026-12 (tự sinh nếu bỏ trống)"
                  value={periodCode}
                  onChange={(e) => setPeriodCode(e.target.value)}
                  className="w-full h-9 px-3 rounded-lg border border-[#E5E7EB]"
                />
              </div>

              <div className="grid grid-cols-2 gap-3">
                <div>
                  <label className="block font-semibold text-[#4B5563] mb-1">Từ ngày *</label>
                  <input
                    type="date"
                    required
                    value={fromDate}
                    onChange={(e) => setFromDate(e.target.value)}
                    className="w-full h-9 px-3 rounded-lg border border-[#E5E7EB]"
                  />
                </div>
                <div>
                  <label className="block font-semibold text-[#4B5563] mb-1">Đến ngày *</label>
                  <input
                    type="date"
                    required
                    value={toDate}
                    onChange={(e) => setToDate(e.target.value)}
                    className="w-full h-9 px-3 rounded-lg border border-[#E5E7EB]"
                  />
                </div>
              </div>
            </div>

            <div className="flex items-center justify-end gap-2 pt-2 border-t border-[#E5E7EB]">
              <button
                type="button"
                onClick={() => setShowCreateModal(false)}
                className="px-3.5 py-2 text-xs font-semibold text-[#4B5563] hover:bg-[#F3F4F6] rounded-lg"
              >
                Đóng
              </button>
              <button
                type="submit"
                disabled={isSubmitting}
                className="inline-flex items-center gap-1.5 px-4 py-2 text-xs font-semibold text-white bg-[#2563EB] hover:bg-blue-700 disabled:opacity-50 rounded-lg"
              >
                <CheckCircle2 className="w-3.5 h-3.5" />
                <span>{isSubmitting ? 'Đang tạo...' : 'Tạo kỳ'}</span>
              </button>
            </div>
          </form>
        </div>
      )}

      {/* Modal Mở khóa kỳ (bắt buộc lý do - TASK-83) */}
      {unlockTarget && (
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-slate-900/40 backdrop-blur-sm p-4">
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
