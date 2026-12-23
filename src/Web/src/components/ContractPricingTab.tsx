import React, { useCallback, useEffect, useState } from 'react';
import {
  AlertTriangle,
  CheckCircle2,
  CopyPlus,
  Edit3,
  History,
  Lock,
  Plus,
  Send,
  Trash2,
  X,
} from 'lucide-react';
import { Link } from 'react-router-dom';
import { pricingService } from '../services/pricingService';
import { ApiError, getWorkflowTimeline } from '../services/api';
import type {
  PriceItemRequest,
  PriceListDto,
  PriceListOverlapResult,
  PricingCatalogDto,
} from '../types/pricing';
import type { WorkflowTimelineDto } from '../types/workflow';
import { StatusBadge } from './StatusBadge';
import { WorkflowApprovalStepper } from './WorkflowApprovalStepper';

interface ContractPricingTabProps {
  contractId: string;
  contractCode: string;
  contractStatus: string;
  defaultValidFrom?: string;
  defaultValidTo?: string;
  onNotify?: (title: string, desc: string) => void;
}

const DEFAULT_CATEGORIES = ['Dịch vụ cảng', 'Vận tải', 'Kho bãi'];

export const ContractPricingTab: React.FC<ContractPricingTabProps> = ({
  contractId,
  contractCode,
  contractStatus,
  defaultValidFrom = '',
  defaultValidTo = '',
  onNotify,
}) => {
  const [priceLists, setPriceLists] = useState<PriceListDto[]>([]);
  const [catalog, setCatalog] = useState<PricingCatalogDto>({ categories: [], services: [], units: [] });
  const [statusFilter, setStatusFilter] = useState<string>('all');
  const [isLoading, setIsLoading] = useState(false);
  const [errorBanner, setErrorBanner] = useState<string | null>(null);
  const [workflowTimelines, setWorkflowTimelines] = useState<Record<string, WorkflowTimelineDto | null>>({});
  const [workflowErrors, setWorkflowErrors] = useState<Record<string, string>>({});

  // Version history state (TASK-73)
  const [selectedForVersions, setSelectedForVersions] = useState<PriceListDto | null>(null);
  const [versions, setVersions] = useState<PriceListDto[]>([]);
  const [versionsLoading, setVersionsLoading] = useState(false);

  // Create / Edit / NewVersion modal state
  const [modalMode, setModalMode] = useState<'create' | 'edit' | 'version' | null>(null);
  const [editingTarget, setEditingTarget] = useState<PriceListDto | null>(null);
  const [formName, setFormName] = useState('');
  const [formCategory, setFormCategory] = useState('PORT_HANDLING');
  const [formValidFrom, setFormValidFrom] = useState(defaultValidFrom);
  const [formValidTo, setFormValidTo] = useState(defaultValidTo);
  const [formItems, setFormItems] = useState<PriceItemRequest[]>([]);
  const [formError, setFormError] = useState<string | null>(null);
  const [formValidationErrors, setFormValidationErrors] = useState<string[]>([]);
  const [overlapWarning, setOverlapWarning] = useState<PriceListOverlapResult | null>(null);
  const [isSaving, setIsSaving] = useState(false);

  const isContractApproved = contractStatus === 'Approved' || contractStatus === 'Active';

  const loadData = useCallback(async () => {
    setIsLoading(true);
    setErrorBanner(null);
    try {
      const [cat, paged] = await Promise.all([
        pricingService.getCatalog(),
        pricingService.getByContract(contractId, statusFilter),
      ]);
      setCatalog(cat);
      setPriceLists(paged.items);
      setWorkflowErrors({});
      const workflowResults = await Promise.all(
        paged.items
          .filter((priceList) => ['Submitted', 'Approved', 'Rejected'].includes(priceList.statusName))
          .map(async (priceList) => {
            try {
              return [priceList.id, await getWorkflowTimeline('PriceList', priceList.id)] as const;
            } catch (workflowError) {
              setWorkflowErrors((current) => ({
                ...current,
                [priceList.id]: workflowError instanceof Error
                  ? workflowError.message
                  : 'Không thể tải tiến độ phê duyệt.',
              }));
              return [priceList.id, null] as const;
            }
          }),
      );
      setWorkflowTimelines(Object.fromEntries(workflowResults));
    } catch (err) {
      setErrorBanner(err instanceof Error ? err.message : 'Không thể tải danh sách bảng giá.');
    } finally {
      setIsLoading(false);
    }
  }, [contractId, statusFilter]);

  useEffect(() => {
    void loadData();
  }, [loadData]);

  // Live overlap check whenever modal dates or category change
  useEffect(() => {
    if (!modalMode || !formValidFrom || !formValidTo || !formCategory.trim()) {
      setOverlapWarning(null);
      return;
    }
    if (formValidFrom > formValidTo) {
      setOverlapWarning(null);
      return;
    }

    let cancelled = false;
    const timer = setTimeout(async () => {
      try {
        const res = await pricingService.checkOverlap({
          contractId,
          serviceCategory: formCategory,
          validFrom: formValidFrom,
          validTo: formValidTo,
          excludeId: modalMode !== 'create' ? editingTarget?.id : undefined,
        });
        if (!cancelled) {
          setOverlapWarning(res.hasOverlap ? res : null);
        }
      } catch {
        // Ignore transient overlap preview errors
      }
    }, 250);

    return () => {
      cancelled = true;
      clearTimeout(timer);
    };
  }, [modalMode, contractId, formCategory, formValidFrom, formValidTo, editingTarget]);

  const openCreateModal = () => {
    const firstSvc = catalog.services[0];
    const firstCat = catalog.categories[0];
    setModalMode('create');
    setEditingTarget(null);
    setFormName(`Bảng giá ${contractCode}`);
    setFormCategory(firstCat?.code ?? firstSvc?.serviceCategoryCode ?? 'PORT_HANDLING');
    setFormValidFrom(defaultValidFrom);
    setFormValidTo(defaultValidTo);
    setFormItems(
      firstSvc
        ? [{ serviceCode: firstSvc.code, unit: firstSvc.defaultUnit, unitPrice: firstSvc.defaultUnitPrice || 0 }]
        : [{ serviceCode: 'BX_CONT_20', unit: 'Container', unitPrice: 0 }],
    );
    setFormError(null);
    setFormValidationErrors([]);
    setOverlapWarning(null);
  };

  const openEditModal = (pl: PriceListDto) => {
    if (pl.isUsed) {
      setErrorBanner(
        `Bảng giá ${pl.code} (v${pl.version}) đã được sử dụng để lập bảng thanh toán — hãy tạo phiên bản mới (PRC-05).`,
      );
      return;
    }
    setModalMode('edit');
    setEditingTarget(pl);
    setFormName(pl.name);
    setFormCategory(pl.serviceCategory);
    setFormValidFrom(pl.validFrom);
    setFormValidTo(pl.validTo);
    setFormItems(
      pl.items.map((i) => ({
        serviceCode: i.serviceCode,
        unit: i.unit,
        unitPrice: i.unitPrice,
      })),
    );
    setFormError(null);
    setFormValidationErrors([]);
    setOverlapWarning(null);
  };

  const openNewVersionModal = (pl: PriceListDto) => {
    setModalMode('version');
    setEditingTarget(pl);
    setFormName(pl.name);
    setFormCategory(pl.serviceCategory);
    setFormValidFrom(pl.validFrom);
    setFormValidTo(pl.validTo);
    setFormItems(
      pl.items.map((i) => ({
        serviceCode: i.serviceCode,
        unit: i.unit,
        unitPrice: i.unitPrice,
      })),
    );
    setFormError(null);
    setFormValidationErrors([]);
    setOverlapWarning(null);
  };

  const handleOpenVersionHistory = async (pl: PriceListDto) => {
    setSelectedForVersions(pl);
    setVersionsLoading(true);
    try {
      const list = await pricingService.getVersions(pl.id);
      setVersions(list);
    } catch (err) {
      setErrorBanner(err instanceof Error ? err.message : 'Không thể tải lịch sử phiên bản.');
    } finally {
      setVersionsLoading(false);
    }
  };

  const handleAddRow = () => {
    const usedCodes = new Set(formItems.map((i) => i.serviceCode));
    const nextSvc = catalog.services.find((s) => !usedCodes.has(s.code)) ?? catalog.services[0];
    setFormItems((prev) => [
      ...prev,
      {
        serviceCode: nextSvc?.code ?? 'BX_CONT_20',
        unit: nextSvc?.defaultUnit ?? 'Container',
        unitPrice: nextSvc?.defaultUnitPrice ?? 0,
      },
    ]);
  };

  const handleRemoveRow = (index: number) => {
    setFormItems((prev) => prev.filter((_, i) => i !== index));
  };

  const handleSubmitModal = async (e: React.FormEvent) => {
    e.preventDefault();
    setFormError(null);
    setFormValidationErrors([]);
    setIsSaving(true);
    try {
      if (modalMode === 'create') {
        const created = await pricingService.create({
          contractId,
          name: formName,
          serviceCategory: formCategory,
          validFrom: formValidFrom,
          validTo: formValidTo,
          items: formItems,
        });
        onNotify?.('Tạo bảng giá thành công', `Đã tạo ${created.code} (v${created.version}).`);
      } else if (modalMode === 'edit' && editingTarget) {
        const updated = await pricingService.update(editingTarget.id, {
          name: formName,
          serviceCategory: formCategory,
          validFrom: formValidFrom,
          validTo: formValidTo,
          items: formItems,
        });
        onNotify?.('Cập nhật bảng giá thành công', `Đã cập nhật ${updated.code}.`);
      } else if (modalMode === 'version' && editingTarget) {
        const vNext = await pricingService.createNewVersion(editingTarget.id, {
          name: formName,
          validFrom: formValidFrom,
          validTo: formValidTo,
          items: formItems,
        });
        onNotify?.(
          'Tạo phiên bản mới thành công',
          `Đã sao chép sang ${vNext.code} (Phiên bản v${vNext.version}).`,
        );
      }

      setModalMode(null);
      await loadData();
      if (selectedForVersions && editingTarget) {
        await handleOpenVersionHistory(editingTarget);
      }
    } catch (err) {
      const msg = err instanceof ApiError || err instanceof Error ? err.message : 'Thao tác thất bại.';
      setFormError(msg);
      setFormValidationErrors(err instanceof ApiError
        ? Object.values(err.errors ?? {}).flat()
        : []);
    } finally {
      setIsSaving(false);
    }
  };

  const handleWorkflowAction = async (pl: PriceListDto) => {
    setErrorBanner(null);
    try {
      await pricingService.submit(pl.id);
      onNotify?.('Đã gửi duyệt bảng giá', `Bảng giá ${pl.code} đã chuyển sang trạng thái Chờ duyệt.`);
      await loadData();
    } catch (err) {
      if (err instanceof ApiError && err.status === 403) {
        setErrorBanner(`Bạn không có quyền gửi duyệt bảng giá ${pl.code}. ${err.message}`);
      } else if (err instanceof ApiError && err.status === 409) {
        setErrorBanner(`Bảng giá ${pl.code} đã thay đổi hoặc đang có quy trình xử lý. Tải lại danh sách trước khi thử lại. ${err.message}`);
      } else {
        setErrorBanner(err instanceof Error ? err.message : 'Không thể gửi duyệt bảng giá.');
      }
    }
  };

  const formatMoney = (value: number) => `${new Intl.NumberFormat('vi-VN').format(value)} đ`;

  return (
    <div className="space-y-5">
      <div className="flex flex-col sm:flex-row sm:items-center sm:justify-between gap-3">
        <div>
          <h3 className="text-sm font-bold text-[#111827]">
            Bảng giá &amp; Phiên bản theo hợp đồng {contractCode}
          </h3>
          <p className="text-xs text-[#4B5563] mt-0.5">
            Quản lý đơn giá dịch vụ, kiểm tra chồng hiệu lực và lịch sử phiên bản (PRC-01..06).
          </p>
        </div>

        <div className="flex items-center gap-2">
          <select
            aria-label="Lọc trạng thái bảng giá"
            value={statusFilter}
            onChange={(e) => setStatusFilter(e.target.value)}
            className="h-9 px-3 rounded-lg border border-[#E5E7EB] bg-white text-xs text-[#111827]"
          >
            <option value="all">Tất cả trạng thái</option>
            <option value="Draft">Bản nháp (Draft)</option>
            <option value="Submitted">Chờ duyệt (Submitted)</option>
            <option value="Approved">Đã duyệt (Approved)</option>
            <option value="Effective">Đang hiệu lực (Effective)</option>
            <option value="Superseded">Đã thay thế (Superseded)</option>
            <option value="Expired">Hết hạn (Expired)</option>
            <option value="Rejected">Từ chối (Rejected)</option>
          </select>

          <button
            type="button"
            disabled={!isContractApproved}
            onClick={openCreateModal}
            title={!isContractApproved ? 'Hợp đồng phải được duyệt (Approved/Active) mới tạo được bảng giá' : undefined}
            className="inline-flex items-center gap-1.5 h-9 px-3.5 rounded-lg bg-[#2563EB] hover:bg-blue-700 disabled:bg-slate-300 disabled:cursor-not-allowed text-white text-xs font-semibold shadow-sm transition-colors"
          >
            <Plus className="w-3.5 h-3.5" />
            <span>Tạo bảng giá</span>
          </button>
        </div>
      </div>

      {!isContractApproved && (
        <div className="p-3 rounded-lg bg-amber-50 border border-amber-200 text-xs text-amber-800 flex items-center gap-2">
          <AlertTriangle className="w-4 h-4 shrink-0" />
          <span>
            Hợp đồng đang ở trạng thái <strong>{contractStatus}</strong>. Chỉ hợp đồng đã phê duyệt (Approved/Active) mới được lập bảng giá (PRC-01).
          </span>
        </div>
      )}

      {errorBanner && (
        <div className="p-3 rounded-lg bg-rose-50 border border-rose-200 text-xs text-rose-700 flex items-center justify-between gap-2">
          <span>{errorBanner}</span>
          <button type="button" onClick={() => setErrorBanner(null)} className="p-0.5 hover:text-rose-900">
            <X className="w-3.5 h-3.5" />
          </button>
        </div>
      )}

      {isLoading ? (
        <div className="py-10 text-center text-xs text-[#6B7280]">Đang tải danh sách bảng giá...</div>
      ) : priceLists.length === 0 ? (
        <div className="py-10 text-center border border-dashed border-[#E5E7EB] rounded-xl bg-[#F8FAFC]">
          <p className="text-xs font-semibold text-[#111827]">Chưa có bảng giá nào cho hợp đồng này</p>
          <p className="text-[11px] text-[#6B7280] mt-1">
            Nhấn &ldquo;Tạo bảng giá&rdquo; để khai báo danh mục dịch vụ và đơn giá.
          </p>
        </div>
      ) : (
        <div className="space-y-3">
          {priceLists.map((pl) => {
            const canEditStatus =
              pl.statusName === 'Draft' ||
              pl.statusName === 'Rejected';
            return (
              <div
                key={pl.id}
                className="border border-[#E5E7EB] rounded-xl bg-white p-4 space-y-3 shadow-sm"
              >
                <div className="flex flex-col md:flex-row md:items-center md:justify-between gap-3">
                  <div className="space-y-1">
                    <div className="flex flex-wrap items-center gap-2">
                      <span className="font-mono text-xs font-bold text-[#1E3A8A]">{pl.code}</span>
                      <span className="px-2 py-0.5 rounded bg-[#EFF6FF] text-[#2563EB] text-[10px] font-bold border border-[#DBEAFE]">
                        v{pl.version}
                      </span>
                      <StatusBadge status={pl.statusName} />
                      {pl.isUsed && (
                        <span className="inline-flex items-center gap-1 px-2 py-0.5 rounded bg-amber-50 text-amber-800 border border-amber-200 text-[10px] font-semibold">
                          <Lock className="w-3 h-3" />
                          Đã sử dụng
                        </span>
                      )}
                    </div>
                    <p className="text-xs font-semibold text-[#111827]">{pl.name}</p>
                    <p className="text-[11px] text-[#4B5563]">
                      Nhóm: <strong>{pl.serviceCategory}</strong> • Hiệu lực:{' '}
                      <strong>{pl.validFrom}</strong> → <strong>{pl.validTo}</strong>
                    </p>
                  </div>

                  <div className="flex flex-wrap items-center gap-2">
                    <button
                      type="button"
                      onClick={() => void handleOpenVersionHistory(pl)}
                      className="inline-flex items-center gap-1.5 px-2.5 py-1.5 rounded-lg border border-[#E5E7EB] hover:bg-[#F3F4F6] text-xs font-medium text-[#374151]"
                    >
                      <History className="w-3.5 h-3.5" />
                      <span>Lịch sử phiên bản</span>
                    </button>

                    <button
                      type="button"
                      onClick={() => openNewVersionModal(pl)}
                      className="inline-flex items-center gap-1.5 px-2.5 py-1.5 rounded-lg border border-[#DBEAFE] bg-[#EFF6FF] hover:bg-blue-100 text-xs font-semibold text-[#1E3A8A]"
                    >
                      <CopyPlus className="w-3.5 h-3.5" />
                      <span>Tạo phiên bản mới</span>
                    </button>

                    {(canEditStatus || pl.isUsed) && (
                      <button
                        type="button"
                        onClick={() => openEditModal(pl)}
                        title={
                          pl.isUsed
                            ? 'Bảng giá đã sử dụng để lập bảng thanh toán — hãy tạo phiên bản mới (PRC-05)'
                            : undefined
                        }
                        className={`inline-flex items-center gap-1 px-2.5 py-1.5 rounded-lg border text-xs font-medium ${
                          pl.isUsed
                            ? 'border-amber-200 bg-amber-50 hover:bg-amber-100 text-amber-800'
                            : 'border-[#E5E7EB] hover:bg-[#F3F4F6] text-[#111827]'
                        }`}
                      >
                        {pl.isUsed ? <Lock className="w-3.5 h-3.5" /> : <Edit3 className="w-3.5 h-3.5" />}
                        <span>Sửa</span>
                      </button>
                    )}

                    {canEditStatus && (
                      <button
                        type="button"
                        onClick={() => void handleWorkflowAction(pl)}
                        className="inline-flex items-center gap-1 px-2.5 py-1.5 rounded-lg bg-[#2563EB] hover:bg-blue-700 text-white text-xs font-semibold"
                      >
                        <Send className="w-3.5 h-3.5" />
                        <span>Gửi duyệt</span>
                      </button>
                    )}

                    {pl.statusName === 'Submitted' && (
                      <span className="text-[11px] text-slate-500">Chờ xử lý trong hộp thư phê duyệt</span>
                    )}
                  </div>
                </div>

                {pl.statusName === 'Rejected' && pl.rejectionReason && (
                  <div className="rounded-lg border border-rose-200 bg-rose-50 p-2.5 text-xs text-rose-800">
                    <strong>Lý do cần chỉnh sửa:</strong> {pl.rejectionReason}
                  </div>
                )}

                {['Submitted', 'Approved', 'Rejected'].includes(pl.statusName) && (
                  <div className="space-y-2 border-t border-slate-100 pt-3">
                    <WorkflowApprovalStepper
                      timeline={workflowTimelines[pl.id] ?? null}
                      isLoading={isLoading}
                      error={workflowErrors[pl.id] ?? null}
                      fallbackReason={pl.rejectionReason}
                      variant="stepper"
                    />
                    {workflowTimelines[pl.id]?.workflowInstanceId &&
                      workflowTimelines[pl.id]?.inProgressSteps[0]?.stepInstanceId && (
                        <Link
                          to={`/approvals/PriceList/${pl.id}?${new URLSearchParams({
                            workflowInstanceId: workflowTimelines[pl.id]!.workflowInstanceId!,
                            stepInstanceId: workflowTimelines[pl.id]!.inProgressSteps[0].stepInstanceId!,
                            contractId,
                          }).toString()}`}
                          className="inline-flex rounded-lg border border-blue-200 bg-blue-50 px-3 py-1.5 text-xs font-semibold text-blue-800 hover:bg-blue-100"
                        >
                          Mở trang duyệt
                        </Link>
                      )}
                  </div>
                )}

                {pl.isUsed && (
                  <div className="p-2.5 rounded-lg bg-amber-50 border border-amber-200 text-[11px] text-amber-900 flex items-center gap-2">
                    <Lock className="w-3.5 h-3.5 shrink-0" />
                    <span>
                      Bảng giá đã được dùng để lập bảng thanh toán — không thể chỉnh sửa trực tiếp, <strong>hãy tạo phiên bản mới</strong> (PRC-05).
                    </span>
                  </div>
                )}

                {pl.items.length > 0 && (
                  <div className="overflow-x-auto border border-[#E5E7EB] rounded-lg">
                    <table className="w-full text-left border-collapse text-xs">
                      <thead className="bg-[#F8FAFC] text-[11px] text-[#4B5563]">
                        <tr>
                          <th className="py-2 px-3 border-b border-[#E5E7EB]">Mã dịch vụ</th>
                          <th className="py-2 px-3 border-b border-[#E5E7EB]">Tên dịch vụ</th>
                          <th className="py-2 px-3 border-b border-[#E5E7EB]">Đơn vị tính</th>
                          <th className="py-2 px-3 border-b border-[#E5E7EB] text-right">Đơn giá</th>
                        </tr>
                      </thead>
                      <tbody className="divide-y divide-[#E5E7EB]">
                        {pl.items.map((item) => (
                          <tr key={item.id}>
                            <td className="py-2 px-3 font-mono font-semibold text-[#1E3A8A]">{item.serviceCode}</td>
                            <td className="py-2 px-3 text-[#111827]">{item.serviceName}</td>
                            <td className="py-2 px-3 text-[#4B5563]">{item.unit}</td>
                            <td className="py-2 px-3 text-right font-semibold text-[#111827]">
                              {formatMoney(item.unitPrice)}
                            </td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                )}
              </div>
            );
          })}
        </div>
      )}

      {/* Version History Panel (TASK-73) */}
      {selectedForVersions && (
        <div className="border border-[#DBEAFE] rounded-xl bg-[#F8FAFC] p-4 space-y-3">
          <div className="flex items-center justify-between">
            <div className="flex items-center gap-2">
              <History className="w-4 h-4 text-[#2563EB]" />
              <h4 className="text-xs font-bold text-[#1E3A8A]">
                Lịch sử phiên bản — {selectedForVersions.name}
              </h4>
            </div>
            <button
              type="button"
              onClick={() => setSelectedForVersions(null)}
              className="p-1 text-[#6B7280] hover:text-[#111827]"
            >
              <X className="w-4 h-4" />
            </button>
          </div>

          {versionsLoading ? (
            <p className="text-xs text-[#6B7280]">Đang tải lịch sử phiên bản...</p>
          ) : (
            <div className="overflow-x-auto bg-white border border-[#E5E7EB] rounded-lg">
              <table className="w-full text-left border-collapse text-xs">
                <thead className="bg-[#F8FAFC] text-[11px] text-[#4B5563]">
                  <tr>
                    <th className="py-2 px-3 border-b border-[#E5E7EB]">Phiên bản</th>
                    <th className="py-2 px-3 border-b border-[#E5E7EB]">Mã bảng giá</th>
                    <th className="py-2 px-3 border-b border-[#E5E7EB]">Hiệu lực</th>
                    <th className="py-2 px-3 border-b border-[#E5E7EB]">Trạng thái</th>
                    <th className="py-2 px-3 border-b border-[#E5E7EB]">Sử dụng</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-[#E5E7EB]">
                  {versions.map((v) => (
                    <tr key={v.id}>
                      <td className="py-2 px-3 font-bold text-[#1E3A8A]">v{v.version}</td>
                      <td className="py-2 px-3 font-mono">{v.code}</td>
                      <td className="py-2 px-3">
                        {v.validFrom} → {v.validTo}
                      </td>
                      <td className="py-2 px-3">
                        <StatusBadge status={v.statusName} />
                      </td>
                      <td className="py-2 px-3">
                        {v.isUsed ? (
                          <span className="text-[11px] text-amber-700 font-semibold">Đã dùng</span>
                        ) : (
                          <span className="text-[11px] text-[#6B7280]">Chưa dùng</span>
                        )}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </div>
      )}

      {/* Modal Create / Edit / New Version */}
      {modalMode && (
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-slate-900/40 backdrop-blur-sm p-4">
          <form
            onSubmit={(e) => void handleSubmitModal(e)}
            className="bg-white rounded-xl max-w-2xl w-full p-6 shadow-2xl border border-[#E5E7EB] space-y-4 max-h-[90vh] overflow-y-auto"
          >
            <div className="flex items-center justify-between">
              <h3 className="text-sm font-bold text-[#111827]">
                {modalMode === 'create'
                  ? 'Tạo bảng giá mới'
                  : modalMode === 'edit'
                    ? `Chỉnh sửa bảng giá ${editingTarget?.code}`
                    : `Tạo phiên bản mới từ ${editingTarget?.code} (v${editingTarget?.version})`}
              </h3>
              <button
                type="button"
                onClick={() => setModalMode(null)}
                className="p-1 rounded text-[#9CA3AF] hover:text-[#111827]"
              >
                <X className="w-4 h-4" />
              </button>
            </div>

            {formError && (
              <div role="alert" className="p-3 rounded-lg bg-rose-50 border border-rose-200 text-xs text-rose-700 space-y-1">
                <p>{formError}</p>
                {formValidationErrors.length > 0 && (
                  <ul className="list-disc space-y-0.5 pl-5">
                    {formValidationErrors.map((validationError, index) => <li key={`${index}-${validationError}`}>{validationError}</li>)}
                  </ul>
                )}
              </div>
            )}

            {overlapWarning?.hasOverlap && (
              <div className="p-3 rounded-lg bg-amber-50 border border-amber-300 text-xs text-amber-900 flex items-start gap-2">
                <AlertTriangle className="w-4 h-4 text-amber-600 shrink-0 mt-0.5" />
                <div>
                  <p className="font-semibold">Cảnh báo chồng thời gian hiệu lực (PRC-03)</p>
                  <p className="mt-0.5">{overlapWarning.message}</p>
                </div>
              </div>
            )}

            <div className="grid grid-cols-1 sm:grid-cols-2 gap-3 text-xs">
              <div>
                <label className="block font-semibold text-[#4B5563] mb-1">Tên bảng giá *</label>
                <input
                  type="text"
                  required
                  value={formName}
                  onChange={(e) => setFormName(e.target.value)}
                  className="w-full h-9 px-3 rounded-lg border border-[#E5E7EB]"
                />
              </div>

              <div>
                <label className="block font-semibold text-[#4B5563] mb-1">Nhóm dịch vụ *</label>
                <select
                  value={formCategory}
                  onChange={(e) => setFormCategory(e.target.value)}
                  disabled={modalMode === 'version'}
                  className="w-full h-9 px-3 rounded-lg border border-[#E5E7EB] bg-white disabled:bg-slate-100"
                >
                  {(catalog.categories.length > 0
                    ? catalog.categories.map((c) => ({ code: c.code, name: c.name }))
                    : DEFAULT_CATEGORIES.map((c) => ({ code: c, name: c }))
                  ).map((c) => (
                    <option key={c.code} value={c.code}>
                      {c.name}
                    </option>
                  ))}
                </select>
              </div>

              <div>
                <label className="block font-semibold text-[#4B5563] mb-1">Hiệu lực từ ngày *</label>
                <input
                  type="date"
                  required
                  value={formValidFrom}
                  onChange={(e) => setFormValidFrom(e.target.value)}
                  className="w-full h-9 px-3 rounded-lg border border-[#E5E7EB]"
                />
              </div>

              <div>
                <label className="block font-semibold text-[#4B5563] mb-1">Hiệu lực đến ngày *</label>
                <input
                  type="date"
                  required
                  value={formValidTo}
                  onChange={(e) => setFormValidTo(e.target.value)}
                  className="w-full h-9 px-3 rounded-lg border border-[#E5E7EB]"
                />
              </div>
            </div>

            <div className="space-y-2">
              <div className="flex items-center justify-between">
                <span className="text-xs font-bold text-[#111827]">Dòng giá dịch vụ</span>
                <button
                  type="button"
                  onClick={handleAddRow}
                  className="inline-flex items-center gap-1 px-2.5 py-1 rounded-lg bg-[#EFF6FF] text-[#2563EB] text-xs font-semibold hover:bg-blue-100"
                >
                  <Plus className="w-3.5 h-3.5" />
                  <span>Thêm dòng</span>
                </button>
              </div>

              <div className="space-y-2">
                {formItems.map((row, idx) => (
                  <div
                    key={idx}
                    className="grid grid-cols-12 gap-2 items-center bg-[#F8FAFC] p-2.5 rounded-lg border border-[#E5E7EB]"
                  >
                    <div className="col-span-5">
                      <select
                        value={row.serviceCode}
                        onChange={(e) => {
                          const svc = catalog.services.find((s) => s.code === e.target.value);
                          setFormItems((prev) =>
                            prev.map((item, i) =>
                              i === idx
                                ? {
                                    ...item,
                                    serviceCode: e.target.value,
                                    unit: svc?.defaultUnit ?? item.unit,
                                  }
                                : item,
                            ),
                          );
                        }}
                        className="w-full h-8 px-2 rounded border border-[#E5E7EB] bg-white text-xs"
                      >
                        {catalog.services.map((s) => (
                          <option key={s.code} value={s.code}>
                            {s.code} — {s.name}
                          </option>
                        ))}
                      </select>
                    </div>

                    <div className="col-span-3">
                      <select
                        value={row.unit ?? ''}
                        onChange={(e) =>
                          setFormItems((prev) =>
                            prev.map((item, i) => (i === idx ? { ...item, unit: e.target.value } : item)),
                          )
                        }
                        className="w-full h-8 px-2 rounded border border-[#E5E7EB] bg-white text-xs"
                      >
                        {catalog.units.map((u) => (
                          <option key={u.code} value={u.name}>
                            {u.name}
                          </option>
                        ))}
                      </select>
                    </div>

                    <div className="col-span-3">
                      <input
                        type="number"
                        min={0}
                        step="1000"
                        value={row.unitPrice}
                        onChange={(e) =>
                          setFormItems((prev) =>
                            prev.map((item, i) =>
                              i === idx ? { ...item, unitPrice: Number(e.target.value) } : item,
                            ),
                          )
                        }
                        className="w-full h-8 px-2 rounded border border-[#E5E7EB] bg-white text-xs text-right"
                      />
                    </div>

                    <div className="col-span-1 flex justify-end">
                      <button
                        type="button"
                        onClick={() => handleRemoveRow(idx)}
                        className="p-1 text-[#9CA3AF] hover:text-[#DC2626] disabled:opacity-30"
                        title="Xóa dòng"
                      >
                        <Trash2 className="w-3.5 h-3.5" />
                      </button>
                    </div>
                  </div>
                ))}
              </div>
            </div>

            <div className="flex items-center justify-end gap-2 pt-2 border-t border-[#E5E7EB]">
              <button
                type="button"
                onClick={() => setModalMode(null)}
                className="px-3.5 py-2 text-xs font-semibold text-[#4B5563] hover:bg-[#F3F4F6] rounded-lg"
              >
                Đóng
              </button>
              <button
                type="submit"
                disabled={isSaving}
                className="inline-flex items-center gap-1.5 px-4 py-2 text-xs font-semibold text-white bg-[#2563EB] hover:bg-blue-700 disabled:opacity-50 rounded-lg shadow-sm"
              >
                <CheckCircle2 className="w-3.5 h-3.5" />
                <span>{isSaving ? 'Đang lưu...' : 'Lưu bảng giá'}</span>
              </button>
            </div>
          </form>
        </div>
      )}
    </div>
  );
};
