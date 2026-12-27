import React, { useCallback, useEffect, useRef, useState } from 'react';
import {
  Ban,
  Check,
  Clock,
  FileSpreadsheet,
  FileText,
  Layers,
  Loader2,
  Receipt,
  RefreshCw,
  RotateCcw,
} from 'lucide-react';
import { getWorkflowTimeline } from '../services/api';
import { contractService } from '../services/contractService';
import { pricingService } from '../services/pricingService';
import { paymentService } from '../services/paymentService';
import type { Contract } from '../types/contract';
import type { WorkflowEntityType, WorkflowTimelineDto } from '../types/workflow';

interface ContractWorkflowProgressPanelProps {
  contract: Contract;
  initialContractTimeline?: WorkflowTimelineDto | null;
}

interface WorkflowProcessItem {
  id: string;
  entityType: WorkflowEntityType;
  entityId: string;
  categoryLabel: string;
  code: string;
  subtitle?: string;
  timeline: WorkflowTimelineDto | null;
  error?: string | null;
}

function formatDateTime(value?: string | null): string {
  if (!value) return '—';
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return value;
  return date.toLocaleString('vi-VN', {
    hour: '2-digit',
    minute: '2-digit',
    day: '2-digit',
    month: '2-digit',
    year: '2-digit',
  });
}

function getInstanceMeta(status?: string | null): { label: string; badgeClass: string; dotClass: string } {
  switch ((status || '').toLowerCase()) {
    case 'approved':
      return {
        label: 'Đã phê duyệt',
        badgeClass: 'bg-emerald-50 text-emerald-700 border border-emerald-200',
        dotClass: 'bg-emerald-500',
      };
    case 'running':
      return {
        label: 'Đang trình duyệt',
        badgeClass: 'bg-blue-50 text-blue-700 border border-blue-200',
        dotClass: 'bg-blue-500',
      };
    case 'revisionrequested':
      return {
        label: 'Yêu cầu chỉnh sửa',
        badgeClass: 'bg-amber-50 text-amber-700 border border-amber-200',
        dotClass: 'bg-amber-500',
      };
    case 'rejected':
      return {
        label: 'Đã từ chối',
        badgeClass: 'bg-rose-50 text-rose-700 border border-rose-200',
        dotClass: 'bg-rose-500',
      };
    default:
      return {
        label: 'Chưa gửi duyệt',
        badgeClass: 'bg-slate-100 text-slate-600 border border-slate-200',
        dotClass: 'bg-slate-300',
      };
  }
}

function getStepBadge(status: string): {
  text: string;
  badgeClass: string;
  nodeClass: string;
  cardClass: string;
  icon: React.ReactNode;
} {
  switch ((status || '').toLowerCase()) {
    case 'approved':
      return {
        text: 'Đã duyệt',
        badgeClass: 'bg-emerald-50 text-[#16A34A] border border-emerald-200',
        nodeClass: 'bg-[#16A34A] text-white',
        cardClass: 'border-emerald-200 bg-emerald-50/20',
        icon: <Check className="w-3.5 h-3.5" />,
      };
    case 'revisionrequested':
      return {
        text: 'Yêu cầu chỉnh sửa',
        badgeClass: 'bg-amber-50 text-[#D97706] border border-amber-200',
        nodeClass: 'bg-[#D97706] text-white',
        cardClass: 'border-amber-200 bg-amber-50/30',
        icon: <RotateCcw className="w-3.5 h-3.5" />,
      };
    case 'rejected':
      return {
        text: 'Đã từ chối',
        badgeClass: 'bg-rose-50 text-[#DC2626] border border-rose-200',
        nodeClass: 'bg-[#DC2626] text-white',
        cardClass: 'border-rose-200 bg-rose-50/30',
        icon: <Ban className="w-3.5 h-3.5" />,
      };
    case 'pending':
    case 'waiting':
      return {
        text: 'Đang chờ duyệt',
        badgeClass: 'bg-amber-50 text-amber-700 border border-amber-200',
        nodeClass: 'bg-amber-100 text-amber-700 border border-amber-200',
        cardClass: 'border-slate-200 bg-white',
        icon: <Clock className="w-3.5 h-3.5" />,
      };
    default:
      return {
        text: status || 'Đã xử lý',
        badgeClass: 'bg-slate-100 text-slate-700 border border-slate-200',
        nodeClass: 'bg-slate-500 text-white',
        cardClass: 'border-slate-200 bg-slate-50/40',
        icon: <Check className="w-3.5 h-3.5" />,
      };
  }
}

function getCategoryIcon(entityType: WorkflowEntityType) {
  switch (entityType) {
    case 'Contract':
      return <FileText className="w-3.5 h-3.5 shrink-0" />;
    case 'Addendum':
      return <Layers className="w-3.5 h-3.5 shrink-0" />;
    case 'PriceList':
      return <FileSpreadsheet className="w-3.5 h-3.5 shrink-0" />;
    case 'PaymentStatement':
      return <Receipt className="w-3.5 h-3.5 shrink-0" />;
  }
}

export const ContractWorkflowProgressPanel: React.FC<ContractWorkflowProgressPanelProps> = ({
  contract,
  initialContractTimeline,
}) => {
  const [items, setItems] = useState<WorkflowProcessItem[]>([
    {
      id: `Contract:${contract.id}`,
      entityType: 'Contract',
      entityId: contract.id,
      categoryLabel: 'Hợp đồng',
      code: contract.code,
      timeline: initialContractTimeline ?? null,
    },
  ]);
  const [selectedId, setSelectedId] = useState<string>(`Contract:${contract.id}`);
  const [isLoading, setIsLoading] = useState(false);
  const initialTimelineRef = useRef<WorkflowTimelineDto | null>(initialContractTimeline ?? null);
  initialTimelineRef.current = initialContractTimeline ?? null;

  const loadAll = useCallback(async () => {
    const isUuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(
      contract.id,
    );
    if (!isUuid) return;

    setIsLoading(true);
    try {
      const [contractTlRes, addendaRes, priceListsRes, paymentsRes] = await Promise.allSettled([
        getWorkflowTimeline('Contract', contract.id),
        contractService.getAddenda(contract.id),
        pricingService.getByContract(contract.id),
        paymentService.getByContract(contract.id),
      ]);

      const rawList: Omit<WorkflowProcessItem, 'timeline' | 'error'>[] = [
        {
          id: `Contract:${contract.id}`,
          entityType: 'Contract',
          entityId: contract.id,
          categoryLabel: 'Hợp đồng',
          code: contract.code,
        },
      ];

      if (addendaRes.status === 'fulfilled') {
        for (const a of addendaRes.value ?? []) {
          rawList.push({
            id: `Addendum:${a.id}`,
            entityType: 'Addendum',
            entityId: a.id,
            categoryLabel: 'Phụ lục',
            code: a.code,
          });
        }
      }

      if (priceListsRes.status === 'fulfilled') {
        for (const pl of priceListsRes.value?.items ?? []) {
          rawList.push({
            id: `PriceList:${pl.id}`,
            entityType: 'PriceList',
            entityId: pl.id,
            categoryLabel: 'Bảng giá',
            code: pl.code,
            subtitle: pl.name || undefined,
          });
        }
      }

      if (paymentsRes.status === 'fulfilled') {
        for (const ps of paymentsRes.value ?? []) {
          rawList.push({
            id: `PaymentStatement:${ps.id}`,
            entityType: 'PaymentStatement',
            entityId: ps.id,
            categoryLabel: 'Thanh toán',
            code: ps.statementNumber,
            subtitle: ps.periodName || ps.periodCode || undefined,
          });
        }
      }

      const timelineResults = await Promise.allSettled(
        rawList.map((entry, idx) =>
          idx === 0 && contractTlRes.status === 'fulfilled'
            ? Promise.resolve(contractTlRes.value)
            : getWorkflowTimeline(entry.entityType, entry.entityId),
        ),
      );

      const hydrated: WorkflowProcessItem[] = rawList.map((entry, idx) => {
        const res = timelineResults[idx];
        if (res.status === 'fulfilled') {
          return { ...entry, timeline: res.value, error: null };
        }
        return {
          ...entry,
          timeline: idx === 0 ? initialTimelineRef.current : null,
          error:
            res.reason instanceof Error
              ? res.reason.message
              : 'Không thể tải tiến độ phê duyệt.',
        };
      });

      setItems(hydrated);
      setSelectedId((prev) => (hydrated.some((x) => x.id === prev) ? prev : hydrated[0].id));
    } finally {
      setIsLoading(false);
    }
  }, [contract.code, contract.id]);

  useEffect(() => {
    void loadAll();
  }, [loadAll]);

  const selected = items.find((i) => i.id === selectedId) ?? items[0];
  const selectedTimeline = selected?.timeline ?? null;
  const allSteps = selectedTimeline
    ? [
        ...selectedTimeline.completedSteps.map((s, idx) => ({
          key: s.stepInstanceId ?? `completed-${s.stepOrder}-${idx}`,
          stepOrder: s.stepOrder,
          stepName: s.stepName,
          status: s.status,
          actorName: s.approverFullName || s.approverUsername || '—',
          actedAt: s.actedAt ?? null,
        })),
        ...selectedTimeline.inProgressSteps.map((s, idx) => ({
          key: s.stepInstanceId ?? `inprogress-${s.stepOrder}-${idx}`,
          stepOrder: s.stepOrder,
          stepName: s.stepName,
          status: 'Pending',
          actorName: s.assigneeFullName || s.assigneeUsername || '—',
          actedAt: null,
        })),
        ...selectedTimeline.remainingSteps.map((s, idx) => ({
          key: s.stepInstanceId ?? s.stepDefinitionId ?? `remaining-${s.stepOrder}-${idx}`,
          stepOrder: s.stepOrder,
          stepName: s.stepName,
          status: 'Waiting',
          actorName: s.plannedAssigneeFullName || s.plannedAssigneeUsername || '—',
          actedAt: null,
        })),
      ].sort((a, b) => a.stepOrder - b.stepOrder)
    : [];
  const instanceMeta = getInstanceMeta(selectedTimeline?.instanceStatus);

  return (
    <div className="flex flex-col md:flex-row gap-5 py-1">
      {/* Cột trái: danh sách nút dọc chọn từng quy trình */}
      <aside className="w-full md:w-64 shrink-0 space-y-1.5 md:border-r md:border-slate-200 md:pr-4">
        <p className="px-1 pb-1 text-[11px] font-bold uppercase tracking-wider text-slate-500">
          Quy trình phê duyệt
        </p>

        <div className="flex flex-col gap-1.5">
          {items.map((item) => {
            const isActive = item.id === selected?.id;
            const meta = getInstanceMeta(item.timeline?.instanceStatus);
            return (
              <button
                key={item.id}
                type="button"
                onClick={() => setSelectedId(item.id)}
                className={`w-full text-left rounded-xl border px-3 py-2.5 transition-all ${
                  isActive
                    ? 'border-blue-300 bg-blue-50/80 text-blue-900 shadow-sm'
                    : 'border-slate-200 bg-white text-slate-700 hover:bg-slate-50'
                }`}
              >
                <div className="flex items-center justify-between gap-2">
                  <span
                    className={`inline-flex items-center gap-1.5 text-[11px] font-semibold ${
                      isActive ? 'text-blue-700' : 'text-slate-500'
                    }`}
                  >
                    {getCategoryIcon(item.entityType)}
                    <span>{item.categoryLabel}</span>
                  </span>
                  <span
                    className={`h-2 w-2 rounded-full shrink-0 ${meta.dotClass}`}
                    title={meta.label}
                  />
                </div>
                <p className="mt-1 truncate text-xs font-bold">{item.code}</p>
                {item.subtitle && (
                  <p className="truncate text-[11px] text-slate-500">{item.subtitle}</p>
                )}
              </button>
            );
          })}
        </div>

        {isLoading && items.length <= 1 && (
          <div className="flex items-center gap-1.5 px-2 pt-1 text-[11px] text-slate-500">
            <Loader2 className="w-3 h-3 animate-spin" />
            <span>Đang tải các quy trình...</span>
          </div>
        )}
      </aside>

      {/* Cột phải: tiến độ chỉ hiển thị các bước đã thực hiện */}
      <div className="flex-1 min-w-0 space-y-4">
        <div className="flex items-center justify-end gap-2">
          <span className={`px-3 py-1 rounded-full text-xs font-semibold ${instanceMeta.badgeClass}`}>
            {instanceMeta.label}
          </span>
          <button
            type="button"
            onClick={() => void loadAll()}
            disabled={isLoading}
            title="Làm mới tiến độ duyệt"
            className="p-1.5 rounded-lg border border-[#E5E7EB] text-[#4B5563] hover:bg-[#F3F4F6] disabled:opacity-50"
          >
            <RefreshCw className={`w-3.5 h-3.5 ${isLoading ? 'animate-spin' : ''}`} />
          </button>
        </div>

        {selected?.error ? (
          <div className="rounded-lg border border-rose-200 bg-rose-50 px-4 py-3 text-xs text-rose-700">
            {selected.error}
          </div>
        ) : isLoading && !selectedTimeline ? (
          <div className="flex items-center justify-center gap-2 rounded-xl border border-slate-200 bg-slate-50 py-10 text-xs text-slate-500">
            <Loader2 className="w-4 h-4 animate-spin text-blue-600" />
            <span>Đang tải tiến độ phê duyệt...</span>
          </div>
        ) : allSteps.length === 0 ? (
          <div className="rounded-xl border border-dashed border-slate-200 bg-slate-50 px-4 py-8 text-center text-xs text-slate-500">
            Chưa có bước nào trong quy trình.
          </div>
        ) : (
          <div className="space-y-2.5">
            {allSteps.map((step) => {
              const badge = getStepBadge(step.status);
              return (
                <div
                  key={step.key}
                  className={`rounded-xl border p-4 shadow-sm ${badge.cardClass}`}
                >
                  <div className="flex flex-wrap items-center justify-between gap-2">
                    <div className="flex items-center gap-2.5">
                      <span
                        className={`flex h-6 w-6 shrink-0 items-center justify-center rounded-full ${badge.nodeClass}`}
                      >
                        {badge.icon}
                      </span>
                      <span className="text-xs font-semibold text-[#111827]">
                        Bước {step.stepOrder}. {step.stepName}
                      </span>
                    </div>
                    <span className={`rounded-full px-2.5 py-0.5 text-[11px] font-semibold ${badge.badgeClass}`}>
                      {badge.text}
                    </span>
                  </div>

                  <p className="mt-2 pl-8 text-xs text-[#4B5563]">
                    Người thực hiện: <strong className="text-[#111827]">{step.actorName}</strong>
                    {step.actedAt ? ` • ${formatDateTime(step.actedAt)}` : ''}
                  </p>
                </div>
              );
            })}
          </div>
        )}
      </div>
    </div>
  );
};
