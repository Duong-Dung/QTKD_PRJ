import React from 'react';
import {
  AlertCircle,
  Ban,
  Check,
  Clock,
  RefreshCw,
  RotateCcw,
  ShieldCheck,
  UserCheck,
} from 'lucide-react';
import type { WorkflowTimelineDto, WorkflowTimelineStep } from '../types/workflow';

interface WorkflowApprovalStepperProps {
  timeline: WorkflowTimelineDto | null;
  isLoading: boolean;
  error: string | null;
  fallbackReason?: string | null;
  variant?: 'stepper' | 'detailed';
  onRefresh?: () => void;
}

type StepPhase = 'completed' | 'in_progress' | 'remaining';

interface NormalizedTimelineStep {
  key: string;
  stepOrder: number;
  stepName: string;
  status: string;
  phase: StepPhase;
  personLabel: string | null;
  actedAt?: string | null;
  comment?: string | null;
}

interface StatusVisual {
  badgeText: string;
  badgeClass: string;
  nodeClass: string;
  cardBorderClass: string;
  connectorClass: string;
}

function getPersonLabel(step: WorkflowTimelineStep, phase: StepPhase): string | null {
  if (phase === 'completed') {
    if (step.approverFullName && step.approverUsername) {
      return `${step.approverFullName} (${step.approverUsername})`;
    }
    return step.approverFullName || step.approverUsername || null;
  }

  if (phase === 'in_progress') {
    if (step.assigneeFullName && step.assigneeUsername) {
      return `${step.assigneeFullName} (${step.assigneeUsername})`;
    }
    return step.assigneeFullName || step.assigneeUsername || null;
  }

  if (step.plannedAssigneeFullName && step.plannedAssigneeUsername) {
    return `${step.plannedAssigneeFullName} (${step.plannedAssigneeUsername})`;
  }
  return step.plannedAssigneeFullName || step.plannedAssigneeUsername || null;
}

function normalizeSteps(timeline: WorkflowTimelineDto): NormalizedTimelineStep[] {
  const combined: NormalizedTimelineStep[] = [
    ...timeline.completedSteps.map((s, idx) => ({
      key: s.stepInstanceId ?? `completed-${s.stepOrder}-${idx}`,
      stepOrder: s.stepOrder,
      stepName: s.stepName,
      status: s.status,
      phase: 'completed' as const,
      personLabel: getPersonLabel(s, 'completed'),
      actedAt: s.actedAt,
      comment: s.comment,
    })),
    ...timeline.inProgressSteps.map((s, idx) => ({
      key: s.stepInstanceId ?? `inprogress-${s.stepOrder}-${idx}`,
      stepOrder: s.stepOrder,
      stepName: s.stepName,
      status: s.status || 'Pending',
      phase: 'in_progress' as const,
      personLabel: getPersonLabel(s, 'in_progress'),
      actedAt: null,
      comment: null,
    })),
    ...timeline.remainingSteps.map((s, idx) => ({
      key: s.stepInstanceId ?? s.stepDefinitionId ?? `remaining-${s.stepOrder}-${idx}`,
      stepOrder: s.stepOrder,
      stepName: s.stepName,
      status: s.status || 'Waiting',
      phase: 'remaining' as const,
      personLabel: getPersonLabel(s, 'remaining'),
      actedAt: null,
      comment: null,
    })),
  ];

  return combined.sort((a, b) => a.stepOrder - b.stepOrder);
}

function getStepVisual(step: NormalizedTimelineStep): StatusVisual {
  const normalized = step.status.toLowerCase();

  if (normalized === 'approved') {
    return {
      badgeText: 'Đã duyệt',
      badgeClass: 'bg-emerald-50 text-[#16A34A] border border-emerald-200',
      nodeClass: 'bg-[#16A34A] text-white border-[#16A34A]',
      cardBorderClass: 'border-emerald-200 bg-emerald-50/20',
      connectorClass: 'bg-[#16A34A]',
    };
  }

  if (normalized === 'rejected') {
    return {
      badgeText: 'Đã từ chối',
      badgeClass: 'bg-rose-50 text-[#DC2626] border border-rose-200',
      nodeClass: 'bg-[#DC2626] text-white border-[#DC2626]',
      cardBorderClass: 'border-rose-300 bg-rose-50/40',
      connectorClass: 'bg-[#DC2626]',
    };
  }

  if (normalized === 'revisionrequested') {
    return {
      badgeText: 'Yêu cầu chỉnh sửa',
      badgeClass: 'bg-amber-50 text-[#D97706] border border-amber-200',
      nodeClass: 'bg-[#D97706] text-white border-[#D97706]',
      cardBorderClass: 'border-amber-300 bg-amber-50/40',
      connectorClass: 'bg-[#D97706]',
    };
  }

  if (step.phase === 'in_progress' || normalized === 'pending') {
    return {
      badgeText: 'Đang xử lý',
      badgeClass: 'bg-[#EFF6FF] text-[#2563EB] border border-[#BFDBFE]',
      nodeClass: 'bg-[#2563EB] text-white border-[#2563EB] ring-4 ring-blue-100',
      cardBorderClass: 'border-[#93C5FD] bg-[#EFF6FF]/50',
      connectorClass: 'bg-[#E5E7EB]',
    };
  }

  if (normalized === 'cancelled') {
    return {
      badgeText: 'Đã hủy',
      badgeClass: 'bg-slate-100 text-slate-500 border border-slate-200',
      nodeClass: 'bg-slate-200 text-slate-500 border-slate-300',
      cardBorderClass: 'border-slate-200 bg-slate-50/50',
      connectorClass: 'bg-[#E5E7EB]',
    };
  }

  return {
    badgeText: 'Bước còn lại',
    badgeClass: 'bg-[#F3F4F6] text-[#4B5563] border border-[#E5E7EB]',
    nodeClass: 'bg-white text-[#6B7280] border-2 border-[#D1D5DB]',
    cardBorderClass: 'border-[#E5E7EB] bg-white',
    connectorClass: 'bg-[#E5E7EB]',
  };
}

function getInstanceStatusMeta(instanceStatus: string): { label: string; className: string } {
  switch (instanceStatus) {
    case 'Running':
      return {
        label: 'Đang trình duyệt',
        className: 'bg-[#EFF6FF] text-[#2563EB] border border-[#BFDBFE]',
      };
    case 'Approved':
      return {
        label: 'Đã phê duyệt',
        className: 'bg-emerald-50 text-[#16A34A] border border-emerald-200',
      };
    case 'Rejected':
      return {
        label: 'Bị từ chối',
        className: 'bg-rose-50 text-[#DC2626] border border-rose-200',
      };
    case 'RevisionRequested':
      return {
        label: 'Yêu cầu chỉnh sửa',
        className: 'bg-amber-50 text-[#D97706] border border-amber-200',
      };
    case 'Cancelled':
      return {
        label: 'Đã hủy',
        className: 'bg-slate-100 text-slate-600 border border-slate-200',
      };
    default:
      return {
        label: 'Chưa gửi duyệt',
        className: 'bg-[#F3F4F6] text-[#4B5563] border border-[#E5E7EB]',
      };
  }
}

function formatDateTime(value?: string | null): string {
  if (!value) return '';
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return value;
  return new Intl.DateTimeFormat('vi-VN', {
    dateStyle: 'short',
    timeStyle: 'short',
  }).format(date);
}

function renderNodeIcon(step: NormalizedTimelineStep) {
  const status = step.status.toLowerCase();
  if (status === 'approved') return <Check className="w-3.5 h-3.5" />;
  if (status === 'rejected') return <Ban className="w-3.5 h-3.5" />;
  if (status === 'revisionrequested') return <RotateCcw className="w-3.5 h-3.5" />;
  if (step.phase === 'in_progress' || status === 'pending') return <Clock className="w-3.5 h-3.5" />;
  return <span>{step.stepOrder}</span>;
}

function getDecisionReasonCallout(
  timeline: WorkflowTimelineDto,
  steps: NormalizedTimelineStep[],
  fallbackReason?: string | null,
): { kind: 'Rejected' | 'RevisionRequested'; stepName: string; actor: string | null; reason: string } | null {
  const negativeStep = [...steps]
    .reverse()
    .find((s) => s.status === 'Rejected' || s.status === 'RevisionRequested');

  if (negativeStep) {
    return {
      kind: negativeStep.status as 'Rejected' | 'RevisionRequested',
      stepName: negativeStep.stepName,
      actor: negativeStep.personLabel,
      reason: negativeStep.comment?.trim() || fallbackReason?.trim() || 'Không có ghi chú lý do.',
    };
  }

  if (timeline.instanceStatus === 'Rejected' || timeline.instanceStatus === 'RevisionRequested') {
    return {
      kind: timeline.instanceStatus,
      stepName: 'Quy trình phê duyệt',
      actor: null,
      reason: fallbackReason?.trim() || 'Không có ghi chú lý do.',
    };
  }

  return null;
}

export const WorkflowApprovalStepper: React.FC<WorkflowApprovalStepperProps> = ({
  timeline,
  isLoading,
  error,
  fallbackReason,
  variant = 'stepper',
  onRefresh,
}) => {
  if (isLoading && !timeline) {
    return (
      <div className="bg-white rounded-xl border border-[#E5E7EB] p-5 shadow-sm flex items-center gap-2.5 text-xs text-[#4B5563]">
        <RefreshCw className="w-4 h-4 animate-spin text-[#2563EB]" />
        <span>Đang tải tiến độ phê duyệt từ hệ thống...</span>
      </div>
    );
  }

  if (error && !timeline) {
    return (
      <div
        role="alert"
        className="bg-amber-50 rounded-xl border border-amber-200 p-4 flex items-center justify-between gap-3 text-xs text-amber-900"
      >
        <div className="flex items-center gap-2">
          <AlertCircle className="w-4 h-4 text-[#D97706] shrink-0" />
          <span>Không thể tải thanh tiến độ phê duyệt: {error}</span>
        </div>
        {onRefresh && (
          <button
            type="button"
            onClick={onRefresh}
            className="px-2.5 py-1 rounded border border-amber-300 bg-white font-semibold hover:bg-amber-100 transition-colors shrink-0"
          >
            Thử lại
          </button>
        )}
      </div>
    );
  }

  if (!timeline) return null;

  const steps = normalizeSteps(timeline);
  const instanceMeta = getInstanceStatusMeta(timeline.instanceStatus);
  const reasonCallout = getDecisionReasonCallout(timeline, steps, fallbackReason);

  const renderReasonAlert = () => {
    if (!reasonCallout) return null;
    const isRejected = reasonCallout.kind === 'Rejected';

    return (
      <div
        role="alert"
        className={`rounded-lg border p-3.5 text-xs space-y-1 ${
          isRejected
            ? 'border-rose-200 bg-rose-50 text-rose-900'
            : 'border-amber-200 bg-amber-50 text-amber-950'
        }`}
      >
        <div className="flex items-center justify-between gap-2 flex-wrap">
          <p className="font-bold flex items-center gap-1.5">
            {isRejected ? (
              <Ban className="w-3.5 h-3.5 text-[#DC2626]" />
            ) : (
              <RotateCcw className="w-3.5 h-3.5 text-[#D97706]" />
            )}
            <span>
              {isRejected ? 'Lý do từ chối phê duyệt' : 'Lý do yêu cầu chỉnh sửa'} ({reasonCallout.stepName})
            </span>
          </p>
          {reasonCallout.actor && (
            <span className="text-[11px] opacity-85">Người xử lý: {reasonCallout.actor}</span>
          )}
        </div>
        <p className="whitespace-pre-wrap leading-relaxed pl-5 font-medium">{reasonCallout.reason}</p>
      </div>
    );
  };

  const renderHorizontalStepper = () =>
    steps.length > 0 ? (
      <ol className="grid grid-cols-1 md:grid-cols-3 gap-3">
        {steps.map((step, index) => {
          const visual = getStepVisual(step);
          const isLast = index === steps.length - 1;
          return (
            <li
              key={step.key}
              className={`relative rounded-lg border p-3.5 transition-colors ${visual.cardBorderClass}`}
            >
              {!isLast && (
                <span
                  aria-hidden="true"
                  className={`hidden md:block absolute top-6 -right-3 w-3 h-0.5 z-10 ${visual.connectorClass}`}
                />
              )}

              <div className="flex items-start gap-2.5">
                <span
                  className={`w-6 h-6 rounded-full flex items-center justify-center text-[11px] font-bold shrink-0 mt-0.5 ${visual.nodeClass}`}
                >
                  {renderNodeIcon(step)}
                </span>

                <div className="min-w-0 flex-1 space-y-1">
                  <div className="flex items-center justify-between gap-2 flex-wrap">
                    <span className="text-[11px] font-bold text-[#111827] truncate">
                      Bước {step.stepOrder}: {step.stepName}
                    </span>
                  </div>

                  <div className="flex items-center gap-1.5 flex-wrap">
                    <span className={`px-2 py-0.5 rounded text-[10px] font-semibold ${visual.badgeClass}`}>
                      {visual.badgeText}
                    </span>
                    {step.actedAt && (
                      <span className="text-[10px] text-[#6B7280]">{formatDateTime(step.actedAt)}</span>
                    )}
                  </div>

                  {step.phase === 'in_progress' && (
                    <p className="text-[11px] text-[#1E3A8A] font-medium flex items-center gap-1 pt-0.5">
                      <UserCheck className="w-3 h-3 shrink-0 text-[#2563EB]" />
                      <span className="truncate">
                        Đang xử lý: <strong>{step.personLabel || 'Chưa xác định'}</strong>
                      </span>
                    </p>
                  )}

                  {step.phase === 'completed' && step.personLabel && (
                    <p className="text-[11px] text-[#4B5563] truncate">
                      Người duyệt: <strong>{step.personLabel}</strong>
                    </p>
                  )}

                  {step.phase === 'remaining' && (
                    <p className="text-[11px] text-[#6B7280] truncate">
                      {step.personLabel
                        ? `Dự kiến: ${step.personLabel}`
                        : timeline.instanceStatus === 'NotStarted'
                        ? 'Chờ gửi duyệt'
                        : 'Chờ bước trước hoàn tất'}
                    </p>
                  )}
                </div>
              </div>
            </li>
          );
        })}
      </ol>
    ) : (
      <p className="text-xs text-[#6B7280] bg-[#F8FAFC] border border-[#E5E7EB] rounded-lg p-3">
        Chưa có cấu hình bước duyệt đang hoạt động cho loại hồ sơ này.
      </p>
    );

  if (variant === 'stepper') {
    return (
      <section
        aria-label="Thanh tiến độ phê duyệt"
        className="bg-white rounded-xl border border-[#E5E7EB] p-5 shadow-sm space-y-4"
      >
        <div className="flex items-center justify-between gap-3 flex-wrap">
          <div className="flex items-center gap-2">
            <ShieldCheck className="w-4 h-4 text-[#2563EB]" />
            <h3 className="text-xs font-bold text-[#1E3A8A] uppercase tracking-wider">
              Tiến độ phê duyệt ({timeline.workflowDefinitionName || 'Quy trình hợp đồng'})
            </h3>
          </div>

          <div className="flex items-center gap-2">
            <span className={`px-2.5 py-0.5 rounded-full text-[11px] font-semibold ${instanceMeta.className}`}>
              {instanceMeta.label}
            </span>
            {onRefresh && (
              <button
                type="button"
                onClick={onRefresh}
                disabled={isLoading}
                title="Làm mới tiến độ duyệt"
                className="p-1 rounded-md border border-[#E5E7EB] text-[#4B5563] hover:bg-[#F3F4F6] disabled:opacity-50"
              >
                <RefreshCw className={`w-3.5 h-3.5 ${isLoading ? 'animate-spin' : ''}`} />
              </button>
            )}
          </div>
        </div>

        {renderHorizontalStepper()}

        {renderReasonAlert()}
      </section>
    );
  }

  // Variant "detailed": hiển thị 3 nhóm chi tiết trong tab Tiến độ phê duyệt.
  const groups: {
    title: string;
    emptyText: string;
    items: NormalizedTimelineStep[];
    phase: StepPhase;
  }[] = [
    {
      title: `Bước đã xong (${timeline.completedSteps.length})`,
      emptyText: 'Chưa có bước nào hoàn thành.',
      items: steps.filter((s) => s.phase === 'completed'),
      phase: 'completed',
    },
    {
      title: `Bước đang xử lý (${timeline.inProgressSteps.length})`,
      emptyText:
        timeline.instanceStatus === 'NotStarted'
          ? 'Hồ sơ chưa được gửi vào quy trình duyệt.'
          : 'Không có bước nào đang chờ xử lý.',
      items: steps.filter((s) => s.phase === 'in_progress'),
      phase: 'in_progress',
    },
    {
      title: `Bước còn lại (${timeline.remainingSteps.length})`,
      emptyText: 'Không còn bước chờ phía sau.',
      items: steps.filter((s) => s.phase === 'remaining'),
      phase: 'remaining',
    },
  ];

  return (
    <div className="max-w-4xl mx-auto py-2 space-y-5">
      <div className="flex items-center justify-between gap-3 flex-wrap">
        <div>
          <h3 className="text-sm font-bold text-[#111827] flex items-center gap-2">
            <ShieldCheck className="w-4 h-4 text-[#2563EB]" />
            <span>{timeline.workflowDefinitionName || 'Tiến trình phê duyệt hợp đồng'}</span>
          </h3>
          {timeline.workflowDefinitionCode && (
            <p className="text-xs text-[#6B7280] mt-0.5">
              Mã quy trình: <span className="font-mono font-semibold">{timeline.workflowDefinitionCode}</span>
            </p>
          )}
        </div>

        <div className="flex items-center gap-2">
          <span className={`px-3 py-1 rounded-full text-xs font-semibold ${instanceMeta.className}`}>
            {instanceMeta.label}
          </span>
          {onRefresh && (
            <button
              type="button"
              onClick={onRefresh}
              disabled={isLoading}
              title="Làm mới tiến độ duyệt"
              className="p-1.5 rounded-lg border border-[#E5E7EB] text-[#4B5563] hover:bg-[#F3F4F6] disabled:opacity-50"
            >
              <RefreshCw className={`w-3.5 h-3.5 ${isLoading ? 'animate-spin' : ''}`} />
            </button>
          )}
        </div>
      </div>

      {renderReasonAlert()}

      <div className="space-y-5">
        {groups.map((group) => (
          <div key={group.title} className="space-y-2.5">
            <h4 className="text-xs font-bold uppercase tracking-wider text-[#4B5563]">
              {group.title}
            </h4>

            {group.items.length > 0 ? (
              <div className="space-y-2.5">
                {group.items.map((step) => {
                  const visual = getStepVisual(step);
                  return (
                    <div
                      key={step.key}
                      className={`p-4 rounded-lg border shadow-sm transition-colors ${visual.cardBorderClass}`}
                    >
                      <div className="flex items-center justify-between gap-2 flex-wrap">
                        <div className="flex items-center gap-2.5">
                          <span
                            className={`w-6 h-6 rounded-full flex items-center justify-center text-xs font-bold ${visual.nodeClass}`}
                          >
                            {renderNodeIcon(step)}
                          </span>
                          <span className="font-semibold text-xs text-[#111827]">
                            Bước {step.stepOrder}. {step.stepName}
                          </span>
                        </div>
                        <span className={`text-[11px] font-semibold px-2.5 py-0.5 rounded-full ${visual.badgeClass}`}>
                          {visual.badgeText}
                        </span>
                      </div>

                      <div className="mt-2 pl-8 space-y-1.5 text-xs text-[#4B5563]">
                        {step.personLabel && (
                          <p>
                            {step.phase === 'in_progress'
                              ? 'Người đang phụ trách xử lý: '
                              : step.phase === 'completed'
                              ? 'Người đã xử lý: '
                              : 'Người phụ trách dự kiến: '}
                            <strong className="text-[#111827]">{step.personLabel}</strong>
                            {step.actedAt ? ` • ${formatDateTime(step.actedAt)}` : ''}
                          </p>
                        )}

                        {!step.personLabel && step.phase === 'in_progress' && (
                          <p className="text-amber-700">Chưa xác định được người xử lý bước này.</p>
                        )}

                        {step.comment && (
                          <p
                            className={`p-2.5 rounded border whitespace-pre-wrap ${
                              step.status === 'Rejected'
                                ? 'bg-rose-50 border-rose-200 text-rose-900 font-medium'
                                : step.status === 'RevisionRequested'
                                ? 'bg-amber-50 border-amber-200 text-amber-950 font-medium'
                                : 'bg-white border-[#E5E7EB] text-[#111827]'
                            }`}
                          >
                            {step.status === 'Rejected'
                              ? `Lý do từ chối: ${step.comment}`
                              : step.status === 'RevisionRequested'
                              ? `Lý do yêu cầu chỉnh sửa: ${step.comment}`
                              : step.comment}
                          </p>
                        )}
                      </div>
                    </div>
                  );
                })}
              </div>
            ) : (
              <p className="text-xs text-[#9CA3AF] bg-[#F8FAFC] border border-dashed border-[#E5E7EB] rounded-lg px-3.5 py-2.5">
                {group.emptyText}
              </p>
            )}
          </div>
        ))}
      </div>
    </div>
  );
};
