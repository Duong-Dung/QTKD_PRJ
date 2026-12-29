import React, { useCallback, useEffect, useState } from 'react';
import {
  AlertTriangle,
  Ban,
  CheckCircle2,
  Clock,
  FileSignature,
  History,
  Loader2,
  PenTool,
  RefreshCw,
  RotateCcw,
  Send,
  ShieldCheck,
  XCircle,
} from 'lucide-react';
import { esignService } from '../services/esignService';
import { ApiError } from '../services/api';
import type { EsignSessionDto } from '../types/esign';
import { StatusBadge } from './StatusBadge';

interface PaymentESignPanelProps {
  statementId: string;
  statementNumber: string;
  statementStatus: string;
  onStatementUpdated?: () => Promise<void> | void;
  onNotify?: (title: string, desc: string) => void;
}

function renderSigningStatusBadge(statusName?: string | null) {
  switch (statusName) {
    case 'Pending':
      return (
        <span className="inline-flex items-center gap-1.5 rounded-full border border-amber-200 bg-amber-50 px-2.5 py-0.5 text-[11px] font-semibold text-amber-800">
          <Clock className="h-3 w-3 animate-pulse" />
          <span>Chờ gửi nhà cung cấp (Outbox)</span>
        </span>
      );
    case 'Signing':
      return (
        <span className="inline-flex items-center gap-1.5 rounded-full border border-indigo-200 bg-indigo-50 px-2.5 py-0.5 text-[11px] font-semibold text-indigo-800">
          <PenTool className="h-3 w-3 animate-pulse" />
          <span>Đang chờ ký số</span>
        </span>
      );
    case 'Signed':
      return (
        <span className="inline-flex items-center gap-1.5 rounded-full border border-emerald-200 bg-emerald-50 px-2.5 py-0.5 text-[11px] font-semibold text-emerald-800">
          <CheckCircle2 className="h-3 w-3" />
          <span>Đã ký điện tử</span>
        </span>
      );
    case 'Failed':
      return (
        <span className="inline-flex items-center gap-1.5 rounded-full border border-rose-200 bg-rose-50 px-2.5 py-0.5 text-[11px] font-semibold text-rose-800">
          <XCircle className="h-3 w-3" />
          <span>Ký thất bại</span>
        </span>
      );
    case 'Cancelled':
      return (
        <span className="inline-flex items-center gap-1.5 rounded-full border border-slate-300 bg-slate-100 px-2.5 py-0.5 text-[11px] font-semibold text-slate-700">
          <Ban className="h-3 w-3" />
          <span>Đã hủy ký</span>
        </span>
      );
    default:
      return (
        <span className="inline-flex items-center gap-1.5 rounded-full border border-slate-200 bg-slate-50 px-2.5 py-0.5 text-[11px] font-semibold text-slate-600">
          <FileSignature className="h-3 w-3" />
          <span>Chưa gửi ký điện tử</span>
        </span>
      );
  }
}

export const PaymentESignPanel: React.FC<PaymentESignPanelProps> = ({
  statementId,
  statementNumber,
  statementStatus,
  onStatementUpdated,
  onNotify,
}) => {
  const [sessions, setSessions] = useState<EsignSessionDto[]>([]);
  const [isLoading, setIsLoading] = useState(false);
  const [isSubmitting, setIsSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [infoBanner, setInfoBanner] = useState<string | null>(null);

  // Send / retry form state
  const [showForm, setShowForm] = useState<'send' | 'retry' | null>(null);
  const [signerName, setSignerName] = useState('Nguyễn Văn Giám Đốc');
  const [signerEmail, setSignerEmail] = useState('director@qtkd.com');

  // Demo webhook failure reason input
  const [showFailReason, setShowFailReason] = useState(false);
  const [simFailReason, setSimFailReason] = useState(
    'Chứng thư số hết hạn hoặc người ký từ chối xác thực OTP.',
  );

  const loadSessions = useCallback(async () => {
    setIsLoading(true);
    setError(null);
    try {
      const list = await esignService.getSessionsByDocument(statementId, 'PaymentStatement');
      setSessions(list);
    } catch (err) {
      setError(
        err instanceof Error
          ? err.message
          : 'Không thể tải trạng thái phiên ký điện tử.',
      );
    } finally {
      setIsLoading(false);
    }
  }, [statementId]);

  useEffect(() => {
    setShowForm(null);
    setShowFailReason(false);
    setInfoBanner(null);
    void loadSessions();
  }, [loadSessions]);

  const latestSession = sessions[0] ?? null;
  const isInternallyApproved = statementStatus === 'Approved';
  const hasActiveOrCompletedSession =
    latestSession?.statusName === 'Pending' ||
    latestSession?.statusName === 'Signing' ||
    latestSession?.statusName === 'Signed';
  const canRetry =
    latestSession !== null &&
    (latestSession.statusName === 'Failed' || latestSession.statusName === 'Cancelled');
  const canSendNew = isInternallyApproved && !hasActiveOrCompletedSession && !canRetry;

  const handleSendForSigning = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!signerName.trim() || !signerEmail.trim()) return;
    setIsSubmitting(true);
    setError(null);
    setInfoBanner(null);
    try {
      const created = await esignService.sendForSigning({
        documentId: statementId,
        documentType: 'PaymentStatement',
        signerName: signerName.trim(),
        signerEmail: signerEmail.trim(),
      });
      setShowForm(null);
      setInfoBanner(
        created.statusName === 'Signing'
          ? `Đã gửi yêu cầu ký số thành công (Mã phiên nhà cung cấp: ${created.providerSessionId ?? created.id}).`
          : 'Đã ghi nhận yêu cầu ký số vào hàng đợi Outbox; hệ thống sẽ tự động gửi lại khi nhà cung cấp sẵn sàng.',
      );
      onNotify?.(
        'Đã gửi ký điện tử',
        `Bảng thanh toán ${statementNumber} đã được gửi tới ${created.signerName}.`,
      );
      await loadSessions();
      await onStatementUpdated?.();
    } catch (err) {
      setError(
        err instanceof ApiError
          ? err.message
          : err instanceof Error
            ? err.message
            : 'Không thể gửi yêu cầu ký điện tử.',
      );
    } finally {
      setIsSubmitting(false);
    }
  };

  const handleRetrySigning = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!latestSession) return;
    setIsSubmitting(true);
    setError(null);
    setInfoBanner(null);
    try {
      const retried = await esignService.retrySigning(latestSession.id, {
        signerName: signerName.trim() || undefined,
        signerEmail: signerEmail.trim() || undefined,
      });
      setShowForm(null);
      setInfoBanner(
        `Đã khởi tạo phiên thử ký lại (Lần ${retried.attemptNumber}) cho ${retried.signerName}.`,
      );
      onNotify?.(
        'Đã gửi lại yêu cầu ký điện tử',
        `Phiên ký lần ${retried.attemptNumber} cho ${statementNumber} đã được tạo.`,
      );
      await loadSessions();
      await onStatementUpdated?.();
    } catch (err) {
      setError(
        err instanceof ApiError
          ? err.message
          : err instanceof Error
            ? err.message
            : 'Không thể gửi lại yêu cầu ký điện tử.',
      );
    } finally {
      setIsSubmitting(false);
    }
  };

  const handleSimulateCallback = async (status: 'Signed' | 'Failed' | 'Cancelled') => {
    if (!latestSession) return;
    setIsSubmitting(true);
    setError(null);
    setInfoBanner(null);
    try {
      const result = await esignService.simulateCallback(latestSession.id, {
        status,
        reason:
          status === 'Failed'
            ? simFailReason.trim() || 'Lỗi ký số từ nhà cung cấp.'
            : status === 'Cancelled'
              ? 'Người ký đã hủy phiên ký điện tử.'
              : undefined,
      });
      setShowFailReason(false);
      setInfoBanner(
        `Webhook HMAC đã xử lý kết quả "${result.sessionStatus}" (Event: ${result.eventId}).`,
      );
      onNotify?.(
        status === 'Signed'
          ? 'Ký điện tử thành công'
          : status === 'Failed'
            ? 'Ký điện tử thất bại'
            : 'Phiên ký đã bị hủy',
        `Bảng thanh toán ${statementNumber}: ${result.message}`,
      );
      await loadSessions();
      await onStatementUpdated?.();
    } catch (err) {
      setError(
        err instanceof ApiError
          ? err.message
          : err instanceof Error
            ? err.message
            : 'Không thể giả lập webhook ký điện tử.',
      );
    } finally {
      setIsSubmitting(false);
    }
  };

  return (
    <div className="border-t border-[#E5E7EB] pt-4 space-y-3" data-testid="payment-esign-panel">
      {/* Header & Actions (TASK-98 / PAY-06) */}
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h5 className="text-xs font-bold text-[#111827] flex items-center gap-1.5">
          <FileSignature className="w-4 h-4 text-[#2563EB]" />
          <span>Ký điện tử (E-Sign)</span>
        </h5>

        <div className="flex flex-wrap items-center gap-2">
          <button
            type="button"
            onClick={() => void loadSessions()}
            disabled={isLoading || isSubmitting}
            className="inline-flex items-center gap-1 rounded-lg border border-slate-200 bg-white px-2.5 py-1 text-[11px] font-semibold text-slate-600 hover:bg-slate-50 disabled:opacity-50"
          >
            <RefreshCw className={`h-3 w-3 ${isLoading ? 'animate-spin' : ''}`} />
            <span>Làm mới</span>
          </button>

          {!canRetry && latestSession?.statusName !== 'Signed' && (
            <button
              type="button"
              disabled={!canSendNew || isSubmitting}
              onClick={() => {
                setShowForm((prev) => (prev === 'send' ? null : 'send'));
                setError(null);
              }}
              title={
                !isInternallyApproved
                  ? 'Chỉ bảng thanh toán đã được duyệt nội bộ (Approved) mới được gửi ký điện tử'
                  : hasActiveOrCompletedSession
                    ? 'Đang có phiên ký điện tử hoạt động'
                    : 'Gửi bảng thanh toán sang dịch vụ ký điện tử'
              }
              className="inline-flex items-center gap-1.5 rounded-lg bg-[#1D4ED8] px-3 py-1.5 text-xs font-semibold text-white hover:bg-blue-800 disabled:bg-slate-300 disabled:cursor-not-allowed"
            >
              <Send className="h-3.5 w-3.5" />
              <span>Gửi ký điện tử</span>
            </button>
          )}

          {canRetry && (
            <button
              type="button"
              disabled={isSubmitting}
              onClick={() => {
                if (latestSession) {
                  setSignerName(latestSession.signerName);
                  setSignerEmail(latestSession.signerEmail);
                }
                setShowForm((prev) => (prev === 'retry' ? null : 'retry'));
                setError(null);
              }}
              className="inline-flex items-center gap-1.5 rounded-lg bg-amber-600 px-3 py-1.5 text-xs font-semibold text-white hover:bg-amber-700 disabled:opacity-50"
            >
              <RotateCcw className="h-3.5 w-3.5" />
              <span>Thử ký lại</span>
            </button>
          )}
        </div>
      </div>

      {/* Separated Status Bar: Internal Approval vs E-Sign Session */}
      <div className="grid grid-cols-1 sm:grid-cols-2 gap-2.5 rounded-lg border border-[#E5E7EB] bg-[#F8FAFC] p-3 text-xs">
        <div className="flex items-center justify-between gap-2">
          <span className="text-[#4B5563] font-medium">Phê duyệt nội bộ:</span>
          <StatusBadge status={statementStatus} />
        </div>
        <div className="flex items-center justify-between gap-2 sm:border-l sm:border-[#E5E7EB] sm:pl-3">
          <span className="text-[#4B5563] font-medium">Trạng thái ký số:</span>
          {renderSigningStatusBadge(latestSession?.statusName)}
        </div>
      </div>

      {/* Eligibility Hint when not Approved */}
      {!isInternallyApproved && statementStatus !== 'Signed' && statementStatus !== 'Issued' && (
        <div className="rounded-lg border border-slate-200 bg-slate-50 px-3 py-2 text-[11px] text-slate-600">
          Nút <strong>Gửi ký điện tử</strong> chỉ được mở sau khi bảng thanh toán hoàn tất phê duyệt nội bộ (trạng thái <strong>Đã phê duyệt</strong>).
        </div>
      )}

      {error && (
        <div
          role="alert"
          className="rounded-lg border border-rose-200 bg-rose-50 px-3 py-2 text-xs text-rose-700"
        >
          {error}
        </div>
      )}

      {infoBanner && (
        <div className="rounded-lg border border-blue-200 bg-blue-50 px-3 py-2 text-xs text-blue-800">
          {infoBanner}
        </div>
      )}

      {/* Failure / Cancellation Reason Banner (TASK-98) */}
      {latestSession &&
        (latestSession.statusName === 'Failed' || latestSession.statusName === 'Cancelled') && (
          <div className="rounded-lg border border-rose-200 bg-rose-50 p-3 text-xs text-rose-900 space-y-1.5">
            <div className="flex items-center gap-1.5 font-bold text-rose-800">
              <AlertTriangle className="h-4 w-4 shrink-0" />
              <span>
                {latestSession.statusName === 'Failed'
                  ? `Ký điện tử thất bại (Lần ${latestSession.attemptNumber})`
                  : `Phiên ký điện tử đã bị hủy (Lần ${latestSession.attemptNumber})`}
              </span>
            </div>
            <p>
              <strong>Lý do:</strong>{' '}
              {latestSession.failureReason || 'Không có thông tin chi tiết từ nhà cung cấp.'}
            </p>
            <p className="text-[11px] text-rose-700">
              Trạng thái phê duyệt nội bộ của bảng thanh toán vẫn được giữ nguyên. Bạn có thể bấm{' '}
              <strong>Thử ký lại</strong> để tạo phiên ký mới.
            </p>
          </div>
        )}

      {/* Signed Success Details */}
      {latestSession && latestSession.statusName === 'Signed' && (
        <div className="rounded-lg border border-emerald-200 bg-emerald-50 p-3 text-xs text-emerald-900 space-y-1">
          <div className="flex items-center gap-1.5 font-bold text-emerald-800">
            <ShieldCheck className="h-4 w-4 shrink-0" />
            <span>Đã hoàn tất ký điện tử</span>
          </div>
          <p>
            Người ký: <strong>{latestSession.signerName}</strong> ({latestSession.signerEmail})
          </p>
          {latestSession.lastWebhookEventId && (
            <p>
              Mã sự kiện Webhook:{' '}
              <span className="font-mono font-semibold">{latestSession.lastWebhookEventId}</span>
            </p>
          )}
          {latestSession.signedAt && (
            <p>
              Thời điểm ký:{' '}
              {new Date(latestSession.signedAt).toLocaleString('vi-VN')}
            </p>
          )}
        </div>
      )}

      {/* Inline Form: Send or Retry */}
      {showForm && (
        <form
          onSubmit={(e) =>
            void (showForm === 'send' ? handleSendForSigning(e) : handleRetrySigning(e))
          }
          className="rounded-lg border border-blue-200 bg-blue-50/50 p-3.5 space-y-3 text-xs"
        >
          <p className="font-bold text-[#1E3A8A]">
            {showForm === 'send'
              ? `Gửi ký điện tử cho ${statementNumber}`
              : `Thử ký lại cho ${statementNumber} (Lần ${(latestSession?.attemptNumber ?? 1) + 1})`}
          </p>
          <div className="grid grid-cols-1 sm:grid-cols-2 gap-3">
            <div>
              <label className="block font-semibold text-[#374151] mb-1">
                Họ tên người ký <span className="text-rose-600">*</span>
              </label>
              <input
                type="text"
                required
                value={signerName}
                onChange={(e) => setSignerName(e.target.value)}
                placeholder="VD: Nguyễn Văn Giám Đốc"
                className="w-full rounded-lg border border-[#D1D5DB] bg-white px-2.5 py-1.5 text-xs"
              />
            </div>
            <div>
              <label className="block font-semibold text-[#374151] mb-1">
                Email nhận yêu cầu ký <span className="text-rose-600">*</span>
              </label>
              <input
                type="email"
                required
                value={signerEmail}
                onChange={(e) => setSignerEmail(e.target.value)}
                placeholder="director@qtkd.com"
                className="w-full rounded-lg border border-[#D1D5DB] bg-white px-2.5 py-1.5 text-xs"
              />
            </div>
          </div>
          <div className="flex items-center justify-end gap-2">
            <button
              type="button"
              onClick={() => setShowForm(null)}
              className="rounded-lg px-3 py-1.5 text-xs font-semibold text-slate-600 hover:bg-slate-200/70"
            >
              Đóng
            </button>
            <button
              type="submit"
              disabled={isSubmitting || !signerName.trim() || !signerEmail.trim()}
              className="inline-flex items-center gap-1.5 rounded-lg bg-[#2563EB] px-3.5 py-1.5 text-xs font-semibold text-white hover:bg-blue-700 disabled:opacity-50"
            >
              {isSubmitting ? (
                <Loader2 className="h-3.5 w-3.5 animate-spin" />
              ) : showForm === 'send' ? (
                <Send className="h-3.5 w-3.5" />
              ) : (
                <RotateCcw className="h-3.5 w-3.5" />
              )}
              <span>{showForm === 'send' ? 'Xác nhận gửi ký' : 'Xác nhận thử ký lại'}</span>
            </button>
          </div>
        </form>
      )}

      {/* Active Signing Session Info + Demo Webhook Simulator */}
      {latestSession && latestSession.statusName === 'Signing' && (
        <div className="rounded-lg border border-indigo-200 bg-indigo-50/60 p-3 text-xs space-y-2.5">
          <div className="flex flex-wrap items-center justify-between gap-2 text-indigo-950">
            <div>
              <p className="font-bold">
                Phiên ký đang chờ phản hồi từ {latestSession.providerName}
              </p>
              <p className="text-[11px] text-indigo-800 mt-0.5">
                Người ký: <strong>{latestSession.signerName}</strong> ({latestSession.signerEmail}) •
                Mã phiên: <span className="font-mono">{latestSession.providerSessionId}</span>
              </p>
            </div>
          </div>

          <div className="border-t border-indigo-200/80 pt-2 space-y-2">
            <p className="text-[11px] font-semibold text-indigo-900">
              Mô phỏng phản hồi bất đồng bộ từ nhà cung cấp (Webhook HMAC-SHA256):
            </p>
            <div className="flex flex-wrap items-center gap-2">
              <button
                type="button"
                disabled={isSubmitting}
                onClick={() => void handleSimulateCallback('Signed')}
                className="inline-flex items-center gap-1 rounded-lg bg-emerald-600 px-2.5 py-1 text-[11px] font-semibold text-white hover:bg-emerald-700 disabled:opacity-50"
              >
                <CheckCircle2 className="h-3.5 w-3.5" />
                <span>Giả lập Ký thành công</span>
              </button>
              <button
                type="button"
                disabled={isSubmitting}
                onClick={() => setShowFailReason((prev) => !prev)}
                className="inline-flex items-center gap-1 rounded-lg bg-rose-600 px-2.5 py-1 text-[11px] font-semibold text-white hover:bg-rose-700 disabled:opacity-50"
              >
                <XCircle className="h-3.5 w-3.5" />
                <span>Giả lập Ký thất bại</span>
              </button>
              <button
                type="button"
                disabled={isSubmitting}
                onClick={() => void handleSimulateCallback('Cancelled')}
                className="inline-flex items-center gap-1 rounded-lg border border-slate-300 bg-white px-2.5 py-1 text-[11px] font-semibold text-slate-700 hover:bg-slate-100 disabled:opacity-50"
              >
                <Ban className="h-3.5 w-3.5" />
                <span>Giả lập Hủy ký</span>
              </button>
            </div>

            {showFailReason && (
              <div className="flex flex-col sm:flex-row items-stretch sm:items-center gap-2 pt-1">
                <input
                  type="text"
                  value={simFailReason}
                  onChange={(e) => setSimFailReason(e.target.value)}
                  placeholder="Nhập lý do thất bại giả lập..."
                  className="flex-1 rounded-lg border border-rose-300 bg-white px-2.5 py-1.5 text-xs"
                />
                <button
                  type="button"
                  disabled={isSubmitting}
                  onClick={() => void handleSimulateCallback('Failed')}
                  className="rounded-lg bg-rose-700 px-3 py-1.5 text-xs font-semibold text-white hover:bg-rose-800 disabled:opacity-50"
                >
                  Gửi Webhook Failed
                </button>
              </div>
            )}
          </div>
        </div>
      )}

      {/* Attempt History */}
      {sessions.length > 0 && (
        <div className="space-y-1.5">
          <p className="text-[11px] font-semibold text-[#4B5563] flex items-center gap-1">
            <History className="h-3 w-3" />
            <span>Lịch sử phiên ký ({sessions.length} lần)</span>
          </p>
          <div className="divide-y divide-[#E5E7EB] rounded-lg border border-[#E5E7EB] bg-white text-[11px]">
            {sessions.map((s) => (
              <div
                key={s.id}
                className="flex flex-wrap items-center justify-between gap-2 px-3 py-2"
              >
                <div className="space-y-0.5 min-w-0">
                  <div className="flex flex-wrap items-center gap-2">
                    <span className="font-bold text-[#111827]">Lần {s.attemptNumber}</span>
                    {renderSigningStatusBadge(s.statusName)}
                    {s.providerSessionId && (
                      <span className="font-mono text-[10px] text-[#6B7280]">
                        {s.providerSessionId}
                      </span>
                    )}
                  </div>
                  <p className="text-[#4B5563]">
                    Người ký: <strong>{s.signerName}</strong> ({s.signerEmail}) • SHA-256:{' '}
                    <span className="font-mono">{s.documentHash.slice(0, 12)}…</span>
                  </p>
                  {s.failureReason && (
                    <p className="text-rose-700">Lý do: {s.failureReason}</p>
                  )}
                </div>
                <div className="text-right text-[10px] text-[#6B7280] shrink-0">
                  <p>Tạo: {new Date(s.createdAt).toLocaleString('vi-VN')}</p>
                  {s.signedAt && (
                    <p>Đã ký: {new Date(s.signedAt).toLocaleString('vi-VN')}</p>
                  )}
                </div>
              </div>
            ))}
          </div>
        </div>
      )}
    </div>
  );
};
