import React, { useEffect, useRef, useState } from 'react';
import {
  AlertCircle,
  Calendar,
  FilePlus2,
  FileUp,
  GitCompareArrows,
  Loader2,
  Paperclip,
  Pencil,
  Plus,
  Send,
  Trash2,
  X,
} from 'lucide-react';
import type {
  AddendumChangeType,
  Attachment,
  Contract,
  ContractAddendum,
  CreateAddendumPriceItemPayload,
  EffectiveContractTermsDto,
} from '../types/contract';
import { ApiError } from '../services/api';
import { useAuth } from '../auth/AuthContext';
import { annotationService } from '../services/annotationService';
import { DocumentAnnotationModal } from './DocumentAnnotationModal';
import { DocumentCompareModal } from './DocumentCompareModal';
import { UploadNewVersionModal } from './UploadNewVersionModal';
import { RichTextEditor, stripHtmlText } from './RichTextEditor';
import { contractService, mapAttachmentResponseToAttachment } from '../services/contractService';
import { StatusBadge } from './StatusBadge';

interface ContractAddendaTabProps {
  contract: Contract;
  onNotify?: (type: 'success' | 'error' | 'info', message: string) => void;
}

const CHANGE_TYPE_META: Record<
  AddendumChangeType,
  { label: string; hint: string; badgeClass: string }
> = {
  PriceChange: {
    label: 'Đổi đơn giá',
    hint: 'Điều chỉnh đơn giá dịch vụ hoặc bảng giá áp dụng từ ngày hiệu lực.',
    badgeClass: 'bg-amber-50 text-amber-700 border-amber-200',
  },
  ExtendTerm: {
    label: 'Gia hạn thời hạn',
    hint: 'Gia hạn ngày kết thúc hiệu lực hợp đồng sang mốc thời gian mới.',
    badgeClass: 'bg-blue-50 text-blue-700 border-blue-200',
  },
  PaymentTerms: {
    label: 'Đổi điều khoản thanh toán',
    hint: 'Cập nhật chu kỳ, thời hạn hoặc phương thức thanh toán mới.',
    badgeClass: 'bg-purple-50 text-purple-700 border-purple-200',
  },
  AddService: {
    label: 'Bổ sung dịch vụ',
    hint: 'Bổ sung hạng mục dịch vụ hoặc tuyến vận chuyển mới vào hợp đồng.',
    badgeClass: 'bg-emerald-50 text-emerald-700 border-emerald-200',
  },
};

interface ApiErrorBannerState {
  message: string;
  details: string[];
}

function parseApiError(error: unknown, fallbackMessage: string): ApiErrorBannerState {
  if (error instanceof ApiError) {
    const fieldErrors = error.errors ? Object.values(error.errors).flat() : [];
    const details = Array.from(
      new Set([...error.missingConditions, ...fieldErrors].filter((x) => x.trim().length > 0)),
    );
    return {
      message: error.message || fallbackMessage,
      details,
    };
  }
  if (error instanceof Error) {
    return { message: error.message || fallbackMessage, details: [] };
  }
  return { message: fallbackMessage, details: [] };
}

export const ContractAddendaTab: React.FC<ContractAddendaTabProps> = ({
  contract,
  onNotify,
}) => {
  const [addenda, setAddenda] = useState<ContractAddendum[]>([]);
  const [effectiveTerms, setEffectiveTerms] = useState<EffectiveContractTermsDto | null>(null);
  const [isLoading, setIsLoading] = useState(true);
  const [loadError, setLoadError] = useState<string>('');

  const [isFormOpen, setIsFormOpen] = useState(false);
  const [editingAddendum, setEditingAddendum] = useState<ContractAddendum | null>(null);
  const [deletingAddendum, setDeletingAddendum] = useState<ContractAddendum | null>(null);
  const [isDeleting, setIsDeleting] = useState(false);
  const [deletingFileId, setDeletingFileId] = useState<string | null>(null);
  const [changeType, setChangeType] = useState<AddendumChangeType>('PriceChange');
  const [effectiveFrom, setEffectiveFrom] = useState<string>(contract.effectiveFrom || '');
  const [newEffectiveTo, setNewEffectiveTo] = useState<string>('');
  const [newPaymentTerms, setNewPaymentTerms] = useState<string>('');
  const [description, setDescription] = useState<string>('');
  const [priceItems, setPriceItems] = useState<CreateAddendumPriceItemPayload[]>([]);

  const [isSubmitting, setIsSubmitting] = useState(false);
  const [submittingAddendumId, setSubmittingAddendumId] = useState<string | null>(null);
  const { user } = useAuth();
  const [attachmentsByAddendum, setAttachmentsByAddendum] = useState<Record<string, Attachment[]>>({});
  const [annotationCountsByAddendum, setAnnotationCountsByAddendum] = useState<Record<string, Record<string, number>>>({});
  const [previewTarget, setPreviewTarget] = useState<{ addendumId: string; file: Attachment } | null>(null);
  const [attachmentDetailAddendum, setAttachmentDetailAddendum] = useState<ContractAddendum | null>(null);
  const [uploadVersionTarget, setUploadVersionTarget] = useState<{ addendumId: string; file: Attachment } | null>(null);
  const [compareTarget, setCompareTarget] = useState<{ addendumId: string; oldFile: Attachment; newFile: Attachment } | null>(null);
  const [uploadingAddendumId, setUploadingAddendumId] = useState<string | null>(null);
  const [pendingFiles, setPendingFiles] = useState<File[]>([]);
  const fileInputRef = useRef<HTMLInputElement | null>(null);
  const pendingFileInputRef = useRef<HTMLInputElement | null>(null);
  const uploadTargetIdRef = useRef<string | null>(null);
  const [formApiError, setFormApiError] = useState<ApiErrorBannerState | null>(null);
  const [actionApiError, setActionApiError] = useState<ApiErrorBannerState | null>(null);

  const canCreateAddendum =
    contract.status === 'Approved' || contract.status === 'Active';

  const loadAddenda = async () => {
    setIsLoading(true);
    setLoadError('');
    try {
      const [items, terms] = await Promise.all([
        contractService.getAddenda(contract.id),
        contractService.getEffectiveTerms(contract.id).catch(() => null),
      ]);
      setAddenda(items);
      setEffectiveTerms(terms);
      const [attachmentEntries, countEntries] = await Promise.all([
        Promise.all(
          items.map(async (item) => {
            try {
              const files = await contractService.getAddendumAttachments(contract.id, item.id);
              return [item.id, files] as const;
            } catch {
              return [item.id, []] as const;
            }
          }),
        ),
        Promise.all(
          items.map(async (item) => {
            try {
              const counts = await annotationService.getOpenCounts(contract.id, item.id);
              return [item.id, counts] as const;
            } catch {
              return [item.id, {}] as const;
            }
          }),
        ),
      ]);
      setAttachmentsByAddendum(Object.fromEntries(attachmentEntries));
      setAnnotationCountsByAddendum(Object.fromEntries(countEntries));
    } catch (error) {
      const parsed = parseApiError(error, 'Không thể tải danh sách phụ lục hợp đồng.');
      setLoadError(parsed.message);
    } finally {
      setIsLoading(false);
    }
  };

  const triggerAttachmentUpload = (addendumId: string) => {
    uploadTargetIdRef.current = addendumId;
    if (fileInputRef.current) {
      fileInputRef.current.value = '';
      fileInputRef.current.click();
    }
  };

  const handleAttachmentFileSelected = async (e: React.ChangeEvent<HTMLInputElement>) => {
    const file = e.target.files?.[0];
    const targetAddendumId = uploadTargetIdRef.current;
    e.target.value = '';
    if (!file || !targetAddendumId) return;

    setActionApiError(null);
    setUploadingAddendumId(targetAddendumId);
    try {
      const existingCount = attachmentsByAddendum[targetAddendumId]?.length ?? 0;
      const uploaded = await contractService.uploadAddendumAttachment(
        contract.id,
        targetAddendumId,
        file,
        existingCount === 0,
      );
      const mapped = mapAttachmentResponseToAttachment(uploaded);
      setAttachmentsByAddendum((prev) => ({
        ...prev,
        [targetAddendumId]: [mapped, ...(prev[targetAddendumId] ?? [])],
      }));
      onNotify?.('success', `Đã đính kèm tệp "${file.name}" cho phụ lục.`);
    } catch (error) {
      const parsed = parseApiError(error, 'Không thể tải tệp đính kèm cho phụ lục (chỉ hỗ trợ PDF, JPEG, PNG tối đa 10 MB).');
      setActionApiError(parsed);
      onNotify?.('error', parsed.message);
    } finally {
      setUploadingAddendumId(null);
      uploadTargetIdRef.current = null;
    }
  };

  const handleOpenPreview = (addendumId: string, file: Attachment) => {
    setPreviewTarget({ addendumId, file });
  };

  const handleDeleteAttachmentFile = async (addendumId: string, file: Attachment) => {
    setFormApiError(null);
    setActionApiError(null);
    setDeletingFileId(file.id);
    try {
      await contractService.deleteAttachment(contract.id, file.id, addendumId);
      setAttachmentsByAddendum((prev) => {
        const current = prev[addendumId] ?? [];
        const remaining = current
          .filter((f) => f.id !== file.id)
          .map((f) =>
            file.previousAttachmentId && f.id === file.previousAttachmentId
              ? { ...f, isSuperseded: false, isMainDocument: file.isMainDocument || f.isMainDocument }
              : f,
          );
        return { ...prev, [addendumId]: remaining };
      });
      onNotify?.('success', `Đã xóa tệp "${file.fileName}".`);
    } catch (error) {
      const parsed = parseApiError(error, 'Không thể xóa tệp đính kèm.');
      setFormApiError(parsed);
      onNotify?.('error', parsed.message);
    } finally {
      setDeletingFileId(null);
    }
  };

  useEffect(() => {
    void loadAddenda();
  }, [contract.id]);

  const resetForm = () => {
    setEditingAddendum(null);
    setChangeType('PriceChange');
    setEffectiveFrom(contract.effectiveFrom || '');
    setNewEffectiveTo('');
    setNewPaymentTerms('');
    setDescription('');
    setPendingFiles([]);
    setPriceItems([]);
    setFormApiError(null);
  };

  const handleOpenForm = () => {
    if (!canCreateAddendum) return;
    resetForm();
    setIsFormOpen(true);
  };

  const handleOpenEditForm = (item: ContractAddendum) => {
    if (item.status !== 'Draft' && item.status !== 'RevisionRequested') return;
    setEditingAddendum(item);
    setChangeType(item.changeType);
    setEffectiveFrom(item.effectiveFrom || '');
    setNewEffectiveTo(item.newEffectiveTo || '');
    setNewPaymentTerms(item.newPaymentTerms || '');
    setDescription(item.description || '');
    setFormApiError(null);
    setIsFormOpen(true);
  };

  const handleChangeType = (nextType: AddendumChangeType) => {
    setChangeType(nextType);
    setFormApiError(null);
    if (nextType !== 'ExtendTerm') {
      setNewEffectiveTo('');
    }
    if (nextType !== 'PaymentTerms') {
      setNewPaymentTerms('');
    }
    if (nextType !== 'PriceChange') {
      setPriceItems([]);
    }
  };

  const handleSubmitForm = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!canCreateAddendum) return;
    setFormApiError(null);

    if (
      (changeType === 'PriceChange' || changeType === 'AddService') &&
      !stripHtmlText(description)
    ) {
      setFormApiError({
        message: 'Vui lòng nhập mô tả chi tiết thay đổi.',
        details: [],
      });
      return;
    }

    setIsSubmitting(true);

    const cleanedPriceItems =
      changeType === 'PriceChange'
        ? priceItems
            .filter((p) => p.serviceCode.trim().length > 0)
            .map((p) => ({
              serviceCode: p.serviceCode.trim().toUpperCase(),
              serviceName: p.serviceName?.trim() || undefined,
              unit: p.unit?.trim() || undefined,
              newUnitPrice: Number(p.newUnitPrice) || 0,
            }))
        : undefined;

    const payload = {
      changeType,
      effectiveFrom,
      newEffectiveTo: changeType === 'ExtendTerm' ? newEffectiveTo : undefined,
      newPaymentTerms: changeType === 'PaymentTerms' ? newPaymentTerms : undefined,
      description,
      priceItems: cleanedPriceItems,
    };

    try {
      if (editingAddendum) {
        const updated = await contractService.updateAddendum(contract.id, editingAddendum.id, payload);
        setAddenda((prev) => prev.map((item) => (item.id === updated.id ? updated : item)));
        setIsFormOpen(false);
        resetForm();
        onNotify?.('success', `Đã cập nhật phụ lục ${updated.code} thành công.`);
        void contractService.getEffectiveTerms(contract.id).then(setEffectiveTerms).catch(() => {});
      } else {
        const created = await contractService.createAddendum(contract.id, payload);
        setAddenda((prev) => [created, ...prev]);

        const uploadedAttachments: Attachment[] = [];
        const failedFiles: string[] = [];
        for (let idx = 0; idx < pendingFiles.length; idx += 1) {
          const file = pendingFiles[idx];
          try {
            const uploaded = await contractService.uploadAddendumAttachment(
              contract.id,
              created.id,
              file,
              idx === 0,
            );
            uploadedAttachments.push(mapAttachmentResponseToAttachment(uploaded));
          } catch {
            failedFiles.push(file.name);
          }
        }

        if (uploadedAttachments.length > 0) {
          setAttachmentsByAddendum((prev) => ({
            ...prev,
            [created.id]: uploadedAttachments,
          }));
        }

        setIsFormOpen(false);
        resetForm();
        void contractService.getEffectiveTerms(contract.id).then(setEffectiveTerms).catch(() => {});

        if (failedFiles.length > 0) {
          const msg = `Đã tạo phụ lục ${created.code}, nhưng tải thất bại ${failedFiles.length} tệp (${failedFiles.join(', ')}). Vui lòng mở Chỉnh sửa để tải lại (chỉ hỗ trợ PDF, PNG, JPG tối đa 10 MB).`;
          setActionApiError({ message: msg, details: [] });
          onNotify?.('error', msg);
        } else if (uploadedAttachments.length > 0) {
          onNotify?.(
            'success',
            `Đã tạo phụ lục ${created.code} và đính kèm ${uploadedAttachments.length} tệp thành công.`,
          );
        } else {
          onNotify?.('success', `Đã tạo phụ lục ${created.code} thành công.`);
        }
      }
    } catch (error) {
      setFormApiError(
        parseApiError(
          error,
          editingAddendum
            ? 'Không thể cập nhật phụ lục. Vui lòng kiểm tra lại dữ liệu.'
            : 'Không thể tạo phụ lục. Vui lòng kiểm tra lại dữ liệu.',
        ),
      );
    } finally {
      setIsSubmitting(false);
    }
  };

  const handleConfirmDelete = async () => {
    if (!deletingAddendum) return;
    setActionApiError(null);
    setIsDeleting(true);
    try {
      await contractService.deleteAddendum(contract.id, deletingAddendum.id);
      setAddenda((prev) => prev.filter((item) => item.id !== deletingAddendum.id));
      if (editingAddendum?.id === deletingAddendum.id) {
        setIsFormOpen(false);
        resetForm();
      }
      onNotify?.('success', `Đã xóa phụ lục ${deletingAddendum.code}.`);
      setDeletingAddendum(null);
    } catch (error) {
      setActionApiError(parseApiError(error, `Không thể xóa phụ lục ${deletingAddendum.code}.`));
      setDeletingAddendum(null);
    } finally {
      setIsDeleting(false);
    }
  };

  const handleSubmitAddendum = async (addendum: ContractAddendum) => {
    setActionApiError(null);
    setSubmittingAddendumId(addendum.id);
    try {
      const updated = await contractService.submitAddendum(contract.id, addendum.id);
      setAddenda((prev) =>
        prev.map((item) => (item.id === addendum.id ? updated : item)),
      );
      onNotify?.('success', `Đã gửi duyệt phụ lục ${updated.code}.`);
    } catch (error) {
      setActionApiError(
        parseApiError(error, `Không thể gửi duyệt phụ lục ${addendum.code}.`),
      );
    } finally {
      setSubmittingAddendumId(null);
    }
  };

  return (
    <div className="space-y-5">
      {/* Hidden file input kept mounted even while table is hidden during editing */}
      <input
        ref={fileInputRef}
        type="file"
        accept=".pdf,.jpg,.jpeg,.png"
        onChange={(e) => void handleAttachmentFileSelected(e)}
        className="hidden"
      />

      {/* Header Bar */}
      <div className="flex flex-col sm:flex-row sm:items-center justify-between gap-3">
        <div>
          <h3 className="text-sm font-bold text-[#111827]">
            Phụ lục hợp đồng ({addenda.length})
          </h3>
          <p className="text-xs text-[#4B5563] mt-0.5">
            {editingAddendum
              ? `Đang chỉnh sửa phụ lục ${editingAddendum.code}`
              : 'Theo dõi danh sách phụ lục, trạng thái phê duyệt và ngày hiệu lực điều chỉnh.'}
          </p>
        </div>

        {!editingAddendum && (
          <span
            title={canCreateAddendum ? 'Tạo phụ lục mới' : 'Chỉ tạo được phụ lục khi hợp đồng ở trạng thái Đã phê duyệt (Approved) hoặc Đang hiệu lực (Active).'}
            className="self-start sm:self-auto"
          >
            <button
              type="button"
              onClick={handleOpenForm}
              disabled={!canCreateAddendum}
              className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg bg-[#2563EB] text-white text-xs font-semibold shadow-sm hover:bg-blue-700 transition-colors disabled:cursor-not-allowed disabled:bg-slate-300 disabled:text-slate-500 disabled:shadow-none disabled:hover:bg-slate-300"
            >
              <Plus className="w-3.5 h-3.5" />
              <span>Tạo phụ lục mới</span>
            </button>
          </span>
        )}
      </div>

      {/* Action-level API Error Banner (e.g., submit addendum 422) */}
      {actionApiError && (
        <div className="rounded-xl bg-red-50 border border-red-200 p-4 text-xs text-red-700 space-y-1.5">
          <div className="flex items-start justify-between gap-2">
            <div className="flex items-center gap-2 font-semibold text-red-800">
              <AlertCircle className="w-4 h-4 text-red-600 shrink-0" />
              <span>{actionApiError.message}</span>
            </div>
            <button
              type="button"
              onClick={() => setActionApiError(null)}
              className="text-red-500 hover:text-red-700"
            >
              <X className="w-4 h-4" />
            </button>
          </div>
          {actionApiError.details.length > 0 && (
            <ul className="list-disc list-inside pl-6 space-y-0.5 text-red-700">
              {actionApiError.details.map((detail, idx) => (
                <li key={idx}>{detail}</li>
              ))}
            </ul>
          )}
        </div>
      )}

      {/* Create / Edit Addendum Form */}
      {isFormOpen && (
        <form
          onSubmit={handleSubmitForm}
          className="rounded-xl border border-blue-200 bg-[#F8FAFC] p-5 space-y-4 shadow-sm"
        >
          <div className="flex items-center justify-between border-b border-[#E5E7EB] pb-3">
            <div>
              <h4 className="text-sm font-bold text-[#111827]">
                {editingAddendum
                  ? `Chỉnh sửa phụ lục ${editingAddendum.code}`
                  : 'Tạo phụ lục hợp đồng'}
              </h4>
              <p className="text-xs text-[#4B5563]">
                {editingAddendum
                  ? 'Cập nhật thông tin phụ lục hoặc tải thêm bản scan đính kèm trước khi gửi duyệt.'
                  : 'Chọn loại thay đổi và nhập thông tin hiệu lực tương ứng.'}
              </p>
            </div>
            <button
              type="button"
              onClick={() => {
                setIsFormOpen(false);
                resetForm();
              }}
              className="p-1 rounded-md text-[#6B7280] hover:text-[#111827] hover:bg-white"
            >
              <X className="w-4 h-4" />
            </button>
          </div>

          {/* API Validation Error Banner */}
          {formApiError && (
            <div className="rounded-lg bg-red-50 border border-red-200 p-3.5 text-xs text-red-700 space-y-1.5">
              <div className="flex items-center gap-2 font-semibold text-red-800">
                <AlertCircle className="w-4 h-4 text-red-600 shrink-0" />
                <span>{formApiError.message}</span>
              </div>
              {formApiError.details.length > 0 && (
                <ul className="list-disc list-inside pl-6 space-y-0.5">
                  {formApiError.details.map((item, index) => (
                    <li key={index}>{item}</li>
                  ))}
                </ul>
              )}
            </div>
          )}

          {/* ChangeType Selector */}
          <div className="space-y-2">
            <label className="block text-xs font-semibold text-[#111827]">
              Loại thay đổi <span className="text-red-500">*</span>
            </label>
            <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-4 gap-2.5">
              {(Object.keys(CHANGE_TYPE_META) as AddendumChangeType[]).map((type) => {
                const meta = CHANGE_TYPE_META[type];
                const isSelected = changeType === type;
                return (
                  <button
                    key={type}
                    type="button"
                    onClick={() => handleChangeType(type)}
                    className={`text-left p-3 rounded-lg border transition-all ${
                      isSelected
                        ? 'border-[#2563EB] bg-blue-50/70 ring-1 ring-[#2563EB]'
                        : 'border-[#E5E7EB] bg-white hover:border-[#CBD5E1]'
                    }`}
                  >
                    <div className="text-xs font-bold text-[#111827]">{meta.label}</div>
                    <div className="text-[11px] text-[#4B5563] mt-1 leading-snug">
                      {meta.hint}
                    </div>
                  </button>
                );
              })}
            </div>
          </div>

          {/* Dynamic Fields per ChangeType */}
          <div className="grid grid-cols-1 sm:grid-cols-2 gap-4">
            <div>
              <label className="block text-xs font-semibold text-[#111827] mb-1.5">
                Ngày bắt đầu hiệu lực <span className="text-red-500">*</span>
              </label>
              <input
                type="date"
                required
                value={effectiveFrom}
                onChange={(e) => setEffectiveFrom(e.target.value)}
                className="w-full rounded-lg border border-[#D1D5DB] bg-white px-3 py-2 text-xs text-[#111827] focus:border-[#2563EB] focus:outline-none"
              />
            </div>

            {changeType === 'ExtendTerm' && (
              <div>
                <label className="block text-xs font-semibold text-[#111827] mb-1.5">
                  Ngày hết hạn mới <span className="text-red-500">*</span>
                </label>
                <input
                  type="date"
                  required
                  value={newEffectiveTo}
                  onChange={(e) => setNewEffectiveTo(e.target.value)}
                  className="w-full rounded-lg border border-[#D1D5DB] bg-white px-3 py-2 text-xs text-[#111827] focus:border-[#2563EB] focus:outline-none"
                />
              </div>
            )}
          </div>

          {changeType === 'PaymentTerms' && (
            <div>
              <label className="block text-xs font-semibold text-[#111827] mb-1.5">
                Điều khoản thanh toán mới <span className="text-red-500">*</span>
              </label>
              <textarea
                rows={3}
                required
                value={newPaymentTerms}
                onChange={(e) => setNewPaymentTerms(e.target.value)}
                placeholder="Ví dụ: Thanh toán theo kỳ 30 ngày kể từ ngày xuất hóa đơn..."
                className="w-full rounded-lg border border-[#D1D5DB] bg-white px-3 py-2 text-xs text-[#111827] focus:border-[#2563EB] focus:outline-none"
              />
            </div>
          )}

          {changeType === 'PriceChange' && (
            <div className="rounded-lg border border-amber-200 bg-amber-50/40 p-3.5 space-y-2.5">
              <div className="flex items-center justify-between gap-2">
                <div>
                  <h5 className="text-xs font-bold text-[#111827]">
                    Đơn giá dịch vụ điều chỉnh (áp dụng tự động vào Bảng giá khi có hiệu lực)
                  </h5>
                  <p className="text-[11px] text-[#4B5563]">
                    Nhập mã dịch vụ và đơn giá mới để tự động tạo phiên bản bảng giá từ ngày hiệu lực phụ lục.
                  </p>
                </div>
                <button
                  type="button"
                  onClick={() =>
                    setPriceItems((prev) => [
                      ...prev,
                      { serviceCode: '', serviceName: '', unit: '', newUnitPrice: 0 },
                    ])
                  }
                  className="inline-flex items-center gap-1 px-2.5 py-1 rounded-md border border-amber-300 bg-white text-[11px] font-semibold text-amber-800 hover:bg-amber-50"
                >
                  <Plus className="w-3 h-3" />
                  <span>Thêm dòng giá</span>
                </button>
              </div>

              {priceItems.length > 0 && (
                <div className="space-y-2">
                  {priceItems.map((row, idx) => (
                    <div key={idx} className="grid grid-cols-12 gap-2 items-center">
                      <input
                        type="text"
                        placeholder="Mã DV (VD: CONT)"
                        value={row.serviceCode}
                        onChange={(e) =>
                          setPriceItems((prev) =>
                            prev.map((item, i) =>
                              i === idx ? { ...item, serviceCode: e.target.value } : item,
                            ),
                          )
                        }
                        className="col-span-3 rounded border border-[#D1D5DB] bg-white px-2 py-1.5 text-xs"
                      />
                      <input
                        type="text"
                        placeholder="Tên dịch vụ"
                        value={row.serviceName || ''}
                        onChange={(e) =>
                          setPriceItems((prev) =>
                            prev.map((item, i) =>
                              i === idx ? { ...item, serviceName: e.target.value } : item,
                            ),
                          )
                        }
                        className="col-span-4 rounded border border-[#D1D5DB] bg-white px-2 py-1.5 text-xs"
                      />
                      <input
                        type="text"
                        placeholder="ĐVT"
                        value={row.unit || ''}
                        onChange={(e) =>
                          setPriceItems((prev) =>
                            prev.map((item, i) => (i === idx ? { ...item, unit: e.target.value } : item)),
                          )
                        }
                        className="col-span-2 rounded border border-[#D1D5DB] bg-white px-2 py-1.5 text-xs"
                      />
                      <input
                        type="number"
                        min={0}
                        step={1000}
                        placeholder="Đơn giá mới"
                        value={row.newUnitPrice}
                        onChange={(e) =>
                          setPriceItems((prev) =>
                            prev.map((item, i) =>
                              i === idx ? { ...item, newUnitPrice: Number(e.target.value) } : item,
                            ),
                          )
                        }
                        className="col-span-2 rounded border border-[#D1D5DB] bg-white px-2 py-1.5 text-xs text-right"
                      />
                      <button
                        type="button"
                        onClick={() =>
                          setPriceItems((prev) => prev.filter((_, i) => i !== idx))
                        }
                        className="col-span-1 p-1 text-rose-600 hover:bg-rose-50 rounded justify-self-center"
                        title="Xóa dòng"
                      >
                        <X className="w-3.5 h-3.5" />
                      </button>
                    </div>
                  ))}
                </div>
              )}
            </div>
          )}

          <div>
            <label className="block text-xs font-semibold text-[#111827] mb-1.5">
              Mô tả chi tiết thay đổi{' '}
              {(changeType === 'PriceChange' || changeType === 'AddService') && (
                <span className="text-red-500">*</span>
              )}
            </label>
            <RichTextEditor
              value={description}
              onChange={setDescription}
              maxLength={1000}
              minHeight={140}
              placeholder={
                changeType === 'PriceChange'
                  ? 'Nhập chi tiết điều chỉnh đơn giá...'
                  : changeType === 'AddService'
                    ? 'Nhập danh mục dịch vụ bổ sung...'
                    : 'Ghi chú bổ sung cho phụ lục (nếu có)...'
              }
            />
          </div>

          {!editingAddendum && (
            <div className="space-y-2">
              <label className="block text-xs font-semibold text-[#111827]">
                Tệp đính kèm
              </label>
              <input
                ref={pendingFileInputRef}
                type="file"
                multiple
                accept=".pdf,.png,.jpg,.jpeg"
                className="hidden"
                onChange={(e) => {
                  const picked = e.target.files ? Array.from(e.target.files) : [];
                  e.target.value = '';
                  if (picked.length === 0) return;
                  setPendingFiles((prev) => [...prev, ...picked]);
                }}
              />
              <button
                type="button"
                onClick={() => pendingFileInputRef.current?.click()}
                className="w-full rounded-lg border-2 border-dashed border-blue-200 bg-blue-50/40 px-4 py-4 text-center hover:border-blue-400 hover:bg-blue-50/70 transition-colors"
              >
                <Paperclip className="mx-auto mb-1.5 h-5 w-5 text-blue-600" />
                <p className="text-xs font-semibold text-slate-800">
                  Bấm để chọn tệp đính kèm cho phụ lục
                </p>
                <p className="mt-0.5 text-[11px] text-slate-500">
                  Hỗ trợ PDF, PNG, JPG (tối đa 10 MB mỗi tệp)
                </p>
              </button>

              {pendingFiles.length > 0 && (
                <div className="space-y-1.5">
                  {pendingFiles.map((file, idx) => (
                    <div
                      key={`${file.name}-${file.lastModified}-${idx}`}
                      className="flex items-center justify-between gap-2 rounded-lg border border-slate-200 bg-white px-3 py-2"
                    >
                      <div className="min-w-0">
                        <p className="truncate text-xs font-medium text-slate-900">
                          {file.name}
                        </p>
                        <p className="text-[11px] text-slate-500">
                          {(file.size / (1024 * 1024)).toFixed(2)} MB
                        </p>
                      </div>
                      <button
                        type="button"
                        onClick={() =>
                          setPendingFiles((prev) => prev.filter((_, i) => i !== idx))
                        }
                        className="inline-flex items-center gap-1 rounded-md border border-red-200 bg-white px-2 py-1 text-[11px] font-semibold text-red-600 hover:bg-red-50"
                        title="Bỏ tệp này"
                      >
                        <Trash2 className="h-3 w-3" />
                        <span>Xóa</span>
                      </button>
                    </div>
                  ))}
                </div>
              )}
            </div>
          )}

          {editingAddendum && (() => {
            const allFiles = attachmentsByAddendum[editingAddendum.id] ?? [];
            const v1Files = allFiles.filter((f) => (f.version ?? 1) <= 1);
            const v2PlusFiles = allFiles.filter((f) => (f.version ?? 1) >= 2);
            const latestActiveV1 = v1Files.find((f) => !f.isSuperseded) ?? v1Files[0];
            const latestActiveV2 = v2PlusFiles.find((f) => !f.isSuperseded);
            const replaceTarget = latestActiveV2 ?? latestActiveV1;
            const nextVersionLabel = (replaceTarget?.version ?? 1) + 1;

            return (
              <div className="space-y-3">
                {/* Section 1: Original v1 files */}
                <div className="rounded-lg border border-slate-200 bg-slate-50 p-3.5 space-y-2.5">
                  <div className="flex flex-wrap items-center justify-between gap-2">
                    <p className="text-xs font-bold text-slate-800">
                      Tệp phiên bản gốc
                    </p>
                    {v1Files.length === 0 && (
                      <button
                        type="button"
                        disabled={uploadingAddendumId === editingAddendum.id}
                        onClick={() => triggerAttachmentUpload(editingAddendum.id)}
                        className="inline-flex items-center gap-1.5 rounded-lg border border-[#D1D5DB] bg-white px-3 py-1.5 text-xs font-semibold text-[#374151] hover:bg-[#F3F4F6] disabled:opacity-60"
                      >
                        {uploadingAddendumId === editingAddendum.id ? (
                          <Loader2 className="w-3.5 h-3.5 animate-spin" />
                        ) : (
                          <Paperclip className="w-3.5 h-3.5" />
                        )}
                        <span>Đính kèm tệp</span>
                      </button>
                    )}
                  </div>
                  {v1Files.length > 0 && (
                    <div className="flex flex-wrap gap-2 pt-0.5">
                      {v1Files.map((file) => {
                        const openCount = annotationCountsByAddendum[editingAddendum.id]?.[file.id] ?? 0;
                        return (
                          <div
                            key={file.id}
                            className="inline-flex items-center gap-1.5 rounded-lg border border-slate-200 bg-white px-2.5 py-1.5"
                          >
                            <span className="rounded bg-slate-200 px-1.5 py-0.5 text-[10px] font-bold text-slate-700">
                              v{file.version ?? 1}
                            </span>
                            <button
                              type="button"
                              onClick={() => handleOpenPreview(editingAddendum.id, file)}
                              className="max-w-[220px] truncate text-xs font-medium text-[#2563EB] hover:underline"
                            >
                              {file.fileName}
                            </button>
                            {openCount > 0 && (
                              <span className="rounded-full bg-amber-100 px-1.5 py-0.5 text-[10px] font-semibold text-amber-800">
                                {openCount} ghi chú
                              </span>
                            )}
                          </div>
                        );
                      })}
                    </div>
                  )}
                </div>

                {/* Section 2: Updated v2+ files */}
                {v1Files.length > 0 && (
                  <div className="rounded-lg border border-blue-200 bg-white p-3.5 space-y-2.5">
                    <div className="flex flex-wrap items-center justify-between gap-2">
                      <p className="text-xs font-bold text-[#111827]">
                        Phiên bản cập nhật
                      </p>
                      <div className="flex flex-wrap items-center gap-2">
                        {replaceTarget && (
                          <button
                            type="button"
                            onClick={() => setUploadVersionTarget({ addendumId: editingAddendum.id, file: replaceTarget })}
                            className="inline-flex items-center gap-1.5 rounded-lg border border-amber-300 bg-amber-50 px-3 py-1.5 text-xs font-semibold text-amber-900 hover:bg-amber-100"
                          >
                            <FileUp className="w-3.5 h-3.5" />
                            <span>Tải bản mới (v{nextVersionLabel})</span>
                          </button>
                        )}
                        {v2PlusFiles.length > 0 && (
                          <button
                            type="button"
                            disabled={uploadingAddendumId === editingAddendum.id}
                            onClick={() => triggerAttachmentUpload(editingAddendum.id)}
                            className="inline-flex items-center gap-1.5 rounded-lg border border-[#D1D5DB] bg-white px-3 py-1.5 text-xs font-semibold text-[#374151] hover:bg-[#F3F4F6] disabled:opacity-60"
                          >
                            {uploadingAddendumId === editingAddendum.id ? (
                              <Loader2 className="w-3.5 h-3.5 animate-spin" />
                            ) : (
                              <Paperclip className="w-3.5 h-3.5" />
                            )}
                            <span>Đính kèm thêm</span>
                          </button>
                        )}
                      </div>
                    </div>
                    {v2PlusFiles.length === 0 ? (
                      <div className="rounded-md border border-dashed border-slate-200 bg-slate-50 px-3 py-2 text-[11px] text-slate-500">
                        Chưa có tệp cập nhật.
                      </div>
                    ) : (
                      <div className="space-y-1.5">
                        {v2PlusFiles.map((file) => {
                          const previousFile = file.previousAttachmentId
                            ? allFiles.find((f) => f.id === file.previousAttachmentId)
                            : undefined;
                          const canDeleteFile = !file.isSuperseded;
                          return (
                            <div
                              key={file.id}
                              className={`flex flex-wrap items-center justify-between gap-2 rounded-lg border px-3 py-2 ${
                                file.isSuperseded
                                  ? 'border-slate-200 bg-slate-50 opacity-70'
                                  : 'border-blue-100 bg-blue-50/40'
                              }`}
                            >
                              <div className="min-w-0">
                                <div className="flex flex-wrap items-center gap-1.5">
                                  <span
                                    className={`rounded px-1.5 py-0.5 text-[10px] font-bold ${
                                      file.isSuperseded
                                        ? 'bg-slate-200 text-slate-600'
                                        : 'bg-blue-600 text-white'
                                    }`}
                                  >
                                    v{file.version ?? 2}
                                  </span>
                                  <button
                                    type="button"
                                    onClick={() => handleOpenPreview(editingAddendum.id, file)}
                                    className="max-w-[260px] truncate text-xs font-semibold text-[#2563EB] hover:underline"
                                  >
                                    {file.fileName}
                                  </button>
                                  {file.isSuperseded && (
                                    <span className="rounded-full bg-slate-200 px-2 py-0.5 text-[10px] font-semibold text-slate-600">
                                      Bản cũ
                                    </span>
                                  )}
                                </div>
                                {file.changeNote && (
                                  <p className="mt-0.5 text-[11px] text-emerald-700">
                                    <strong>Đã cập nhật:</strong> {file.changeNote}
                                  </p>
                                )}
                              </div>
                              <div className="flex items-center gap-1.5">
                                {previousFile && (
                                  <button
                                    type="button"
                                    onClick={() =>
                                      setCompareTarget({
                                        addendumId: editingAddendum.id,
                                        oldFile: previousFile,
                                        newFile: file,
                                      })
                                    }
                                    className="inline-flex items-center gap-1 rounded-md border border-emerald-200 bg-emerald-50 px-2 py-1 text-[11px] font-semibold text-emerald-800 hover:bg-emerald-100"
                                  >
                                    <GitCompareArrows className="w-3 h-3" />
                                    <span>So sánh v{previousFile.version ?? 1}</span>
                                  </button>
                                )}
                                {canDeleteFile && (
                                  <button
                                    type="button"
                                    disabled={deletingFileId === file.id}
                                    onClick={() => void handleDeleteAttachmentFile(editingAddendum.id, file)}
                                    title="Xóa tệp phiên bản mới"
                                    className="inline-flex items-center gap-1 rounded-md border border-red-200 bg-white px-2 py-1 text-[11px] font-semibold text-red-600 hover:bg-red-50 disabled:opacity-60"
                                  >
                                    {deletingFileId === file.id ? (
                                      <Loader2 className="w-3 h-3 animate-spin" />
                                    ) : (
                                      <Trash2 className="w-3 h-3" />
                                    )}
                                    <span>Xóa</span>
                                  </button>
                                )}
                              </div>
                            </div>
                          );
                        })}
                      </div>
                    )}
                  </div>
                )}
              </div>
            );
          })()}

          <div className="flex items-center justify-end gap-2.5 pt-2">
            <button
              type="button"
              onClick={() => {
                setIsFormOpen(false);
                resetForm();
              }}
              className="px-3.5 py-2 rounded-lg border border-[#D1D5DB] bg-white text-xs font-semibold text-[#374151] hover:bg-gray-50"
            >
              Hủy
            </button>
            <button
              type="submit"
              disabled={isSubmitting}
              className="inline-flex items-center gap-1.5 px-4 py-2 rounded-lg bg-[#2563EB] text-white text-xs font-semibold hover:bg-blue-700 disabled:opacity-60"
            >
              {isSubmitting && <Loader2 className="w-3.5 h-3.5 animate-spin" />}
              <span>{editingAddendum ? 'Lưu thay đổi' : 'Lưu phụ lục'}</span>
            </button>
          </div>
        </form>
      )}

      {/* Effective Terms Summary (TASK-107) */}
      {effectiveTerms && effectiveTerms.appliedAddendumCodes.length > 0 && (
        <div className="rounded-xl border border-emerald-200 bg-emerald-50/60 p-4 text-xs text-emerald-950 space-y-1">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <span className="font-bold">
              Điều khoản hiệu lực tổng hợp (đã áp dụng {effectiveTerms.appliedAddendumCodes.length} phụ lục)
            </span>
            <span className="font-mono text-[11px] font-semibold">
              Hạn hiệu lực: {effectiveTerms.effectiveFrom} → {effectiveTerms.effectiveTo}
            </span>
          </div>
          {effectiveTerms.paymentTerms && (
            <p className="text-[11px] text-emerald-900">
              Điều khoản thanh toán hiện hành: <strong>{effectiveTerms.paymentTerms}</strong>
            </p>
          )}
        </div>
      )}

      {/* Addenda List (hidden while editing a specific addendum) */}
      {!editingAddendum && (isLoading ? (
        <div className="py-10 flex items-center justify-center gap-2 text-xs text-[#4B5563]">
          <Loader2 className="w-4 h-4 animate-spin text-[#2563EB]" />
          <span>Đang tải danh sách phụ lục...</span>
        </div>
      ) : loadError ? (
        <div className="rounded-lg bg-red-50 border border-red-200 p-4 text-xs text-red-700 flex items-center justify-between gap-3">
          <span>{loadError}</span>
          <button
            type="button"
            onClick={() => void loadAddenda()}
            className="px-3 py-1.5 rounded-md bg-white border border-red-200 font-semibold hover:bg-red-100"
          >
            Thử lại
          </button>
        </div>
      ) : addenda.length === 0 ? (
        <div className="py-10 text-center space-y-2 border border-dashed border-[#E5E7EB] rounded-xl bg-[#F8FAFC]">
          <FilePlus2 className="w-9 h-9 text-[#9CA3AF] mx-auto" />
          <p className="text-sm font-semibold text-[#111827]">Chưa có phụ lục nào</p>
          <p className="text-xs text-[#4B5563] max-w-md mx-auto">
            Hợp đồng chưa phát sinh phụ lục gia hạn, thay đổi đơn giá hay bổ sung dịch vụ.
          </p>
        </div>
      ) : (
        <div className="overflow-x-auto border border-[#E5E7EB] rounded-xl bg-white">
          <table className="w-full text-left border-collapse">
            <thead>
              <tr className="bg-[#F8FAFC] border-b border-[#E5E7EB] text-[11px] font-bold text-[#4B5563] uppercase tracking-wider">
                <th className="py-3 px-4">Mã phụ lục</th>
                <th className="py-3 px-4">Loại thay đổi</th>
                <th className="py-3 px-4">Ngày hiệu lực</th>
                <th className="py-3 px-4">Nội dung / Điều khoản</th>
                <th className="py-3 px-4">Tệp đính kèm</th>
                <th className="py-3 px-4">Trạng thái</th>
                <th className="py-3 px-4 text-right">Thao tác</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-[#E5E7EB] text-xs">
              {addenda.map((item) => {
                const meta = CHANGE_TYPE_META[item.changeType];
                const canSubmit =
                  item.status === 'Draft' || item.status === 'RevisionRequested';
                const files = attachmentsByAddendum[item.id] ?? [];

                return (
                  <tr key={item.id} className="hover:bg-[#F8FAFC] transition-colors">
                    <td className="py-3.5 px-4 font-mono font-semibold text-[#111827] whitespace-nowrap">
                      {item.code}
                    </td>
                    <td className="py-3.5 px-4 whitespace-nowrap">
                      <span
                        className={`inline-flex items-center px-2.5 py-0.5 rounded-full text-[11px] font-semibold border ${meta.badgeClass}`}
                      >
                        {meta.label}
                      </span>
                    </td>
                    <td className="py-3.5 px-4 text-[#374151] whitespace-nowrap">
                      <div className="flex items-center gap-1.5">
                        <Calendar className="w-3.5 h-3.5 text-[#6B7280]" />
                        <span>{item.effectiveFrom}</span>
                        {item.newEffectiveTo && (
                          <span className="text-[#2563EB] font-medium">
                            → {item.newEffectiveTo}
                          </span>
                        )}
                      </div>
                    </td>
                    <td className="py-3.5 px-4 text-[#374151] max-w-xs">
                      {item.newPaymentTerms ? (
                        <div className="space-y-0.5">
                          <div className="font-medium text-[#111827] line-clamp-2">
                            {item.newPaymentTerms}
                          </div>
                          {item.description && (
                            <div className="text-[11px] text-[#6B7280] line-clamp-1">
                              {stripHtmlText(item.description)}
                            </div>
                          )}
                        </div>
                      ) : (
                        <div className="space-y-1">
                          <span className="line-clamp-2">
                            {item.description ? stripHtmlText(item.description) || '—' : '—'}
                          </span>
                          {item.priceItems && item.priceItems.length > 0 && (
                            <div className="flex flex-wrap gap-1">
                              {item.priceItems.map((pi) => (
                                <span
                                  key={pi.serviceCode}
                                  className="px-1.5 py-0.5 rounded bg-amber-50 border border-amber-200 text-[10px] font-mono text-amber-900"
                                >
                                  {pi.serviceCode}: {new Intl.NumberFormat('vi-VN').format(pi.newUnitPrice)}đ
                                </span>
                              ))}
                            </div>
                          )}
                        </div>
                      )}
                    </td>
                    <td className="py-3.5 px-4 whitespace-nowrap">
                      {files.length > 0 ? (() => {
                        const totalOpenNotes = Object.values(annotationCountsByAddendum[item.id] ?? {}).reduce(
                          (sum, count) => sum + count,
                          0,
                        );
                        return (
                          <div className="inline-flex items-center gap-1.5">
                            <button
                              type="button"
                              onClick={() => setAttachmentDetailAddendum(item)}
                              className="inline-flex items-center gap-1.5 rounded-lg border border-blue-200 bg-blue-50 px-2.5 py-1 text-[11px] font-semibold text-blue-700 hover:bg-blue-100 transition-colors"
                            >
                              <Paperclip className="w-3 h-3" />
                              <span>Xem chi tiết ({files.length})</span>
                            </button>
                            {totalOpenNotes > 0 && (
                              <span
                                title={`${totalOpenNotes} ghi chú cần sửa`}
                                className="inline-flex rounded-full bg-amber-100 px-2 py-0.5 text-[10px] font-semibold text-amber-800"
                              >
                                {totalOpenNotes} ghi chú
                              </span>
                            )}
                          </div>
                        );
                      })() : (
                        <span className="inline-flex items-center gap-1 px-2 py-0.5 rounded-full text-[10px] font-semibold bg-amber-50 text-amber-800 border border-amber-200">
                          Chưa có tệp
                        </span>
                      )}
                    </td>
                    <td className="py-3.5 px-4 whitespace-nowrap">
                      <div className="flex flex-col gap-1 items-start">
                        <StatusBadge status={item.status} />
                        {item.isApplied && (
                          <span className="text-[10px] font-semibold text-emerald-700">
                            Đã áp dụng vào HĐ
                          </span>
                        )}
                      </div>
                    </td>
                    <td className="py-3.5 px-4 text-right whitespace-nowrap">
                      {canSubmit ? (
                        <div className="inline-flex items-center gap-1.5">
                          <button
                            type="button"
                            disabled={submittingAddendumId === item.id || isDeleting}
                            onClick={() => handleOpenEditForm(item)}
                            title="Chỉnh sửa nội dung và tệp đính kèm của phụ lục"
                            className="inline-flex items-center gap-1 px-2.5 py-1.5 rounded-lg border border-[#D1D5DB] bg-white text-[#374151] text-[11px] font-semibold hover:bg-[#F3F4F6] disabled:opacity-60"
                          >
                            <Pencil className="w-3 h-3" />
                            <span>Chỉnh sửa</span>
                          </button>
                          {item.status === 'Draft' && (
                            <button
                              type="button"
                              disabled={submittingAddendumId === item.id || isDeleting}
                              onClick={() => setDeletingAddendum(item)}
                              title="Xóa phụ lục bản nháp"
                              className="inline-flex items-center gap-1 px-2.5 py-1.5 rounded-lg border border-red-200 bg-white text-red-600 text-[11px] font-semibold hover:bg-red-50 disabled:opacity-60"
                            >
                              <Trash2 className="w-3 h-3" />
                              <span>Xóa</span>
                            </button>
                          )}
                          <button
                            type="button"
                            disabled={submittingAddendumId === item.id || isDeleting}
                            onClick={() => void handleSubmitAddendum(item)}
                            className="inline-flex items-center gap-1 px-2.5 py-1.5 rounded-lg bg-[#2563EB] text-white text-[11px] font-semibold hover:bg-blue-700 disabled:opacity-60"
                          >
                            {submittingAddendumId === item.id ? (
                              <Loader2 className="w-3 h-3 animate-spin" />
                            ) : (
                              <Send className="w-3 h-3" />
                            )}
                            <span>Gửi duyệt</span>
                          </button>
                        </div>
                      ) : (
                        <span className="text-[11px] text-[#9CA3AF]">—</span>
                      )}
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      ))}

      {attachmentDetailAddendum && (() => {
        const detailFiles = attachmentsByAddendum[attachmentDetailAddendum.id] ?? [];
        const detailV1 = detailFiles.filter((f) => (f.version ?? 1) <= 1);
        const detailV2Plus = detailFiles.filter((f) => (f.version ?? 1) >= 2);
        const canEditDetail =
          attachmentDetailAddendum.status === 'Draft' ||
          attachmentDetailAddendum.status === 'RevisionRequested';

        const renderFileRow = (file: Attachment) => {
          const openCount = annotationCountsByAddendum[attachmentDetailAddendum.id]?.[file.id] ?? 0;
          const previousFile = file.previousAttachmentId
            ? detailFiles.find((f) => f.id === file.previousAttachmentId)
            : undefined;
          const versionNum = file.version ?? 1;
          return (
            <div
              key={file.id}
              className={`flex flex-wrap items-center justify-between gap-2 rounded-lg border px-3 py-2.5 ${
                file.isSuperseded
                  ? 'border-slate-200 bg-slate-50 opacity-75'
                  : 'border-slate-200 bg-white'
              }`}
            >
              <div className="min-w-0">
                <div className="flex flex-wrap items-center gap-1.5">
                  <span
                    className={`rounded px-1.5 py-0.5 text-[10px] font-bold ${
                      file.isSuperseded
                        ? 'bg-slate-200 text-slate-600'
                        : 'bg-blue-100 text-blue-800'
                    }`}
                  >
                    v{versionNum}
                  </span>
                  <button
                    type="button"
                    onClick={() => handleOpenPreview(attachmentDetailAddendum.id, file)}
                    className="max-w-[260px] truncate text-xs font-semibold text-[#2563EB] hover:underline"
                  >
                    {file.fileName}
                  </button>
                  {openCount > 0 && (
                    <span className="rounded-full bg-amber-100 px-2 py-0.5 text-[10px] font-semibold text-amber-800">
                      {openCount} ghi chú
                    </span>
                  )}
                </div>
                <p className="mt-0.5 text-[11px] text-slate-500">
                  {(file.sizeBytes / (1024 * 1024)).toFixed(2)} MB · {file.uploadedAt}
                </p>
                {file.changeNote && (
                  <p className="mt-0.5 text-[11px] text-emerald-700">
                    <strong>Đã cập nhật:</strong> {file.changeNote}
                  </p>
                )}
              </div>
              <div className="flex shrink-0 items-center gap-1.5">
                {previousFile && (
                  <button
                    type="button"
                    onClick={() =>
                      setCompareTarget({
                        addendumId: attachmentDetailAddendum.id,
                        oldFile: previousFile,
                        newFile: file,
                      })
                    }
                    className="inline-flex items-center gap-1 rounded-md border border-emerald-200 bg-emerald-50 px-2.5 py-1 text-[11px] font-semibold text-emerald-800 hover:bg-emerald-100"
                  >
                    <GitCompareArrows className="w-3 h-3" />
                    <span>So sánh v{previousFile.version ?? 1}</span>
                  </button>
                )}
                <button
                  type="button"
                  onClick={() => handleOpenPreview(attachmentDetailAddendum.id, file)}
                  className="inline-flex items-center gap-1 rounded-md border border-blue-200 bg-blue-50 px-2.5 py-1 text-[11px] font-semibold text-blue-700 hover:bg-blue-100"
                >
                  <span>Xem tệp</span>
                </button>
                {canEditDetail && versionNum >= 2 && !file.isSuperseded && (
                  <button
                    type="button"
                    disabled={deletingFileId === file.id}
                    onClick={() => void handleDeleteAttachmentFile(attachmentDetailAddendum.id, file)}
                    className="inline-flex items-center gap-1 rounded-md border border-red-200 bg-white px-2.5 py-1 text-[11px] font-semibold text-red-600 hover:bg-red-50 disabled:opacity-60"
                  >
                    <Trash2 className="w-3 h-3" />
                    <span>Xóa</span>
                  </button>
                )}
              </div>
            </div>
          );
        };

        return (
          <div
            className="fixed inset-0 !m-0 z-[94] flex items-center justify-center bg-slate-950/55 p-4"
            onClick={() => setAttachmentDetailAddendum(null)}
          >
            <section
              role="dialog"
              aria-modal="true"
              onClick={(e) => e.stopPropagation()}
              className="flex max-h-[85vh] w-full max-w-2xl flex-col overflow-hidden rounded-2xl bg-white shadow-2xl"
            >
              <div className="flex items-center justify-between border-b border-slate-200 px-5 py-3.5">
                <div>
                  <h3 className="text-sm font-bold text-[#111827]">
                    Tệp đính kèm — {attachmentDetailAddendum.code}
                  </h3>
                  <p className="text-xs text-slate-500">
                    {detailFiles.length} tệp
                  </p>
                </div>
                <button
                  type="button"
                  onClick={() => setAttachmentDetailAddendum(null)}
                  aria-label="Đóng"
                  className="rounded-lg p-1.5 text-slate-500 hover:bg-slate-100 hover:text-slate-900"
                >
                  <X className="h-4 w-4" />
                </button>
              </div>
              <div className="flex-1 space-y-4 overflow-y-auto p-5">
                <div className="space-y-2">
                  <p className="text-xs font-bold text-slate-800">Tệp phiên bản gốc</p>
                  {detailV1.length > 0 ? (
                    <div className="space-y-2">{detailV1.map(renderFileRow)}</div>
                  ) : (
                    <p className="text-xs text-slate-500">Chưa có tệp phiên bản gốc.</p>
                  )}
                </div>
                <div className="space-y-2 border-t border-slate-100 pt-4">
                  <p className="text-xs font-bold text-slate-800">Phiên bản cập nhật</p>
                  {detailV2Plus.length > 0 ? (
                    <div className="space-y-2">{detailV2Plus.map(renderFileRow)}</div>
                  ) : (
                    <p className="text-xs text-slate-500">Chưa có tệp cập nhật.</p>
                  )}
                </div>
              </div>
              <div className="flex justify-end border-t border-slate-100 bg-slate-50 px-5 py-3">
                <button
                  type="button"
                  onClick={() => setAttachmentDetailAddendum(null)}
                  className="rounded-lg border border-slate-300 bg-white px-4 py-1.5 text-xs font-semibold text-slate-700 hover:bg-slate-100"
                >
                  Đóng
                </button>
              </div>
            </section>
          </div>
        );
      })()}

      {previewTarget && (
        <DocumentAnnotationModal
          contractId={contract.id}
          addendumId={previewTarget.addendumId}
          file={previewTarget.file}
          currentUserId={user?.id}
          isAdmin={Boolean(user?.roles?.includes('ADMIN'))}
          canAnnotate={false}
          onClose={() => setPreviewTarget(null)}
          onAnnotationsChanged={(attachmentId, openCount) => {
            const targetAddendumId = previewTarget.addendumId;
            setAnnotationCountsByAddendum((prev) => {
              const current = prev[targetAddendumId] ?? {};
              if (current[attachmentId] === openCount) return prev;
              return {
                ...prev,
                [targetAddendumId]: { ...current, [attachmentId]: openCount },
              };
            });
          }}
        />
      )}
      {uploadVersionTarget && (
        <UploadNewVersionModal
          contractId={contract.id}
          addendumId={uploadVersionTarget.addendumId}
          targetFile={uploadVersionTarget.file}
          onClose={() => setUploadVersionTarget(null)}
          onUploaded={(newFile, oldAttachmentId) => {
            const targetAddendumId = uploadVersionTarget.addendumId;
            setAttachmentsByAddendum((prev) => {
              const current = prev[targetAddendumId] ?? [];
              return {
                ...prev,
                [targetAddendumId]: [
                  newFile,
                  ...current.map((f) =>
                    f.id === oldAttachmentId
                      ? { ...f, isSuperseded: true, isMainDocument: false }
                      : f,
                  ),
                ],
              };
            });
            onNotify?.('success', `Đã tải phiên bản v${newFile.version ?? 2} cho phụ lục.`);
          }}
        />
      )}
      {compareTarget && (
        <DocumentCompareModal
          contractId={contract.id}
          addendumId={compareTarget.addendumId}
          oldFile={compareTarget.oldFile}
          newFile={compareTarget.newFile}
          allFiles={attachmentsByAddendum[compareTarget.addendumId] ?? []}
          onClose={() => setCompareTarget(null)}
        />
      )}
      {deletingAddendum && (
        <div
          className="fixed inset-0 !m-0 z-[95] flex items-center justify-center bg-slate-950/50 p-4"
          onClick={() => !isDeleting && setDeletingAddendum(null)}
        >
          <section
            role="alertdialog"
            aria-modal="true"
            onClick={(e) => e.stopPropagation()}
            className="w-full max-w-md rounded-2xl bg-white p-6 shadow-2xl space-y-4"
          >
            <div>
              <h3 className="text-base font-bold text-[#111827]">
                Xác nhận xóa phụ lục bản nháp
              </h3>
              <p className="mt-2 text-xs leading-relaxed text-[#4B5563]">
                Bạn có chắc chắn muốn xóa phụ lục{' '}
                <strong className="font-mono text-[#111827]">{deletingAddendum.code}</strong>?
                Toàn bộ tệp đính kèm của bản nháp này cũng sẽ bị xóa.
              </p>
            </div>
            <div className="flex justify-end gap-2 border-t border-[#E5E7EB] pt-4">
              <button
                type="button"
                disabled={isDeleting}
                onClick={() => setDeletingAddendum(null)}
                className="rounded-lg border border-[#D1D5DB] px-3.5 py-2 text-xs font-semibold text-[#374151] hover:bg-gray-50 disabled:opacity-60"
              >
                Hủy
              </button>
              <button
                type="button"
                disabled={isDeleting}
                onClick={() => void handleConfirmDelete()}
                className="inline-flex items-center gap-1.5 rounded-lg bg-red-600 px-3.5 py-2 text-xs font-semibold text-white hover:bg-red-700 disabled:opacity-60"
              >
                {isDeleting && <Loader2 className="w-3.5 h-3.5 animate-spin" />}
                <span>Xóa phụ lục</span>
              </button>
            </div>
          </section>
        </div>
      )}
    </div>
  );
};
