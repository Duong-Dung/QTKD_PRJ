import React, { useEffect, useRef, useState } from 'react';
import {
  AlertCircle,
  Calendar,
  FilePlus2,
  Loader2,
  Paperclip,
  Plus,
  Send,
  X,
} from 'lucide-react';
import type {
  AddendumChangeType,
  Attachment,
  Contract,
  ContractAddendum,
} from '../types/contract';
import { ApiError, downloadWorkflowAttachment } from '../services/api';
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
  const [isLoading, setIsLoading] = useState(true);
  const [loadError, setLoadError] = useState<string>('');

  const [isFormOpen, setIsFormOpen] = useState(false);
  const [changeType, setChangeType] = useState<AddendumChangeType>('PriceChange');
  const [effectiveFrom, setEffectiveFrom] = useState<string>(contract.effectiveFrom || '');
  const [newEffectiveTo, setNewEffectiveTo] = useState<string>('');
  const [newPaymentTerms, setNewPaymentTerms] = useState<string>('');
  const [description, setDescription] = useState<string>('');

  const [isSubmitting, setIsSubmitting] = useState(false);
  const [submittingAddendumId, setSubmittingAddendumId] = useState<string | null>(null);
  const [attachmentsByAddendum, setAttachmentsByAddendum] = useState<Record<string, Attachment[]>>({});
  const [uploadingAddendumId, setUploadingAddendumId] = useState<string | null>(null);
  const fileInputRef = useRef<HTMLInputElement | null>(null);
  const uploadTargetIdRef = useRef<string | null>(null);
  const [formApiError, setFormApiError] = useState<ApiErrorBannerState | null>(null);
  const [actionApiError, setActionApiError] = useState<ApiErrorBannerState | null>(null);

  const canCreateAddendum =
    contract.status === 'Approved' || contract.status === 'Active';

  const loadAddenda = async () => {
    setIsLoading(true);
    setLoadError('');
    try {
      const items = await contractService.getAddenda(contract.id);
      setAddenda(items);
      const attachmentEntries = await Promise.all(
        items.map(async (item) => {
          try {
            const files = await contractService.getAddendumAttachments(contract.id, item.id);
            return [item.id, files] as const;
          } catch {
            return [item.id, []] as const;
          }
        }),
      );
      setAttachmentsByAddendum(Object.fromEntries(attachmentEntries));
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

  const handleDownloadAttachment = async (addendumId: string, file: Attachment) => {
    try {
      const blob = await downloadWorkflowAttachment(contract.id, file.id, addendumId);
      const url = URL.createObjectURL(blob);
      const link = document.createElement('a');
      link.href = url;
      link.download = file.fileName;
      link.click();
      window.setTimeout(() => URL.revokeObjectURL(url), 1000);
    } catch (error) {
      const parsed = parseApiError(error, 'Không thể tải xuống tệp đính kèm.');
      setActionApiError(parsed);
      onNotify?.('error', parsed.message);
    }
  };

  useEffect(() => {
    void loadAddenda();
  }, [contract.id]);

  const resetForm = () => {
    setChangeType('PriceChange');
    setEffectiveFrom(contract.effectiveFrom || '');
    setNewEffectiveTo('');
    setNewPaymentTerms('');
    setDescription('');
    setFormApiError(null);
  };

  const handleOpenForm = () => {
    if (!canCreateAddendum) return;
    resetForm();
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
  };

  const handleCreateAddendum = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!canCreateAddendum) return;
    setFormApiError(null);
    setIsSubmitting(true);

    try {
      const created = await contractService.createAddendum(contract.id, {
        changeType,
        effectiveFrom,
        newEffectiveTo: changeType === 'ExtendTerm' ? newEffectiveTo : undefined,
        newPaymentTerms: changeType === 'PaymentTerms' ? newPaymentTerms : undefined,
        description,
      });

      setAddenda((prev) => [created, ...prev]);
      setIsFormOpen(false);
      resetForm();
      onNotify?.('success', `Đã tạo phụ lục ${created.code} thành công.`);
    } catch (error) {
      setFormApiError(
        parseApiError(error, 'Không thể tạo phụ lục. Vui lòng kiểm tra lại dữ liệu.'),
      );
    } finally {
      setIsSubmitting(false);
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
      {/* Header Bar */}
      <div className="flex flex-col sm:flex-row sm:items-center justify-between gap-3">
        <div>
          <h3 className="text-sm font-bold text-[#111827]">
            Phụ lục hợp đồng ({addenda.length})
          </h3>
          <p className="text-xs text-[#4B5563] mt-0.5">
            Theo dõi danh sách phụ lục, trạng thái phê duyệt và ngày hiệu lực điều chỉnh.
          </p>
        </div>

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

      {/* Create Addendum Form */}
      {isFormOpen && (
        <form
          onSubmit={handleCreateAddendum}
          className="rounded-xl border border-blue-200 bg-[#F8FAFC] p-5 space-y-4 shadow-sm"
        >
          <div className="flex items-center justify-between border-b border-[#E5E7EB] pb-3">
            <div>
              <h4 className="text-sm font-bold text-[#111827]">
                Tạo phụ lục hợp đồng
              </h4>
              <p className="text-xs text-[#4B5563]">
                Chọn loại thay đổi và nhập thông tin hiệu lực tương ứng.
              </p>
            </div>
            <button
              type="button"
              onClick={() => setIsFormOpen(false)}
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

          <div>
            <label className="block text-xs font-semibold text-[#111827] mb-1.5">
              Mô tả chi tiết thay đổi{' '}
              {(changeType === 'PriceChange' || changeType === 'AddService') && (
                <span className="text-red-500">*</span>
              )}
            </label>
            <textarea
              rows={3}
              required={changeType === 'PriceChange' || changeType === 'AddService'}
              value={description}
              onChange={(e) => setDescription(e.target.value)}
              placeholder={
                changeType === 'PriceChange'
                  ? 'Nhập chi tiết điều chỉnh đơn giá...'
                  : changeType === 'AddService'
                    ? 'Nhập danh mục dịch vụ bổ sung...'
                    : 'Ghi chú bổ sung cho phụ lục (nếu có)...'
              }
              className="w-full rounded-lg border border-[#D1D5DB] bg-white px-3 py-2 text-xs text-[#111827] focus:border-[#2563EB] focus:outline-none"
            />
          </div>

          <div className="flex items-center justify-end gap-2.5 pt-2">
            <button
              type="button"
              onClick={() => setIsFormOpen(false)}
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
              <span>Lưu phụ lục</span>
            </button>
          </div>
        </form>
      )}

      {/* Addenda List */}
      {isLoading ? (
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
          <input
            ref={fileInputRef}
            type="file"
            accept=".pdf,.jpg,.jpeg,.png"
            onChange={(e) => void handleAttachmentFileSelected(e)}
            className="hidden"
          />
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
                              {item.description}
                            </div>
                          )}
                        </div>
                      ) : (
                        <span className="line-clamp-2">
                          {item.description || '—'}
                        </span>
                      )}
                    </td>
                    <td className="py-3.5 px-4 max-w-[200px]">
                      {files.length > 0 ? (
                        <div className="space-y-1">
                          <span className="inline-flex items-center gap-1 px-2 py-0.5 rounded-full text-[10px] font-semibold bg-emerald-50 text-emerald-700 border border-emerald-200">
                            <Paperclip className="w-3 h-3" />
                            {files.length} tệp
                          </span>
                          <div className="space-y-0.5">
                            {files.map((file) => (
                              <button
                                key={file.id}
                                type="button"
                                onClick={() => void handleDownloadAttachment(item.id, file)}
                                title={`Tải xuống ${file.fileName}`}
                                className="block max-w-full truncate text-[11px] text-[#2563EB] hover:underline text-left"
                              >
                                {file.fileName}
                              </button>
                            ))}
                          </div>
                        </div>
                      ) : (
                        <span className="inline-flex items-center gap-1 px-2 py-0.5 rounded-full text-[10px] font-semibold bg-amber-50 text-amber-800 border border-amber-200">
                          Chưa có tệp
                        </span>
                      )}
                    </td>
                    <td className="py-3.5 px-4 whitespace-nowrap">
                      <StatusBadge status={item.status} />
                    </td>
                    <td className="py-3.5 px-4 text-right whitespace-nowrap">
                      {canSubmit ? (
                        <div className="inline-flex items-center gap-1.5">
                          <button
                            type="button"
                            disabled={uploadingAddendumId === item.id || submittingAddendumId === item.id}
                            onClick={() => triggerAttachmentUpload(item.id)}
                            title="Đính kèm bản scan phụ lục (PDF, JPEG, PNG — tối đa 10 MB)"
                            className="inline-flex items-center gap-1 px-2.5 py-1.5 rounded-lg border border-[#D1D5DB] bg-white text-[#374151] text-[11px] font-semibold hover:bg-[#F3F4F6] disabled:opacity-60"
                          >
                            {uploadingAddendumId === item.id ? (
                              <Loader2 className="w-3 h-3 animate-spin" />
                            ) : (
                              <Paperclip className="w-3 h-3" />
                            )}
                            <span>Đính kèm</span>
                          </button>
                          <button
                            type="button"
                            disabled={submittingAddendumId === item.id || uploadingAddendumId === item.id}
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
      )}
    </div>
  );
};
