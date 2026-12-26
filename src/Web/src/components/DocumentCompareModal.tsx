import React, { useEffect, useMemo, useRef, useState } from 'react';
import * as pdfjsLib from 'pdfjs-dist';
import pdfWorkerUrl from 'pdfjs-dist/build/pdf.worker.min.mjs?url';
import {
  ChevronLeft,
  ChevronRight,
  GitCompareArrows,
  Link2,
  Link2Off,
  Loader2,
  X,
  ZoomIn,
  ZoomOut,
} from 'lucide-react';
import { ApiError, downloadWorkflowAttachment } from '../services/api';
import {
  annotationService,
  type AttachmentAnnotationDto,
} from '../services/annotationService';

pdfjsLib.GlobalWorkerOptions.workerSrc = pdfWorkerUrl;

export interface CompareFileInfo {
  id: string;
  fileName: string;
  contentType: string;
  sizeBytes: number;
  version?: number;
  changeNote?: string | null;
}

interface DocumentCompareModalProps {
  contractId: string;
  addendumId?: string | null;
  oldFile: CompareFileInfo;
  newFile: CompareFileInfo;
  onClose: () => void;
}

function getPreviewKind(file: CompareFileInfo): 'pdf' | 'image' | null {
  const mime = (file.contentType || '').toLowerCase();
  const name = (file.fileName || '').toLowerCase();
  if (mime === 'application/pdf' || name.endsWith('.pdf')) return 'pdf';
  if (
    mime === 'image/jpeg' ||
    mime === 'image/png' ||
    mime === 'image/webp' ||
    name.endsWith('.jpg') ||
    name.endsWith('.jpeg') ||
    name.endsWith('.png') ||
    name.endsWith('.webp')
  ) {
    return 'image';
  }
  return null;
}

function errMsg(err: unknown, fallback: string) {
  if (err instanceof ApiError || err instanceof Error) return err.message || fallback;
  return fallback;
}

interface PaneViewerProps {
  contractId: string;
  addendumId?: string | null;
  file: CompareFileInfo;
  label: string;
  tone: 'old' | 'new';
  zoom: number;
  pageNumber: number;
  onPageChange: (page: number) => void;
  annotations?: AttachmentAnnotationDto[];
  selectedAnnotationId?: string | null;
  onSelectAnnotation?: (id: string) => void;
}

const ComparePane: React.FC<PaneViewerProps> = ({
  contractId,
  addendumId = null,
  file,
  label,
  tone,
  zoom,
  pageNumber,
  onPageChange,
  annotations = [],
  selectedAnnotationId = null,
  onSelectAnnotation,
}) => {
  const previewKind = useMemo(() => getPreviewKind(file), [file]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [pdfDoc, setPdfDoc] = useState<pdfjsLib.PDFDocumentProxy | null>(null);
  const [totalPages, setTotalPages] = useState(1);
  const [imageUrl, setImageUrl] = useState<string | null>(null);
  const canvasRef = useRef<HTMLCanvasElement | null>(null);
  const renderTaskRef = useRef<pdfjsLib.RenderTask | null>(null);

  const safePage = Math.max(1, Math.min(pageNumber, totalPages));

  useEffect(() => {
    let active = true;
    let objectUrl: string | null = null;
    let loadingTask: pdfjsLib.PDFDocumentLoadingTask | null = null;

    setLoading(true);
    setError('');
    setPdfDoc(null);
    setImageUrl(null);
    setTotalPages(1);

    (async () => {
      try {
        const blob = await downloadWorkflowAttachment(contractId, file.id, addendumId ?? undefined);
        if (!active) return;

        if (previewKind === 'pdf') {
          const buffer = await blob.arrayBuffer();
          loadingTask = pdfjsLib.getDocument({ data: new Uint8Array(buffer) });
          const doc = await loadingTask.promise;
          if (!active) {
            await loadingTask.destroy();
            return;
          }
          setPdfDoc(doc);
          setTotalPages(doc.numPages);
        } else if (previewKind === 'image') {
          const typedBlob =
            !blob.type || blob.type === 'application/octet-stream'
              ? new Blob([blob], { type: file.contentType || 'image/png' })
              : blob;
          objectUrl = URL.createObjectURL(typedBlob);
          setImageUrl(objectUrl);
        }
      } catch (err) {
        if (active) setError(errMsg(err, 'Không thể tải tệp.'));
      } finally {
        if (active) setLoading(false);
      }
    })();

    return () => {
      active = false;
      if (objectUrl) URL.revokeObjectURL(objectUrl);
      if (loadingTask) void loadingTask.destroy();
    };
  }, [addendumId, contractId, file.contentType, file.id, previewKind]);

  useEffect(() => {
    if (previewKind !== 'pdf' || !pdfDoc || !canvasRef.current) return;
    let cancelled = false;

    const render = async () => {
      try {
        if (renderTaskRef.current) {
          renderTaskRef.current.cancel();
          renderTaskRef.current = null;
        }
        const page = await pdfDoc.getPage(safePage);
        if (cancelled || !canvasRef.current) return;
        const viewport = page.getViewport({ scale: zoom });
        const dpr = Math.min(window.devicePixelRatio || 1, 2);
        const canvas = canvasRef.current;
        const ctx = canvas.getContext('2d');
        if (!ctx) return;

        canvas.width = Math.floor(viewport.width * dpr);
        canvas.height = Math.floor(viewport.height * dpr);
        canvas.style.width = `${Math.floor(viewport.width)}px`;
        canvas.style.height = `${Math.floor(viewport.height)}px`;

        const task = page.render({
          canvas,
          canvasContext: ctx,
          viewport,
          transform: dpr !== 1 ? [dpr, 0, 0, dpr, 0, 0] : undefined,
        });
        renderTaskRef.current = task;
        await task.promise;
      } catch (err) {
        if (err instanceof Error && err.name === 'RenderingCancelledException') return;
        if (!cancelled) setError('Không thể kết xuất trang PDF.');
      }
    };

    void render();
    return () => {
      cancelled = true;
      if (renderTaskRef.current) {
        renderTaskRef.current.cancel();
        renderTaskRef.current = null;
      }
    };
  }, [pdfDoc, previewKind, safePage, zoom]);

  const pageAnnotations = useMemo(
    () =>
      annotations
        .map((item, idx) => ({ item, index: idx + 1 }))
        .filter(({ item }) => item.pageNumber === safePage),
    [annotations, safePage],
  );

  return (
    <div className="flex min-h-0 flex-1 flex-col overflow-hidden bg-slate-100">
      <div
        className={`flex items-center justify-between gap-2 border-b px-3 py-2 ${
          tone === 'old'
            ? 'border-amber-200 bg-amber-50'
            : 'border-emerald-200 bg-emerald-50'
        }`}
      >
        <div className="min-w-0">
          <div className="flex items-center gap-1.5">
            <span
              className={`shrink-0 rounded-full px-2 py-0.5 text-[10px] font-bold ${
                tone === 'old'
                  ? 'bg-amber-600 text-white'
                  : 'bg-emerald-600 text-white'
              }`}
            >
              {label}
            </span>
            <p className="truncate text-xs font-semibold text-slate-900">
              {file.fileName}
            </p>
          </div>
          {tone === 'new' && file.changeNote && (
            <p className="mt-1 line-clamp-2 text-[11px] text-emerald-900">
              <strong>Đã cập nhật:</strong> {file.changeNote}
            </p>
          )}
        </div>

        {previewKind === 'pdf' && (
          <div className="flex shrink-0 items-center gap-0.5 rounded-lg border border-slate-200 bg-white px-1 py-0.5">
            <button
              type="button"
              disabled={safePage <= 1}
              onClick={() => onPageChange(Math.max(1, safePage - 1))}
              className="rounded p-0.5 text-slate-600 hover:bg-slate-100 disabled:opacity-30"
              aria-label="Trang trước"
            >
              <ChevronLeft className="h-3.5 w-3.5" />
            </button>
            <span className="min-w-[46px] text-center text-[11px] font-semibold text-slate-700">
              {safePage}/{totalPages}
            </span>
            <button
              type="button"
              disabled={safePage >= totalPages}
              onClick={() => onPageChange(Math.min(totalPages, safePage + 1))}
              className="rounded p-0.5 text-slate-600 hover:bg-slate-100 disabled:opacity-30"
              aria-label="Trang sau"
            >
              <ChevronRight className="h-3.5 w-3.5" />
            </button>
          </div>
        )}
      </div>

      <div className="flex min-h-0 flex-1 items-start justify-center overflow-auto p-3">
        {loading ? (
          <div className="my-auto flex flex-col items-center gap-2 text-xs text-slate-600">
            <Loader2 className="h-5 w-5 animate-spin text-blue-600" />
            <span>Đang tải {label}…</span>
          </div>
        ) : error ? (
          <div className="my-auto rounded-lg border border-red-200 bg-red-50 p-3 text-xs text-red-800">
            {error}
          </div>
        ) : !previewKind ? (
          <p className="my-auto text-xs text-slate-600">Định dạng không hỗ trợ xem trước.</p>
        ) : (
          <div className="relative inline-block bg-white shadow-md">
            {previewKind === 'pdf' ? (
              <canvas ref={canvasRef} className="block" />
            ) : (
              imageUrl && (
                <img
                  src={imageUrl}
                  alt={file.fileName}
                  className="block max-h-[70vh] w-auto max-w-full"
                />
              )
            )}

            {/* Read-only annotations overlay on old file */}
            {pageAnnotations.length > 0 && (
              <div className="pointer-events-none absolute inset-0">
                {pageAnnotations.map(({ item, index }) => {
                  const isSelected = selectedAnnotationId === item.id;
                  const pinColor = item.status === 'Resolved' ? 'bg-emerald-600' : 'bg-amber-600';
                  const boxColor =
                    item.status === 'Resolved'
                      ? 'border-emerald-600 bg-emerald-400/15'
                      : 'border-amber-500 bg-amber-400/20';

                  if (item.width && item.height) {
                    return (
                      <div
                        key={item.id}
                        title={`#${index}: ${item.content}`}
                        className={`pointer-events-auto absolute cursor-pointer rounded-sm border-2 ${boxColor} ${
                          isSelected ? 'ring-2 ring-blue-500' : ''
                        }`}
                        style={{
                          left: `${item.posX}%`,
                          top: `${item.posY}%`,
                          width: `${item.width}%`,
                          height: `${item.height}%`,
                        }}
                        onClick={() => onSelectAnnotation?.(item.id)}
                      >
                        <span
                          className={`absolute -left-2.5 -top-2.5 flex h-5 w-5 items-center justify-center rounded-full border border-white text-[10px] font-bold text-white shadow ${pinColor}`}
                        >
                          {index}
                        </span>
                      </div>
                    );
                  }

                  return (
                    <button
                      key={item.id}
                      type="button"
                      title={`#${index}: ${item.content}`}
                      onClick={() => onSelectAnnotation?.(item.id)}
                      className={`pointer-events-auto absolute -translate-x-1/2 -translate-y-1/2 flex h-6 w-6 items-center justify-center rounded-full border-2 border-white text-[10px] font-bold text-white shadow ${pinColor} ${
                        isSelected ? 'scale-125 ring-2 ring-blue-500' : ''
                      }`}
                      style={{ left: `${item.posX}%`, top: `${item.posY}%` }}
                    >
                      {index}
                    </button>
                  );
                })}
              </div>
            )}
          </div>
        )}
      </div>
    </div>
  );
};

export const DocumentCompareModal: React.FC<DocumentCompareModalProps> = ({
  contractId,
  addendumId = null,
  oldFile,
  newFile,
  onClose,
}) => {
  const [syncPages, setSyncPages] = useState(true);
  const [oldPage, setOldPage] = useState(1);
  const [newPage, setNewPage] = useState(1);
  const [zoom, setZoom] = useState(0.85);
  const [oldAnnotations, setOldAnnotations] = useState<AttachmentAnnotationDto[]>([]);
  const [selectedAnnotationId, setSelectedAnnotationId] = useState<string | null>(null);

  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') onClose();
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [onClose]);

  useEffect(() => {
    let active = true;
    annotationService
      .list(contractId, oldFile.id, addendumId)
      .then((items) => {
        if (active) setOldAnnotations(items);
      })
      .catch(() => {
        if (active) setOldAnnotations([]);
      });
    return () => {
      active = false;
    };
  }, [addendumId, contractId, oldFile.id]);

  const handleOldPageChange = (page: number) => {
    setOldPage(page);
    if (syncPages) setNewPage(page);
  };

  const handleNewPageChange = (page: number) => {
    setNewPage(page);
    if (syncPages) setOldPage(page);
  };

  return (
    <div
      className="fixed inset-0 z-[96] flex items-center justify-center bg-slate-950/75 p-2 sm:p-4"
      onClick={onClose}
    >
      <section
        role="dialog"
        aria-modal="true"
        aria-label="So sánh hai phiên bản tệp đính kèm"
        onClick={(e) => e.stopPropagation()}
        className="flex h-[94vh] w-full max-w-[1600px] flex-col overflow-hidden rounded-2xl bg-white shadow-2xl"
      >
        {/* Top bar */}
        <div className="flex flex-wrap items-center justify-between gap-2 border-b border-slate-200 px-4 py-3">
          <div className="flex items-center gap-2">
            <GitCompareArrows className="h-5 w-5 text-blue-600" />
            <div>
              <h2 className="text-sm font-bold text-slate-900">
                Đối chiếu bản cũ (v{oldFile.version ?? 1}) ↔ bản mới (v{newFile.version ?? 2})
              </h2>
              <p className="text-[11px] text-slate-500">
                Bên trái giữ nguyên các điểm đã đánh dấu ở lần duyệt trước để bạn kiểm tra nhanh bên phải.
              </p>
            </div>
          </div>

          <div className="flex items-center gap-2">
            <button
              type="button"
              onClick={() => setSyncPages((s) => !s)}
              className={`inline-flex items-center gap-1.5 rounded-lg border px-2.5 py-1.5 text-xs font-semibold transition ${
                syncPages
                  ? 'border-blue-300 bg-blue-50 text-blue-800'
                  : 'border-slate-300 bg-white text-slate-600 hover:bg-slate-50'
              }`}
            >
              {syncPages ? <Link2 className="h-3.5 w-3.5" /> : <Link2Off className="h-3.5 w-3.5" />}
              Đồng bộ trang
            </button>

            <div className="flex items-center gap-0.5 rounded-lg border border-slate-200 bg-slate-50 px-1 py-0.5">
              <button
                type="button"
                onClick={() => setZoom((z) => Math.max(0.5, Number((z - 0.15).toFixed(2))))}
                className="rounded p-1 text-slate-600 hover:bg-white"
                aria-label="Thu nhỏ"
              >
                <ZoomOut className="h-3.5 w-3.5" />
              </button>
              <span className="min-w-[40px] text-center text-xs font-medium text-slate-700">
                {Math.round(zoom * 100)}%
              </span>
              <button
                type="button"
                onClick={() => setZoom((z) => Math.min(2, Number((z + 0.15).toFixed(2))))}
                className="rounded p-1 text-slate-600 hover:bg-white"
                aria-label="Phóng to"
              >
                <ZoomIn className="h-3.5 w-3.5" />
              </button>
            </div>

            <button
              type="button"
              onClick={onClose}
              aria-label="Đóng"
              className="inline-flex h-8 w-8 items-center justify-center rounded-lg border border-slate-200 text-slate-600 hover:bg-slate-100 hover:text-slate-900"
            >
              <X className="h-4 w-4" />
            </button>
          </div>
        </div>

        {/* Side-by-side 2 panes */}
        <div className="grid min-h-0 flex-1 grid-cols-1 divide-y divide-slate-300 lg:grid-cols-2 lg:divide-x lg:divide-y-0">
          <ComparePane
            contractId={contractId}
            addendumId={addendumId}
            file={oldFile}
            label={`Bản cũ v${oldFile.version ?? 1}`}
            tone="old"
            zoom={zoom}
            pageNumber={oldPage}
            onPageChange={handleOldPageChange}
            annotations={oldAnnotations}
            selectedAnnotationId={selectedAnnotationId}
            onSelectAnnotation={(id) => {
              setSelectedAnnotationId(id);
              const found = oldAnnotations.find((a) => a.id === id);
              if (found) handleOldPageChange(found.pageNumber);
            }}
          />
          <ComparePane
            contractId={contractId}
            addendumId={addendumId}
            file={newFile}
            label={`Bản mới v${newFile.version ?? 2}`}
            tone="new"
            zoom={zoom}
            pageNumber={newPage}
            onPageChange={handleNewPageChange}
          />
        </div>

        {/* Bottom strip summarizing requested edits from old version */}
        {oldAnnotations.length > 0 && (
          <div className="border-t border-slate-200 bg-amber-50/70 px-4 py-2.5">
            <p className="mb-1.5 text-[11px] font-bold uppercase tracking-wide text-amber-900">
              Các yêu cầu chỉnh sửa trên bản cũ ({oldAnnotations.length}) — bấm để nhảy đúng trang:
            </p>
            <div className="flex gap-2 overflow-x-auto pb-0.5">
              {oldAnnotations.map((item, idx) => (
                <button
                  key={item.id}
                  type="button"
                  onClick={() => {
                    setSelectedAnnotationId(item.id);
                    handleOldPageChange(item.pageNumber);
                  }}
                  className={`shrink-0 max-w-xs rounded-lg border px-2.5 py-1.5 text-left text-xs transition ${
                    selectedAnnotationId === item.id
                      ? 'border-blue-400 bg-blue-50 text-slate-900'
                      : 'border-amber-200 bg-white text-slate-700 hover:border-amber-400'
                  }`}
                >
                  <span className="font-bold text-amber-700">
                    #{idx + 1} · Tr.{item.pageNumber}:
                  </span>{' '}
                  <span className="line-clamp-1">{item.content}</span>
                </button>
              ))}
            </div>
          </div>
        )}
      </section>
    </div>
  );
};
