import React, { useCallback, useEffect, useState } from 'react';
import {
  Ban,
  CheckCircle2,
  ClipboardCheck,
  Clock,
  FileDiff,
  Link2,
  Lock,
  Plus,
  Send,
  ShieldCheck,
  X,
} from 'lucide-react';
import { paymentService } from '../services/paymentService';
import { productionService } from '../services/productionService';
import { ApiError } from '../services/api';
import type { BillingPeriodDto } from '../types/production';
import type { CreatePaymentLineRequest, PaymentStatementDto } from '../types/payment';
import type { WorkflowTimelineDto } from '../types/workflow';
import { StatusBadge } from './StatusBadge';
import { WorkflowApprovalStepper } from './WorkflowApprovalStepper';
import { PaymentESignPanel } from './PaymentESignPanel';
import { useAuth } from '../auth/AuthContext';

interface ContractPaymentsTabProps {
  contractId: string;
  contractCode: string;
  paymentOwnerUserId?: string | null;
  paymentOwnerName?: string | null;
  onNotify?: (title: string, desc: string) => void;
}

const CANCELLABLE_STATUSES = new Set(['Draft', 'Calculated', 'Reconciled']);
const LOCKED_AFTER_SUBMIT_STATUSES = new Set([
  'Submitted',
  'Approved',
  'Signing',
  'Signed',
  'Issued',
]);

export const ContractPaymentsTab: React.FC<ContractPaymentsTabProps> = ({
  contractId,
  contractCode,
  paymentOwnerUserId,
  paymentOwnerName,
  onNotify,
}) => {
  const { user } = useAuth();
  const [statements, setStatements] = useState<PaymentStatementDto[]>([]);
  const [periods, setPeriods] = useState<BillingPeriodDto[]>([]);
  const [selectedStatement, setSelectedStatement] = useState<PaymentStatementDto | null>(null);
  const [timeline, setTimeline] = useState<WorkflowTimelineDto | null>(null);
  const [isLoading, setIsLoading] = useState(false);
  const [errorBanner, setErrorBanner] = useState<string | null>(null);

  // Create modal
  const [showCreateModal, setShowCreateModal] = useState(false);
  const [selectedPeriodId, setSelectedPeriodId] = useState('');
  const [createError, setCreateError] = useState<string | null>(null);
  const [preview, setPreview] = useState<Awaited<ReturnType<typeof paymentService.preview>> | null>(null);
  const [isPreviewing, setIsPreviewing] = useState(false);

  // Reconcile modal (TASK-93)
  const [reconcileTarget, setReconcileTarget] = useState<PaymentStatementDto | null>(null);
  const [confirmationNote, setConfirmationNote] = useState('');
  const [reconcileError, setReconcileError] = useState<string | null>(null);

  // Cancel modal (TASK-92)
  const [cancelTarget, setCancelTarget] = useState<PaymentStatementDto | null>(null);
  const [cancelReason, setCancelReason] = useState('');
  const [cancelError, setCancelError] = useState<string | null>(null);

  // Adjustment modal (TASK-109 - PAY-05)
  const [adjustTarget, setAdjustTarget] = useState<PaymentStatementDto | null>(null);
  const [adjustReason, setAdjustReason] = useState('');
  const [adjustLines, setAdjustLines] = useState<CreatePaymentLineRequest[]>([]);
  const [adjustError, setAdjustError] = useState<string | null>(null);

  const [isBusy, setIsBusy] = useState(false);

  const loadTimeline = useCallback(async (statement: PaymentStatementDto | null) => {
    if (!statement || (!statement.workflowInstanceId && !LOCKED_AFTER_SUBMIT_STATUSES.has(statement.statusName))) {
      setTimeline(null);
      return;
    }
    const wf = await paymentService.getWorkflowTimeline(statement.id);
    setTimeline(wf);
  }, []);

  const loadAll = useCallback(async () => {
    setIsLoading(true);
    setErrorBanner(null);
    try {
      const [stmtList, periodList] = await Promise.all([
        paymentService.getByContract(contractId),
        productionService.getPeriodsByContract(contractId),
      ]);
      setStatements(stmtList);
      setPeriods(periodList);
      const nextSelected = selectedStatement
        ? stmtList.find((s) => s.id === selectedStatement.id) ?? stmtList[0] ?? null
        : stmtList[0] ?? null;
      setSelectedStatement(nextSelected);
      await loadTimeline(nextSelected);
    } catch (err) {
      setErrorBanner(err instanceof Error ? err.message : 'Không thể tải danh sách bảng thanh toán.');
    } finally {
      setIsLoading(false);
    }
  }, [contractId, loadTimeline, selectedStatement]);

  useEffect(() => {
    void loadAll();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [contractId]);

  const handleSelectStatement = async (stmt: PaymentStatementDto) => {
    setSelectedStatement(stmt);
    await loadTimeline(stmt);
  };

  const closedPeriods = periods.filter((p) => p.statusName === 'Closed' || p.isLocked);
  const activeStatementForSelectedPeriod = statements.find(
    (statement) => statement.periodId === selectedPeriodId && statement.statusName !== 'Cancelled',
  );
  const isPaymentOwner = Boolean(paymentOwnerUserId && user?.id === paymentOwnerUserId);
  const accountantLabel = !paymentOwnerUserId
    ? 'Chưa phân công'
    : isPaymentOwner
      ? `${user?.fullName ?? paymentOwnerName ?? 'Bạn'} (bạn)`
      : paymentOwnerName?.trim() || 'Đã phân công';

  const handlePreview = async () => {
    if (!selectedPeriodId || !isPaymentOwner) return;
    setCreateError(null);
    setPreview(null);
    setIsPreviewing(true);
    try {
      const result = await paymentService.preview({ contractId, periodId: selectedPeriodId });
      setPreview(result);
    } catch (err) {
      const message = err instanceof Error ? err.message : 'Không thể tính xem trước bảng thanh toán.';
      if (err instanceof ApiError && err.status === 403) {
        setCreateError(`Bạn không phải Kế toán phụ trách hợp đồng. ${message}`);
      } else if (err instanceof ApiError && err.status === 409) {
        setCreateError(message);
      } else {
        setCreateError(message);
      }
    } finally {
      setIsPreviewing(false);
    }
  };

  const handleCreateStatement = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!selectedPeriodId || !preview || !isPaymentOwner || activeStatementForSelectedPeriod) return;
    setCreateError(null);
    setIsBusy(true);
    try {
      const created = await paymentService.create({
        contractId,
        periodId: selectedPeriodId,
      });
      setShowCreateModal(false);
      onNotify?.('Tạo bảng thanh toán thành công', `Đã khởi tạo ${created.statementNumber}.`);
      setSelectedStatement(created);
      await loadAll();
    } catch (err) {
      const msg = err instanceof ApiError || err instanceof Error ? err.message : 'Không thể tạo bảng thanh toán.';
      setCreateError(msg);
      if (err instanceof ApiError && err.status === 409) {
        await loadAll();
      }
    } finally {
      setIsBusy(false);
    }
  };

  const handleReconcile = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!reconcileTarget) return;
    setReconcileError(null);
    setIsBusy(true);
    try {
      const updated = await paymentService.reconcile(reconcileTarget.id, confirmationNote);
      setReconcileTarget(null);
      setConfirmationNote('');
      onNotify?.(
        'Đối soát khách hàng thành công',
        `Bảng ${updated.statementNumber} đã chuyển sang trạng thái Đã đối soát (Reconciled).`,
      );
      setSelectedStatement(updated);
      await loadAll();
    } catch (err) {
      const msg = err instanceof ApiError || err instanceof Error ? err.message : 'Đối soát thất bại.';
      setReconcileError(msg);
    } finally {
      setIsBusy(false);
    }
  };

  const handleSubmitApproval = async (stmt: PaymentStatementDto) => {
    setErrorBanner(null);
    setIsBusy(true);
    try {
      const updated = await paymentService.submit(stmt.id, 'Gửi duyệt bảng thanh toán');
      onNotify?.(
        'Gửi duyệt thành công',
        `Bảng ${updated.statementNumber} đã được gửi lên Quản lý Kế toán → Ban Giám đốc.`,
      );
      setSelectedStatement(updated);
      await loadAll();
    } catch (err) {
      setErrorBanner(err instanceof Error ? err.message : 'Không thể gửi duyệt bảng thanh toán.');
    } finally {
      setIsBusy(false);
    }
  };

  const handleCancelStatement = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!cancelTarget) return;
    setCancelError(null);
    setIsBusy(true);
    try {
      const updated = await paymentService.cancel(cancelTarget.id, cancelReason);
      setCancelTarget(null);
      setCancelReason('');
      onNotify?.(
        'Đã hủy bảng thanh toán',
        `Bảng ${updated.statementNumber} đã được hủy. Có thể lập bảng thanh toán mới cho kỳ ${updated.periodName}.`,
      );
      setSelectedStatement(updated);
      await loadAll();
    } catch (err) {
      const msg = err instanceof ApiError || err instanceof Error ? err.message : 'Không thể hủy bảng thanh toán.';
      setCancelError(msg);
    } finally {
      setIsBusy(false);
    }
  };

  const handleOpenAdjustmentModal = (stmt: PaymentStatementDto) => {
    setAdjustTarget(stmt);
    setAdjustReason('');
    setAdjustLines(
      stmt.lines.map((l) => ({
        serviceCode: l.serviceCode,
        serviceName: l.serviceName,
        unit: l.unit,
        unitPrice: l.unitPrice,
        quantity: l.quantity,
      })),
    );
    setAdjustError(null);
  };

  const handleCreateAdjustment = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!adjustTarget) return;
    setAdjustError(null);
    setIsBusy(true);
    try {
      const created = await paymentService.createAdjustment(adjustTarget.id, {
        reason: adjustReason,
        lines: adjustLines,
      });
      setAdjustTarget(null);
      setAdjustReason('');
      onNotify?.(
        'Tạo hồ sơ điều chỉnh thành công',
        `Đã tạo ${created.statementNumber} điều chỉnh cho bảng gốc ${adjustTarget.statementNumber}.`,
      );
      setSelectedStatement(created);
      await loadAll();
    } catch (err) {
      const msg = err instanceof ApiError || err instanceof Error ? err.message : 'Không thể tạo hồ sơ điều chỉnh.';
      setAdjustError(msg);
    } finally {
      setIsBusy(false);
    }
  };

  const formatMoney = (val: number) => `${new Intl.NumberFormat('vi-VN').format(val)} đ`;

  const isLocked = selectedStatement ? LOCKED_AFTER_SUBMIT_STATUSES.has(selectedStatement.statusName) : false;
  const canCancel = selectedStatement ? CANCELLABLE_STATUSES.has(selectedStatement.statusName) : false;
  const canReconcile =
    selectedStatement !== null &&
    !selectedStatement.isAdjustment &&
    (selectedStatement.statusName === 'Calculated' || selectedStatement.statusName === 'Draft');
  const canSubmit =
    selectedStatement !== null &&
    (selectedStatement.statusName === 'Reconciled' ||
      (Boolean(selectedStatement.isAdjustment) &&
        (selectedStatement.statusName === 'Calculated' ||
          selectedStatement.statusName === 'Draft' ||
          selectedStatement.statusName === 'RevisionRequested')));
  const canCreateAdjustment =
    selectedStatement !== null &&
    (selectedStatement.statusName === 'Approved' ||
      selectedStatement.statusName === 'Signed' ||
      selectedStatement.statusName === 'Issued');

  return (
    <div className="space-y-5">
      <div className="flex flex-col sm:flex-row sm:items-center sm:justify-between gap-3">
        <div>
          <h3 className="text-sm font-bold text-[#111827]">
            Thanh toán &amp; Đối soát
          </h3>
        </div>

        <button
          type="button"
          disabled={!isPaymentOwner}
          onClick={() => {
            if (showCreateModal) {
              setShowCreateModal(false);
              return;
            }
            setSelectedPeriodId(closedPeriods[0]?.id ?? '');
            setCreateError(null);
            setPreview(null);
            setShowCreateModal(true);
          }}
          title={!isPaymentOwner ? `Chỉ Kế toán phụ trách (${accountantLabel}) mới được tạo bảng thanh toán.` : undefined}
          className="inline-flex items-center gap-1.5 h-9 px-3.5 rounded-lg bg-[#2563EB] hover:bg-blue-700 disabled:cursor-not-allowed disabled:bg-slate-300 text-white text-xs font-semibold shadow-sm"
        >
          <Plus className="w-3.5 h-3.5" />
          <span>Tạo bảng thanh toán</span>
        </button>
      </div>

      {/* Inline Create Payment Statement Form */}
      {showCreateModal && (
        <form
          onSubmit={(e) => void handleCreateStatement(e)}
          className="rounded-xl border border-blue-200 bg-blue-50/40 p-4 space-y-3"
        >
          <div className="flex items-center justify-between gap-2">
            <h4 className="text-xs font-bold text-slate-900">Tạo bảng thanh toán theo kỳ</h4>
            <button
              type="button"
              onClick={() => setShowCreateModal(false)}
              className="p-1 text-slate-400 hover:text-slate-700"
              title="Đóng"
            >
              <X className="w-4 h-4" />
            </button>
          </div>

          {createError && (
            <div role="alert" className="p-2.5 rounded-lg bg-rose-50 border border-rose-200 text-xs text-rose-700">
              {createError}
            </div>
          )}

          <div className="flex flex-col sm:flex-row sm:items-end gap-3 text-xs">
            <div className="flex-1 min-w-0">
              <label className="block font-semibold text-slate-700 mb-1">Chọn kỳ đã chốt *</label>
              {closedPeriods.length === 0 ? (
                <p className="text-amber-800 bg-amber-50 p-2 rounded-lg border border-amber-200">
                  Chưa có kỳ nào ở trạng thái Đã chốt (Closed).
                </p>
              ) : (
                <select
                  required
                  value={selectedPeriodId}
                  onChange={(e) => {
                    setSelectedPeriodId(e.target.value);
                    setPreview(null);
                    setCreateError(null);
                  }}
                  className="w-full h-9 px-3 rounded-lg border border-slate-200 bg-white focus:border-blue-500 focus:outline-none"
                >
                  {closedPeriods.map((p) => (
                    <option key={p.id} value={p.id}>
                      {p.periodCode} — {p.name} ({p.fromDate} → {p.toDate})
                      {statements.some((statement) => statement.periodId === p.id && statement.statusName !== 'Cancelled') ? ' · Đã có bảng' : ''}
                    </option>
                  ))}
                </select>
              )}
            </div>

            {selectedPeriodId && !activeStatementForSelectedPeriod && (
              <button
                type="button"
                disabled={isPreviewing || isBusy}
                onClick={() => void handlePreview()}
                className="inline-flex h-9 shrink-0 items-center justify-center gap-1.5 rounded-lg border border-blue-200 bg-white px-3.5 text-xs font-semibold text-blue-700 hover:bg-blue-50 disabled:opacity-50"
              >
                <CheckCircle2 className="w-3.5 h-3.5" />
                {isPreviewing ? 'Đang tính…' : 'Xem trước kết quả tính'}
              </button>
            )}
          </div>

          {activeStatementForSelectedPeriod && (
            <div className="rounded-lg border border-amber-200 bg-amber-50 p-3 text-xs text-amber-900">
              Kỳ này đã có bảng thanh toán đang hoạt động ({activeStatementForSelectedPeriod.statementNumber}).
              <button
                type="button"
                onClick={() => {
                  setSelectedStatement(activeStatementForSelectedPeriod);
                  setShowCreateModal(false);
                }}
                className="ml-1 font-bold underline"
              >
                Xem bảng thanh toán
              </button>
            </div>
          )}

          {preview && (
            <div className="space-y-2 rounded-lg border border-blue-200 bg-white p-3">
              <h5 className="text-xs font-bold text-blue-900">Xem trước — {preview.periodName}</h5>
              <div className="overflow-x-auto rounded border border-slate-200 bg-white">
                <table className="w-full min-w-[440px] text-left text-xs">
                  <thead className="bg-slate-50 text-[11px] font-semibold text-slate-600">
                    <tr>
                      <th className="px-3 py-2">Dịch vụ</th>
                      <th className="px-3 py-2 text-right">Đơn giá</th>
                      <th className="px-3 py-2 text-right">Sản lượng</th>
                      <th className="px-3 py-2 text-right">Thành tiền</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-slate-100">
                    {preview.lines.map((line) => (
                      <tr key={line.id}>
                        <td className="px-3 py-2">{line.serviceName} ({line.unit})</td>
                        <td className="px-3 py-2 text-right tabular-nums">{formatMoney(line.unitPrice)}</td>
                        <td className="px-3 py-2 text-right tabular-nums">{line.quantity}</td>
                        <td className="px-3 py-2 text-right font-semibold tabular-nums">{formatMoney(line.amount)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
              <div className="space-y-1 text-xs pt-1">
                <p className="flex justify-between">Tiền hàng <strong className="tabular-nums">{formatMoney(preview.totalAmount)}</strong></p>
                <p className="flex justify-between">VAT 10% <strong className="tabular-nums">{formatMoney(preview.vatAmount)}</strong></p>
                <p className="flex justify-between border-t border-slate-200 pt-1.5 font-bold text-blue-900">Tổng thanh toán <strong className="tabular-nums">{formatMoney(preview.grandTotal)}</strong></p>
              </div>
            </div>
          )}

          <div className="flex items-center justify-end gap-2 pt-2 border-t border-blue-200/70">
            <button
              type="button"
              onClick={() => setShowCreateModal(false)}
              className="px-3.5 py-2 text-xs font-semibold text-slate-600 hover:bg-white rounded-lg"
            >
              Đóng
            </button>
            <button
              type="submit"
              disabled={!selectedPeriodId || !preview || !!activeStatementForSelectedPeriod || isBusy || !isPaymentOwner}
              className="inline-flex items-center gap-1.5 px-4 py-2 text-xs font-semibold text-white bg-[#2563EB] hover:bg-blue-700 disabled:opacity-50 rounded-lg"
            >
              <CheckCircle2 className="w-3.5 h-3.5" />
              <span>Tạo bảng</span>
            </button>
          </div>
        </form>
      )}

      <div className="rounded-lg border border-slate-200 bg-slate-50 px-3 py-2 text-xs text-slate-700">
        Kế toán phụ trách: <strong>{accountantLabel}</strong>
        {!isPaymentOwner && <span className="ml-1 text-slate-500">— chỉ người được phân công mới có thể lập bảng.</span>}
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
        <div className="py-10 text-center text-xs text-[#6B7280]">Đang tải bảng thanh toán...</div>
      ) : statements.length === 0 ? (
        <div className="py-10 text-center border border-dashed border-[#E5E7EB] rounded-xl bg-[#F8FAFC]">
          <p className="text-xs font-semibold text-[#111827]">Chưa có bảng thanh toán nào</p>
          <p className="text-[11px] text-[#6B7280] mt-1">
            Chốt kỳ thanh toán ở tab Kỳ thanh toán trước khi lập bảng thanh toán.
          </p>
        </div>
      ) : (
        <div className="grid grid-cols-1 lg:grid-cols-12 gap-5">
          {/* Left: Statements List */}
          <div className="lg:col-span-5 space-y-2.5">
            {statements.map((stmt) => {
              const isSelected = selectedStatement?.id === stmt.id;
              return (
                <button
                  key={stmt.id}
                  type="button"
                  onClick={() => void handleSelectStatement(stmt)}
                  className={`w-full text-left p-3.5 rounded-xl border transition-all ${
                    isSelected
                      ? 'border-[#2563EB] bg-[#EFF6FF]/60 shadow-sm'
                      : 'border-[#E5E7EB] bg-white hover:bg-[#F8FAFC]'
                  }`}
                >
                  <div className="flex items-center justify-between gap-2">
                    <div className="flex items-center gap-1.5 min-w-0">
                      <span className="font-mono text-xs font-bold text-[#1E3A8A] truncate">
                        {stmt.statementNumber}
                      </span>
                      {stmt.isAdjustment && (
                        <span className="px-1.5 py-0.5 rounded bg-purple-50 border border-purple-200 text-[10px] font-bold text-purple-800 shrink-0">
                          Hồ sơ điều chỉnh
                        </span>
                      )}
                    </div>
                    <StatusBadge status={stmt.statusName} />
                  </div>
                  <p className="text-[11px] text-[#4B5563] mt-1">
                    Kỳ: <strong>{stmt.periodName || stmt.periodCode}</strong>
                  </p>
                  <p className="text-[11px] text-[#6B7280] mt-1">Kế toán phụ trách: {accountantLabel}</p>
                  <p className="text-xs font-bold text-[#111827] mt-1.5">
                    Tổng cộng: {formatMoney(stmt.grandTotal)}
                  </p>
                </button>
              );
            })}
          </div>

          {/* Right: Selected Statement Detail + Reconcile / Submit / Cancel / Workflow Stepper */}
          {selectedStatement && (
            <div className="lg:col-span-7 border border-[#E5E7EB] rounded-xl bg-white p-5 space-y-4 shadow-sm">
              <div className="flex flex-wrap items-start justify-between gap-3 border-b border-[#E5E7EB] pb-4">
                <div>
                  <div className="flex items-center gap-2 flex-wrap">
                    <h4 className="font-mono text-sm font-bold text-[#1E3A8A]">
                      {selectedStatement.statementNumber}
                    </h4>
                    <StatusBadge status={selectedStatement.statusName} />
                    {selectedStatement.isAdjustment && (
                      <span className="inline-flex items-center gap-1 px-2 py-0.5 rounded-full bg-purple-50 border border-purple-200 text-[11px] font-bold text-purple-800">
                        <FileDiff className="w-3 h-3" />
                        <span>Hồ sơ điều chỉnh</span>
                      </span>
                    )}
                  </div>
                  <p className="text-xs text-[#4B5563] mt-1">
                    Kỳ thanh toán: <strong>{selectedStatement.periodName}</strong>
                  </p>
                </div>

                {/* Actions (TASK-92, TASK-93, TASK-109) */}
                <div className="flex flex-wrap items-center gap-2">
                  {canCreateAdjustment && (
                    <button
                      type="button"
                      disabled={isBusy}
                      onClick={() => handleOpenAdjustmentModal(selectedStatement)}
                      className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-lg bg-purple-600 hover:bg-purple-700 text-white text-xs font-semibold"
                    >
                      <FileDiff className="w-3.5 h-3.5" />
                      <span>Tạo điều chỉnh</span>
                    </button>
                  )}
                  {canReconcile && !isLocked && (
                    <button
                      type="button"
                      disabled={isBusy}
                      onClick={() => {
                        setReconcileTarget(selectedStatement);
                        setConfirmationNote('');
                        setReconcileError(null);
                      }}
                      className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-lg bg-[#0891B2] hover:bg-cyan-700 text-white text-xs font-semibold"
                    >
                      <ClipboardCheck className="w-3.5 h-3.5" />
                      <span>Đối soát với khách hàng</span>
                    </button>
                  )}

                  {!isLocked && selectedStatement.statusName !== 'Cancelled' && (
                    <button
                      type="button"
                      disabled={!canSubmit || isBusy}
                      onClick={() => void handleSubmitApproval(selectedStatement)}
                      title={!canSubmit ? 'Cần Khai thác đối soát với khách hàng trước khi gửi duyệt' : undefined}
                      className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-lg bg-[#2563EB] hover:bg-blue-700 disabled:bg-slate-300 disabled:cursor-not-allowed text-white text-xs font-semibold"
                    >
                      <Send className="w-3.5 h-3.5" />
                      <span>Gửi duyệt</span>
                    </button>
                  )}

                  <button
                    type="button"
                    disabled={!canCancel || isBusy}
                    onClick={() => {
                      setCancelTarget(selectedStatement);
                      setCancelReason('');
                      setCancelError(null);
                    }}
                    title={
                      !canCancel
                        ? 'Bảng thanh toán đã gửi duyệt trở đi không thể hủy trực tiếp'
                        : 'Hủy bảng thanh toán chưa duyệt'
                    }
                    className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-lg border border-rose-300 text-rose-700 hover:bg-rose-50 disabled:opacity-40 disabled:cursor-not-allowed text-xs font-semibold"
                  >
                    <Ban className="w-3.5 h-3.5" />
                    <span>Hủy bảng thanh toán</span>
                  </button>
                </div>
              </div>

              {isLocked && (
                <div className="p-3 rounded-lg bg-blue-50 border border-blue-200 text-xs text-blue-900 flex items-center gap-2">
                  <Lock className="w-4 h-4 shrink-0" />
                  <span>
                    Bảng thanh toán đã ở trạng thái <strong>{selectedStatement.statusName}</strong> — mọi thao tác sửa, đối soát và hủy trực tiếp đã được khóa.
                  </span>
                </div>
              )}

              {selectedStatement.isAdjustment && (
                <div className="p-3 rounded-lg bg-purple-50 border border-purple-200 text-xs text-purple-950 space-y-1">
                  <div className="flex flex-wrap items-center justify-between gap-2">
                    <span className="font-bold flex items-center gap-1.5">
                      <Link2 className="w-3.5 h-3.5 text-purple-700" />
                      <span>Hồ sơ điều chỉnh thanh toán (PAY-05)</span>
                    </span>
                    {selectedStatement.originalStatementId && (
                      <button
                        type="button"
                        onClick={() => {
                          const orig = statements.find(
                            (s) => s.id === selectedStatement.originalStatementId,
                          );
                          if (orig) {
                            void handleSelectStatement(orig);
                          }
                        }}
                        className="font-mono text-[11px] font-bold text-purple-800 underline hover:text-purple-950"
                      >
                        Bảng gốc: {selectedStatement.originalStatementNumber || selectedStatement.originalStatementId}
                      </button>
                    )}
                  </div>
                  {selectedStatement.adjustmentReason && (
                    <p>Lý do điều chỉnh: {selectedStatement.adjustmentReason}</p>
                  )}
                </div>
              )}

              {!canSubmit && !isLocked && selectedStatement.statusName !== 'Cancelled' && (
                <div className="p-2.5 rounded-lg bg-amber-50 border border-amber-200 text-[11px] text-amber-900">
                  Lưu ý: Nút <strong>Gửi duyệt</strong> chỉ mở khi phòng Khai thác đã thực hiện{' '}
                  <strong>Đối soát với khách hàng</strong>.
                </div>
              )}

              {/* Reconciliation Info */}
              {selectedStatement.reconciledAt && (
                <div className="p-3 rounded-lg bg-emerald-50 border border-emerald-200 text-xs text-emerald-900 space-y-1">
                  <div className="flex items-center gap-1.5 font-bold">
                    <ShieldCheck className="w-4 h-4 text-emerald-700" />
                    <span>Thông tin đối soát với khách hàng</span>
                  </div>
                  <p>
                    Người đối soát: <strong>{selectedStatement.reconciledByName}</strong> • Thời điểm:{' '}
                    {new Date(selectedStatement.reconciledAt).toLocaleString('vi-VN')}
                  </p>
                  <p>Ghi chú xác nhận: {selectedStatement.customerConfirmationNote}</p>
                </div>
              )}

              {/* Cancellation Info */}
              {selectedStatement.statusName === 'Cancelled' && (
                <div className="p-3 rounded-lg bg-rose-50 border border-rose-200 text-xs text-rose-900 space-y-1">
                  <p className="font-bold">Bảng thanh toán đã bị hủy</p>
                  <p>
                    Người hủy: <strong>{selectedStatement.cancelledByName || 'Hệ thống'}</strong> • Lý do:{' '}
                    {selectedStatement.cancelReason}
                  </p>
                </div>
              )}

              {/* Line Items Table */}
              <div className="overflow-x-auto border border-[#E5E7EB] rounded-lg">
                <table className="w-full text-left border-collapse text-xs">
                  <thead className="bg-[#F8FAFC] text-[11px] text-[#4B5563]">
                    <tr>
                      <th className="py-2 px-3 border-b border-[#E5E7EB]">Dịch vụ</th>
                      <th className="py-2 px-3 border-b border-[#E5E7EB] text-right">Đơn giá</th>
                      <th className="py-2 px-3 border-b border-[#E5E7EB] text-right">SL</th>
                      <th className="py-2 px-3 border-b border-[#E5E7EB] text-right">Thành tiền</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-[#E5E7EB]">
                    {selectedStatement.lines.map((line) => (
                      <tr key={line.id}>
                        <td className="py-2 px-3">
                          <span className="font-semibold text-[#111827]">{line.serviceName}</span>{' '}
                          <span className="text-[#6B7280]">({line.unit})</span>
                        </td>
                        <td className="py-2 px-3 text-right">{formatMoney(line.unitPrice)}</td>
                        <td className="py-2 px-3 text-right">{line.quantity}</td>
                        <td className="py-2 px-3 text-right font-semibold">{formatMoney(line.amount)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>

              <div className="bg-[#F8FAFC] border border-[#E5E7EB] rounded-lg p-3.5 text-xs space-y-1.5">
                <div className="flex justify-between text-[#4B5563]">
                  <span>Tiền hàng trước thuế:</span>
                  <span className="font-semibold text-[#111827]">{formatMoney(selectedStatement.totalAmount)}</span>
                </div>
                <div className="flex justify-between text-[#4B5563]">
                  <span>Thuế VAT (10%):</span>
                  <span className="font-semibold text-[#111827]">{formatMoney(selectedStatement.vatAmount)}</span>
                </div>
                <div className="flex justify-between text-sm font-bold text-[#1E3A8A] pt-1.5 border-t border-[#E5E7EB]">
                  <span>Tổng thanh toán:</span>
                  <span>{formatMoney(selectedStatement.grandTotal)}</span>
                </div>
              </div>

              {/* E-Sign Panel (TASK-98 / PAY-06) */}
              <PaymentESignPanel
                statementId={selectedStatement.id}
                statementNumber={selectedStatement.statementNumber}
                statementStatus={selectedStatement.statusName}
                onStatementUpdated={loadAll}
                onNotify={onNotify}
              />

              {/* Workflow Progress Stepper (TASK-93) */}
              <div className="border-t border-[#E5E7EB] pt-4 space-y-3">
                <h5 className="text-xs font-bold text-[#111827] flex items-center gap-1.5">
                  <Clock className="w-3.5 h-3.5 text-[#2563EB]" />
                  <span>Tiến độ phê duyệt bảng thanh toán</span>
                </h5>

                {timeline ? (
                  <WorkflowApprovalStepper
                    timeline={timeline}
                    isLoading={false}
                    error={null}
                    variant="stepper"
                  />
                ) : (
                  <div className="grid grid-cols-2 gap-2 text-xs">
                    <div className="p-2.5 rounded-lg border border-[#E5E7EB] bg-[#F8FAFC]">
                      <span className="font-semibold">1. Quản lý Kế toán</span>
                      <p className="text-[11px] text-[#6B7280]">Chờ gửi duyệt</p>
                    </div>
                    <div className="p-2.5 rounded-lg border border-[#E5E7EB] bg-[#F8FAFC]">
                      <span className="font-semibold">2. Ban Giám đốc</span>
                      <p className="text-[11px] text-[#6B7280]">Chờ bước 1</p>
                    </div>
                  </div>
                )}
              </div>
            </div>
          )}
        </div>
      )}

      {/* Modal Đối soát với khách hàng (TASK-93) */}
      {reconcileTarget && (
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-slate-900/40 backdrop-blur-sm p-4">
          <form
            onSubmit={(e) => void handleReconcile(e)}
            className="bg-white rounded-xl max-w-md w-full p-6 shadow-2xl border border-[#E5E7EB] space-y-4"
          >
            <div className="flex items-center justify-between">
              <h3 className="text-sm font-bold text-[#111827]">
                Đối soát với khách hàng — {reconcileTarget.statementNumber}
              </h3>
              <button
                type="button"
                onClick={() => setReconcileTarget(null)}
                className="p-1 text-[#9CA3AF] hover:text-[#111827]"
              >
                <X className="w-4 h-4" />
              </button>
            </div>

            {reconcileError && (
              <div className="p-3 rounded-lg bg-rose-50 border border-rose-200 text-xs text-rose-700">
                {reconcileError}
              </div>
            )}

            <div className="text-xs">
              <label className="block font-semibold text-[#4B5563] mb-1">
                Ghi chú xác nhận của khách hàng <span className="text-[#DC2626]">*</span>
              </label>
              <textarea
                rows={4}
                required
                value={confirmationNote}
                onChange={(e) => setConfirmationNote(e.target.value)}
                placeholder="Nhập biên bản / email / xác nhận số liệu từ phía khách hàng..."
                className="w-full p-3 border border-[#E5E7EB] rounded-lg"
              />
            </div>

            <div className="flex items-center justify-end gap-2 pt-2 border-t border-[#E5E7EB]">
              <button
                type="button"
                onClick={() => setReconcileTarget(null)}
                className="px-3.5 py-2 text-xs font-semibold text-[#4B5563] hover:bg-[#F3F4F6] rounded-lg"
              >
                Đóng
              </button>
              <button
                type="submit"
                disabled={!confirmationNote.trim() || isBusy}
                className="inline-flex items-center gap-1.5 px-4 py-2 text-xs font-semibold text-white bg-[#0891B2] hover:bg-cyan-700 disabled:opacity-50 rounded-lg"
              >
                <ClipboardCheck className="w-3.5 h-3.5" />
                <span>Xác nhận đối soát</span>
              </button>
            </div>
          </form>
        </div>
      )}

      {/* Modal Hủy bảng thanh toán chưa duyệt (TASK-92) */}
      {cancelTarget && (
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-slate-900/40 backdrop-blur-sm p-4">
          <form
            onSubmit={(e) => void handleCancelStatement(e)}
            className="bg-white rounded-xl max-w-md w-full p-6 shadow-2xl border border-[#E5E7EB] space-y-4"
          >
            <div className="flex items-center justify-between">
              <h3 className="text-sm font-bold text-[#111827]">
                Hủy bảng thanh toán — {cancelTarget.statementNumber}
              </h3>
              <button
                type="button"
                onClick={() => setCancelTarget(null)}
                className="p-1 text-[#9CA3AF] hover:text-[#111827]"
              >
                <X className="w-4 h-4" />
              </button>
            </div>

            {cancelError && (
              <div className="p-3 rounded-lg bg-rose-50 border border-rose-200 text-xs text-rose-700">
                {cancelError}
              </div>
            )}

            <div className="text-xs">
              <label className="block font-semibold text-[#4B5563] mb-1">
                Lý do hủy bảng thanh toán <span className="text-[#DC2626]">*</span>
              </label>
              <textarea
                rows={3}
                required
                value={cancelReason}
                onChange={(e) => setCancelReason(e.target.value)}
                placeholder="Nhập lý do hủy bảng thanh toán chưa duyệt..."
                className="w-full p-3 border border-[#E5E7EB] rounded-lg"
              />
            </div>

            <div className="flex items-center justify-end gap-2 pt-2 border-t border-[#E5E7EB]">
              <button
                type="button"
                onClick={() => setCancelTarget(null)}
                className="px-3.5 py-2 text-xs font-semibold text-[#4B5563] hover:bg-[#F3F4F6] rounded-lg"
              >
                Đóng
              </button>
              <button
                type="submit"
                disabled={!cancelReason.trim() || isBusy}
                className="inline-flex items-center gap-1.5 px-4 py-2 text-xs font-semibold text-white bg-[#DC2626] hover:bg-rose-700 disabled:opacity-50 rounded-lg"
              >
                <Ban className="w-3.5 h-3.5" />
                <span>Xác nhận hủy</span>
              </button>
            </div>
          </form>
        </div>
      )}

      {/* Modal Tạo hồ sơ điều chỉnh bảng thanh toán (TASK-109 - PAY-05) */}
      {adjustTarget && (
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-slate-900/40 backdrop-blur-sm p-4">
          <form
            onSubmit={(e) => void handleCreateAdjustment(e)}
            className="bg-white rounded-xl max-w-2xl w-full p-6 shadow-2xl border border-[#E5E7EB] space-y-4 max-h-[90vh] overflow-y-auto"
          >
            <div className="flex items-center justify-between">
              <div>
                <h3 className="text-sm font-bold text-[#111827]">
                  Tạo hồ sơ điều chỉnh — Bảng gốc {adjustTarget.statementNumber}
                </h3>
                <p className="text-[11px] text-[#4B5563]">
                  Bảng thanh toán gốc sẽ giữ nguyên bất biến; hồ sơ điều chỉnh mới sẽ đi qua luồng phê duyệt.
                </p>
              </div>
              <button
                type="button"
                onClick={() => setAdjustTarget(null)}
                className="p-1 text-[#9CA3AF] hover:text-[#111827]"
              >
                <X className="w-4 h-4" />
              </button>
            </div>

            {adjustError && (
              <div className="p-3 rounded-lg bg-rose-50 border border-rose-200 text-xs text-rose-700">
                {adjustError}
              </div>
            )}

            <div className="text-xs">
              <label className="block font-semibold text-[#4B5563] mb-1">
                Lý do điều chỉnh <span className="text-[#DC2626]">*</span>
              </label>
              <textarea
                rows={2}
                required
                value={adjustReason}
                onChange={(e) => setAdjustReason(e.target.value)}
                placeholder="Nhập lý do điều chỉnh số liệu thanh toán (VD: Điều chỉnh sản lượng thực tế sau đối soát)..."
                className="w-full p-2.5 border border-[#E5E7EB] rounded-lg"
              />
            </div>

            <div className="overflow-x-auto border border-[#E5E7EB] rounded-lg">
              <table className="w-full text-left border-collapse text-xs">
                <thead className="bg-[#F8FAFC] text-[11px] text-[#4B5563]">
                  <tr>
                    <th className="py-2 px-3 border-b border-[#E5E7EB]">Dịch vụ</th>
                    <th className="py-2 px-3 border-b border-[#E5E7EB] text-right">Đơn giá (đ)</th>
                    <th className="py-2 px-3 border-b border-[#E5E7EB] text-right">SL điều chỉnh</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-[#E5E7EB]">
                  {adjustLines.map((line, idx) => (
                    <tr key={`${line.serviceCode}-${idx}`}>
                      <td className="py-2 px-3">
                        <span className="font-semibold text-[#111827]">{line.serviceName}</span>{' '}
                        <span className="text-[#6B7280]">({line.unit})</span>
                      </td>
                      <td className="py-2 px-3 text-right">
                        <input
                          type="number"
                          min={0}
                          step={10}
                          value={line.unitPrice}
                          onChange={(e) =>
                            setAdjustLines((prev) =>
                              prev.map((row, i) =>
                                i === idx ? { ...row, unitPrice: Number(e.target.value) || 0 } : row,
                              ),
                            )
                          }
                          className="w-28 px-2 py-1 border border-[#D1D5DB] rounded text-right"
                        />
                      </td>
                      <td className="py-2 px-3 text-right">
                        <input
                          type="number"
                          min={0}
                          step={0.01}
                          value={line.quantity}
                          onChange={(e) =>
                            setAdjustLines((prev) =>
                              prev.map((row, i) =>
                                i === idx ? { ...row, quantity: Number(e.target.value) || 0 } : row,
                              ),
                            )
                          }
                          className="w-24 px-2 py-1 border border-[#D1D5DB] rounded text-right"
                        />
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>

            <div className="flex items-center justify-end gap-2 pt-2 border-t border-[#E5E7EB]">
              <button
                type="button"
                onClick={() => setAdjustTarget(null)}
                className="px-3.5 py-2 text-xs font-semibold text-[#4B5563] hover:bg-[#F3F4F6] rounded-lg"
              >
                Đóng
              </button>
              <button
                type="submit"
                disabled={!adjustReason.trim() || isBusy}
                className="inline-flex items-center gap-1.5 px-4 py-2 text-xs font-semibold text-white bg-purple-600 hover:bg-purple-700 disabled:opacity-50 rounded-lg"
              >
                <FileDiff className="w-3.5 h-3.5" />
                <span>Tạo hồ sơ điều chỉnh</span>
              </button>
            </div>
          </form>
        </div>
      )}
    </div>
  );
};
