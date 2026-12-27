import React, { useRef, useState } from 'react';
import { FileUp, Loader2, UploadCloud, X } from 'lucide-react';
import { ApiError } from '../services/api';
import { contractService } from '../services/contractService';
import type { Attachment } from '../types/contract';

interface UploadNewVersionModalProps {
  contractId: string;
  addendumId?: string | null;
  targetFile: Attachment;
  onClose: () => void;
  onUploaded: (newFile: Attachment, oldAttachmentId: string) => void;
}

export const UploadNewVersionModal: React.FC<UploadNewVersionModalProps> = ({
  contractId,
  addendumId = null,
  targetFile,
  onClose,
  onUploaded,
}) => {
  const [selectedFile, setSelectedFile] = useState<File | null>(null);
  const [changeNote, setChangeNote] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState('');
  const inputRef = useRef<HTMLInputElement | null>(null);
  const nextVersion = (targetFile.version ?? 1) + 1;

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!selectedFile) {
      setError('Vui lòng chọn tệp phiên bản mới (PDF, JPG, PNG tối đa 10 MB).');
      return;
    }
    setSubmitting(true);
    setError('');
    try {
      const created = await contractService.uploadNewAttachmentVersion(
        contractId,
        targetFile.id,
        selectedFile,
        changeNote,
        addendumId,
      );
      onUploaded(created, targetFile.id);
      onClose();
    } catch (err) {
      if (err instanceof ApiError || err instanceof Error) {
        setError(err.message || 'Không thể tải phiên bản mới.');
      } else {
        setError('Không thể tải phiên bản mới.');
      }
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <div
      className="fixed inset-0 !m-0 z-[96] flex items-center justify-center bg-slate-950/60 p-4"
      onClick={onClose}
    >
      <form
        onSubmit={(e) => void handleSubmit(e)}
        onClick={(e) => e.stopPropagation()}
        className="w-full max-w-lg rounded-2xl bg-white shadow-2xl overflow-hidden"
      >
        <div className="flex items-center justify-between border-b border-slate-200 px-5 py-4">
          <div className="flex items-center gap-2.5">
            <div className="flex h-9 w-9 items-center justify-center rounded-xl bg-blue-50 text-blue-600">
              <FileUp className="h-5 w-5" />
            </div>
            <div>
              <h2 className="text-sm font-bold text-slate-900">
                Tải bản cập nhật (v{nextVersion})
              </h2>
              <p className="text-xs text-slate-500">
                Thay thế <span className="font-medium text-slate-700">{targetFile.fileName}</span> (bản cũ v{targetFile.version ?? 1} vẫn được giữ để đối chiếu)
              </p>
            </div>
          </div>
          <button
            type="button"
            onClick={onClose}
            aria-label="Đóng"
            className="rounded-lg p-1.5 text-slate-500 hover:bg-slate-100 hover:text-slate-900"
          >
            <X className="h-4 w-4" />
          </button>
        </div>

        <div className="space-y-4 p-5">
          {error && (
            <div role="alert" className="rounded-lg border border-red-200 bg-red-50 px-3 py-2 text-xs text-red-800">
              {error}
            </div>
          )}

          <div>
            <label className="mb-1.5 block text-xs font-semibold text-slate-700">
              Chọn tệp phiên bản mới *
            </label>
            <input
              ref={inputRef}
              type="file"
              accept=".pdf,.jpg,.jpeg,.png"
              className="hidden"
              onChange={(e) => {
                const file = e.target.files?.[0] ?? null;
                setSelectedFile(file);
                setError('');
              }}
            />
            <button
              type="button"
              onClick={() => inputRef.current?.click()}
              className="flex w-full flex-col items-center justify-center gap-1.5 rounded-xl border-2 border-dashed border-slate-200 bg-slate-50 px-4 py-5 text-center transition hover:border-blue-400 hover:bg-blue-50/40"
            >
              <UploadCloud className="h-6 w-6 text-blue-600" />
              {selectedFile ? (
                <span className="text-xs font-semibold text-slate-900">
                  {selectedFile.name} ({(selectedFile.size / (1024 * 1024)).toFixed(2)} MB)
                </span>
              ) : (
                <>
                  <span className="text-xs font-semibold text-slate-700">
                    Bấm để chọn tệp PDF, JPG hoặc PNG
                  </span>
                  <span className="text-[11px] text-slate-500">Tối đa 10 MB</span>
                </>
              )}
            </button>
          </div>

          <div>
            <label htmlFor="attachment-change-note" className="mb-1.5 block text-xs font-semibold text-slate-700">
              Ghi chú nội dung đã chỉnh sửa
            </label>
            <textarea
              id="attachment-change-note"
              rows={3}
              maxLength={1000}
              value={changeNote}
              onChange={(e) => setChangeNote(e.target.value)}
              placeholder="Ví dụ: Đã sửa lại công thức ở Trang 1 và điều chỉnh điều khoản thanh toán ở Trang 2 theo góp ý của Pháp chế."
              className="w-full rounded-xl border border-slate-300 px-3 py-2 text-xs text-slate-900 focus:border-blue-500 focus:outline-none focus:ring-2 focus:ring-blue-100"
            />
            <p className="mt-1 text-[11px] text-slate-500">
              Ghi chú này sẽ hiển thị ngay trên đầu bản mới khi người duyệt đối chiếu 2 file.
            </p>
          </div>
        </div>

        <div className="flex justify-end gap-2 border-t border-slate-100 bg-slate-50 px-5 py-3">
          <button
            type="button"
            onClick={onClose}
            className="rounded-lg border border-slate-300 bg-white px-4 py-2 text-xs font-semibold text-slate-700 hover:bg-slate-100"
          >
            Hủy
          </button>
          <button
            type="submit"
            disabled={submitting || !selectedFile}
            className="inline-flex items-center gap-1.5 rounded-lg bg-blue-600 px-4 py-2 text-xs font-semibold text-white hover:bg-blue-700 disabled:opacity-50"
          >
            {submitting && <Loader2 className="h-3.5 w-3.5 animate-spin" />}
            Tải lên v{nextVersion}
          </button>
        </div>
      </form>
    </div>
  );
};
