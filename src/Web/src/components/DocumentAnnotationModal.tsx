import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import * as pdfjsLib from 'pdfjs-dist';
import pdfWorkerUrl from 'pdfjs-dist/build/pdf.worker.min.mjs?url';
import {
  CheckCircle2,
  ChevronLeft,
  ChevronRight,
  Download,
  Loader2,
  MessageSquarePlus,
  MousePointerClick,
  RotateCcw,
  Send,
  Trash2,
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

export interface PreviewAttachmentInfo {
  id: string;
  fileName: string;
  contentType: string;
  sizeBytes: number;
}

interface DocumentAnnotationModalProps {
  contractId: string;
  addendumId?: string | null;
  workflowInstanceId?: string | null;
  file: PreviewAttachmentInfo;
  currentUserId?: string;
  isAdmin?: boolean;
  canAnnotate?: boolean;
  onClose: () => void;
  onAnnotationsChanged?: (attachmentId: string, openCount: number) => void;
  onSendRevisionRequest?: (summary: string) => void;
}

interface DraftMarker {
  pageNumber: number;
  posX: number;
  posY: number;
  width?: number;
  height?: number;
}

interface DragState {
  startX: number;
  startY: number;
  currentX: number;
  currentY: number;
}

function getPreviewKind(file: PreviewAttachmentInfo): 'pdf' | 'image' | null {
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

function formatSize(bytes: number) {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

function formatTime(value: string) {
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return value;
  return new Intl.DateTimeFormat('vi-VN', {
    dateStyle: 'short',
    timeStyle: 'short',
    timeZone: 'Asia/Ho_Chi_Minh',
  }).format(date);
}

function messageOf(error: unknown, fallback: string) {
  if (error instanceof ApiError || error instanceof Error) return error.message || fallback;
  return fallback;
}

function clampPct(value: number) {
  return Math.max(0, Math.min(100, Number(value.toFixed(3))));
}

export const DocumentAnnotationModal: React.FC<DocumentAnnotationModalProps> = ({
  contractId,
  addendumId = null,
  workflowInstanceId = null,
  file,
  currentUserId,
  isAdmin = false,
  canAnnotate = true,
  onClose,
  onAnnotationsChanged,
  onSendRevisionRequest,
}) => {
  const previewKind = useMemo(() => getPreviewKind(file), [file]);

  const [loadingFile, setLoadingFile] = useState(true);
  const [fileError, setFileError] = useState('');
  const [imageUrl, setImageUrl] = useState<string | null>(null);
  const [pdfDoc, setPdfDoc] = useState<pdfjsLib.PDFDocumentProxy | null>(null);
  const [pageNumber, setPageNumber] = useState(1);
  const [totalPages, setTotalPages] = useState(1);
  const [zoom, setZoom] = useState(1.1);
  const [renderingPage, setRenderingPage] = useState(false);

  const [annotations, setAnnotations] = useState<AttachmentAnnotationDto[]>([]);
  const [loadingAnnotations, setLoadingAnnotations] = useState(true);
  const [annotationError, setAnnotationError] = useState('');
  const [filter, setFilter] = useState<'all' | 'Open' | 'Resolved'>('all');
  const [selectedId, setSelectedId] = useState<string | null>(null);

  const [isAnnotateMode, setIsAnnotateMode] = useState(canAnnotate);
  const [draft, setDraft] = useState<DraftMarker | null>(null);
  const [draftText, setDraftText] = useState('');
  const [savingDraft, setSavingDraft] = useState(false);
  const [busyAnnotationId, setBusyAnnotationId] = useState<string | null>(null);
  const [dragState, setDragState] = useState<DragState | null>(null);

  const canvasRef = useRef<HTMLCanvasElement | null>(null);
  const overlayRef = useRef<HTMLDivElement | null>(null);
  const renderTaskRef = useRef<pdfjsLib.RenderTask | null>(null);

  // Sync open count back to parent list badges
  useEffect(() => {
    if (!loadingAnnotations) {
      const openCount = annotations.filter((a) => a.status === 'Open').length;
      onAnnotationsChanged?.(file.id, openCount);
    }
  }, [annotations, file.id, loadingAnnotations, onAnnotationsChanged]);

  // Escape key closes modal (or cancels active draft first)
  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === 'Escape') {
        if (draft) {
          setDraft(null);
          setDraftText('');
        } else {
          onClose();
        }
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [draft, onClose]);

  // Load annotations list
  const loadAnnotations = useCallback(async () => {
    setLoadingAnnotations(true);
    setAnnotationError('');
    try {
      const items = await annotationService.list(contractId, file.id, addendumId);
      setAnnotations(items);
    } catch (error) {
      setAnnotationError(messageOf(error, 'Không thể tải danh sách ghi chú trên tệp.'));
    } finally {
      setLoadingAnnotations(false);
    }
  }, [addendumId, contractId, file.id]);

  useEffect(() => {
    void loadAnnotations();
  }, [loadAnnotations]);

  // Load attachment bytes
  useEffect(() => {
    let active = true;
    let createdObjectUrl: string | null = null;
    let loadingTask: pdfjsLib.PDFDocumentLoadingTask | null = null;

    setLoadingFile(true);
    setFileError('');
    setPdfDoc(null);
    setImageUrl(null);
    setPageNumber(1);
    setTotalPages(1);

    (async () => {
      try {
        const blob = await downloadWorkflowAttachment(
          contractId,
          file.id,
          addendumId ?? undefined,
        );
        if (!active) return;

        if (previewKind === 'pdf') {
          const buffer = await blob.arrayBuffer();
          loadingTask = pdfjsLib.getDocument({ data: new Uint8Array(buffer) });
          const loadedPdf = await loadingTask.promise;
          if (!active) {
            await loadingTask.destroy();
            return;
          }
          setPdfDoc(loadedPdf);
          setTotalPages(loadedPdf.numPages);
          setPageNumber(1);
        } else if (previewKind === 'image') {
          const typedBlob =
            !blob.type || blob.type === 'application/octet-stream'
              ? new Blob([blob], { type: file.contentType || 'image/png' })
              : blob;
          createdObjectUrl = URL.createObjectURL(typedBlob);
          setImageUrl(createdObjectUrl);
        }
      } catch (error) {
        if (active) setFileError(messageOf(error, 'Không thể tải nội dung tệp đính kèm.'));
      } finally {
        if (active) setLoadingFile(false);
      }
    })();

    return () => {
      active = false;
      if (createdObjectUrl) URL.revokeObjectURL(createdObjectUrl);
      if (loadingTask) void loadingTask.destroy();
    };
  }, [addendumId, contractId, file.contentType, file.id, previewKind]);

  // Render active PDF page onto canvas
  useEffect(() => {
    if (previewKind !== 'pdf' || !pdfDoc || !canvasRef.current) return;
    let cancelled = false;

    const renderPage = async () => {
      setRenderingPage(true);
      try {
        if (renderTaskRef.current) {
          renderTaskRef.current.cancel();
          renderTaskRef.current = null;
        }
        const page = await pdfDoc.getPage(pageNumber);
        if (cancelled || !canvasRef.current) return;

        const viewport = page.getViewport({ scale: zoom });
        const dpr = Math.min(window.devicePixelRatio || 1, 2);
        const canvas = canvasRef.current;
        const context = canvas.getContext('2d');
        if (!context) return;

        canvas.width = Math.floor(viewport.width * dpr);
        canvas.height = Math.floor(viewport.height * dpr);
        canvas.style.width = `${Math.floor(viewport.width)}px`;
        canvas.style.height = `${Math.floor(viewport.height)}px`;

        const renderTask = page.render({
          canvas,
          canvasContext: context,
          viewport,
          transform: dpr !== 1 ? [dpr, 0, 0, dpr, 0, 0] : undefined,
        });
        renderTaskRef.current = renderTask;
        await renderTask.promise;
      } catch (error) {
        if (error instanceof Error && error.name === 'RenderingCancelledException') return;
        if (!cancelled) setFileError('Không thể kết xuất trang PDF.');
      } finally {
        if (!cancelled) setRenderingPage(false);
      }
    };

    void renderPage();
    return () => {
      cancelled = true;
      if (renderTaskRef.current) {
        renderTaskRef.current.cancel();
        renderTaskRef.current = null;
      }
    };
  }, [pageNumber, pdfDoc, previewKind, zoom]);

  const handleDownload = async () => {
    try {
      const blob = await downloadWorkflowAttachment(
        contractId,
        file.id,
        addendumId ?? undefined,
      );
      const url = URL.createObjectURL(blob);
      const link = document.createElement('a');
      link.href = url;
      link.download = file.fileName;
      link.click();
      window.setTimeout(() => URL.revokeObjectURL(url), 1000);
    } catch (error) {
      setFileError(messageOf(error, 'Không thể tải xuống tệp.'));
    }
  };

  // Overlay pointer handlers for click-to-pin or drag-to-highlight
  const toRelativePct = (clientX: number, clientY: number) => {
    const rect = overlayRef.current?.getBoundingClientRect();
    if (!rect || rect.width === 0 || rect.height === 0) return null;
    return {
      x: clampPct(((clientX - rect.left) / rect.width) * 100),
      y: clampPct(((clientY - rect.top) / rect.height) * 100),
    };
  };

  const handleOverlayMouseDown = (event: React.MouseEvent<HTMLDivElement>) => {
    if (!isAnnotateMode || event.button !== 0) return;
    if ((event.target as HTMLElement).closest('[data-pin="true"]')) return;
    const pt = toRelativePct(event.clientX, event.clientY);
    if (!pt) return;
    event.preventDefault();
    setDragState({ startX: pt.x, startY: pt.y, currentX: pt.x, currentY: pt.y });
  };

  const handleOverlayMouseMove = (event: React.MouseEvent<HTMLDivElement>) => {
    if (!dragState) return;
    const pt = toRelativePct(event.clientX, event.clientY);
    if (!pt) return;
    setDragState((prev) => (prev ? { ...prev, currentX: pt.x, currentY: pt.y } : null));
  };

  const handleOverlayMouseUp = () => {
    if (!dragState) return;
    const dx = Math.abs(dragState.currentX - dragState.startX);
    const dy = Math.abs(dragState.currentY - dragState.startY);
    if (dx >= 1.5 && dy >= 1.5) {
      setDraft({
        pageNumber,
        posX: clampPct(Math.min(dragState.startX, dragState.currentX)),
        posY: clampPct(Math.min(dragState.startY, dragState.currentY)),
        width: clampPct(dx),
        height: clampPct(dy),
      });
    } else {
      setDraft({
        pageNumber,
        posX: clampPct(dragState.startX),
        posY: clampPct(dragState.startY),
      });
    }
    setDraftText('');
    setSelectedId(null);
    setDragState(null);
  };

  const handleSaveDraft = async (event: React.FormEvent) => {
    event.preventDefault();
    if (!draft) return;
    const trimmed = draftText.trim();
    if (!trimmed) return;
    setSavingDraft(true);
    setAnnotationError('');
    try {
      const created = await annotationService.create(
        contractId,
        file.id,
        {
          pageNumber: draft.pageNumber,
          posX: draft.posX,
          posY: draft.posY,
          width: draft.width ?? null,
          height: draft.height ?? null,
          content: trimmed,
          workflowInstanceId,
        },
        addendumId,
      );
      setAnnotations((prev) =>
        [...prev, created].sort(
          (a, b) => a.pageNumber - b.pageNumber || a.createdAt.localeCompare(b.createdAt),
        ),
      );
      setSelectedId(created.id);
      setDraft(null);
      setDraftText('');
    } catch (error) {
      setAnnotationError(messageOf(error, 'Không thể lưu ghi chú.'));
    } finally {
      setSavingDraft(false);
    }
  };

  const handleToggleStatus = async (item: AttachmentAnnotationDto) => {
    const nextStatus = item.status === 'Open' ? 'Resolved' : 'Open';
    setBusyAnnotationId(item.id);
    setAnnotationError('');
    try {
      const updated = await annotationService.updateStatus(
        contractId,
        file.id,
        item.id,
        nextStatus,
        addendumId,
      );
      setAnnotations((prev) => prev.map((a) => (a.id === item.id ? updated : a)));
    } catch (error) {
      setAnnotationError(messageOf(error, 'Không thể cập nhật trạng thái ghi chú.'));
    } finally {
      setBusyAnnotationId(null);
    }
  };

  const handleDelete = async (item: AttachmentAnnotationDto) => {
    setBusyAnnotationId(item.id);
    setAnnotationError('');
    try {
      await annotationService.remove(contractId, file.id, item.id, addendumId);
      setAnnotations((prev) => prev.filter((a) => a.id !== item.id));
      if (selectedId === item.id) setSelectedId(null);
    } catch (error) {
      setAnnotationError(messageOf(error, 'Không thể xóa ghi chú.'));
    } finally {
      setBusyAnnotationId(null);
    }
  };

  const numberedAnnotations = useMemo(
    () => annotations.map((item, idx) => ({ item, index: idx + 1 })),
    [annotations],
  );

  const pageAnnotations = useMemo(
    () => numberedAnnotations.filter(({ item }) => item.pageNumber === pageNumber),
    [numberedAnnotations, pageNumber],
  );

  const filteredAnnotations = useMemo(
    () =>
      numberedAnnotations.filter(({ item }) =>
        filter === 'all' ? true : item.status === filter,
      ),
    [filter, numberedAnnotations],
  );

  const openCount = useMemo(
    () => annotations.filter((a) => a.status === 'Open').length,
    [annotations],
  );
  const resolvedCount = annotations.length - openCount;

  const handleSendRevision = () => {
    const openItems = numberedAnnotations.filter(({ item }) => item.status === 'Open');
    const lines = openItems.map(
      ({ item, index }) => `- Trang ${item.pageNumber} (#${index}): ${item.content}`,
    );
    const header = `Cần chỉnh sửa tệp "${file.fileName}" (${openItems.length} điểm đánh dấu):`;
    const summary = [header, ...lines].join('\n').slice(0, 1000);
    onSendRevisionRequest?.(summary);
    onClose();
  };

  const dragPreviewRect = dragState
    ? {
        left: Math.min(dragState.startX, dragState.currentX),
        top: Math.min(dragState.startY, dragState.currentY),
        width: Math.abs(dragState.currentX - dragState.startX),
        height: Math.abs(dragState.currentY - dragState.startY),
      }
    : null;

  // Khóa cuộn nền khi đang mở trình xem tệp
  useEffect(() => {
    const prevBodyOverflow = document.body.style.overflow;
    const prevHtmlOverflow = document.documentElement.style.overflow;
    document.body.style.overflow = 'hidden';
    document.documentElement.style.overflow = 'hidden';
    return () => {
      document.body.style.overflow = prevBodyOverflow;
      document.documentElement.style.overflow = prevHtmlOverflow;
    };
  }, []);

  return createPortal(
    <div
      className="fixed inset-0 !m-0 z-[95] flex items-center justify-center bg-slate-950/70 p-2 sm:p-4"
      onClick={onClose}
    >
      <section
        role="dialog"
        aria-modal="true"
        aria-labelledby="doc-annotation-title"
        className="flex h-[92vh] w-full max-w-[1440px] flex-col overflow-hidden rounded-2xl bg-white shadow-2xl"
        onClick={(event) => event.stopPropagation()}
      >
        {/* Top Toolbar */}
        <div className="flex flex-wrap items-center justify-between gap-2 border-b border-slate-200 bg-white px-4 py-3">
          <div className="min-w-0">
            <h2
              id="doc-annotation-title"
              className="truncate text-sm font-bold text-slate-900"
            >
              {file.fileName}
            </h2>
            <p className="mt-0.5 text-xs text-slate-500">
              {file.contentType} · {formatSize(file.sizeBytes)}
              {openCount > 0 && (
                <span className="ml-2 inline-flex rounded-full bg-amber-100 px-2 py-0.5 text-[11px] font-semibold text-amber-800">
                  {openCount} ghi chú cần sửa
                </span>
              )}
            </p>
          </div>

          <div className="flex flex-wrap items-center gap-2">
            {previewKind && canAnnotate && (
              <button
                type="button"
                onClick={() => {
                  setIsAnnotateMode((prev) => !prev);
                  setDragState(null);
                }}
                className={`inline-flex items-center gap-1.5 rounded-lg border px-3 py-1.5 text-xs font-semibold transition ${
                  isAnnotateMode
                    ? 'border-amber-400 bg-amber-50 text-amber-900'
                    : 'border-slate-300 bg-white text-slate-700 hover:bg-slate-50'
                }`}
              >
                {isAnnotateMode ? (
                  <>
                    <MessageSquarePlus className="h-3.5 w-3.5" />
                    Đang bật đánh dấu
                  </>
                ) : (
                  <>
                    <MousePointerClick className="h-3.5 w-3.5" />
                    Bật đánh dấu
                  </>
                )}
              </button>
            )}

            {previewKind === 'pdf' && (
              <div className="flex items-center gap-1 rounded-lg border border-slate-200 bg-slate-50 px-1 py-0.5">
                <button
                  type="button"
                  disabled={pageNumber <= 1}
                  onClick={() => setPageNumber((p) => Math.max(1, p - 1))}
                  className="rounded p-1 text-slate-600 hover:bg-white disabled:opacity-40"
                  aria-label="Trang trước"
                >
                  <ChevronLeft className="h-4 w-4" />
                </button>
                <span className="min-w-[68px] text-center text-xs font-medium text-slate-700">
                  Trang {pageNumber}/{totalPages}
                </span>
                <button
                  type="button"
                  disabled={pageNumber >= totalPages}
                  onClick={() => setPageNumber((p) => Math.min(totalPages, p + 1))}
                  className="rounded p-1 text-slate-600 hover:bg-white disabled:opacity-40"
                  aria-label="Trang sau"
                >
                  <ChevronRight className="h-4 w-4" />
                </button>
                <span className="mx-1 h-4 w-px bg-slate-200" />
                <button
                  type="button"
                  onClick={() => setZoom((z) => Math.max(0.6, Number((z - 0.15).toFixed(2))))}
                  className="rounded p-1 text-slate-600 hover:bg-white"
                  aria-label="Thu nhỏ"
                >
                  <ZoomOut className="h-4 w-4" />
                </button>
                <span className="min-w-[42px] text-center text-xs font-medium text-slate-700">
                  {Math.round(zoom * 100)}%
                </span>
                <button
                  type="button"
                  onClick={() => setZoom((z) => Math.min(2.2, Number((z + 0.15).toFixed(2))))}
                  className="rounded p-1 text-slate-600 hover:bg-white"
                  aria-label="Phóng to"
                >
                  <ZoomIn className="h-4 w-4" />
                </button>
              </div>
            )}

            <button
              type="button"
              onClick={() => void handleDownload()}
              className="inline-flex items-center gap-1.5 rounded-lg border border-slate-300 px-3 py-1.5 text-xs font-semibold text-slate-700 hover:bg-slate-50"
            >
              <Download className="h-3.5 w-3.5" />
              Tải tệp
            </button>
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

        {/* Main Split Area */}
        <div className="flex min-h-0 flex-1 flex-col lg:flex-row">
          {/* Document Viewer Canvas */}
          <div className="flex min-h-0 flex-1 flex-col bg-slate-100">
            {isAnnotateMode && previewKind && (
              <div className="border-b border-amber-200 bg-amber-50/90 px-4 py-1.5 text-xs text-amber-900">
                <strong>Mẹo:</strong> Bấm trực tiếp lên tài liệu để <strong>ghim chấm</strong>, hoặc <strong>kéo chuột</strong> để khoanh vùng nội dung sai lệch.
              </div>
            )}
            <div className="flex flex-1 items-start justify-center overflow-auto p-4">
              {loadingFile ? (
                <div className="my-auto flex flex-col items-center gap-2 text-sm text-slate-600">
                  <Loader2 className="h-6 w-6 animate-spin text-blue-600" />
                  <span>Đang tải nội dung tệp…</span>
                </div>
              ) : fileError ? (
                <div role="alert" className="my-auto max-w-md rounded-xl border border-red-200 bg-red-50 p-4 text-center text-sm text-red-800">
                  {fileError}
                </div>
              ) : !previewKind ? (
                <p className="my-auto text-sm text-slate-600">
                  Định dạng tệp này không hỗ trợ xem trực tiếp. Vui lòng bấm &quot;Tải tệp&quot;.
                </p>
              ) : (
                <div
                  className="relative inline-block bg-white shadow-lg"
                  style={{ userSelect: isAnnotateMode ? 'none' : 'auto' }}
                >
                  {previewKind === 'pdf' ? (
                    <canvas ref={canvasRef} className="block" />
                  ) : (
                    imageUrl && (
                      <img
                        src={imageUrl}
                        alt={file.fileName}
                        draggable={false}
                        className="block max-h-[75vh] w-auto max-w-full"
                      />
                    )
                  )}

                  {renderingPage && (
                    <div className="pointer-events-none absolute inset-0 flex items-center justify-center bg-white/50">
                      <Loader2 className="h-6 w-6 animate-spin text-blue-600" />
                    </div>
                  )}

                  {/* Annotation Overlay Layer */}
                  <div
                    ref={overlayRef}
                    onMouseDown={handleOverlayMouseDown}
                    onMouseMove={handleOverlayMouseMove}
                    onMouseUp={handleOverlayMouseUp}
                    onMouseLeave={() => dragState && handleOverlayMouseUp()}
                    className={`absolute inset-0 ${isAnnotateMode ? 'cursor-crosshair' : ''}`}
                  >
                    {/* Active drag rectangle */}
                    {dragPreviewRect && (dragPreviewRect.width > 0.5 || dragPreviewRect.height > 0.5) && (
                      <div
                        className="pointer-events-none absolute border-2 border-amber-500 bg-amber-300/25"
                        style={{
                          left: `${dragPreviewRect.left}%`,
                          top: `${dragPreviewRect.top}%`,
                          width: `${dragPreviewRect.width}%`,
                          height: `${dragPreviewRect.height}%`,
                        }}
                      />
                    )}

                    {/* Draft marker before saving */}
                    {draft && draft.pageNumber === pageNumber && (
                      draft.width && draft.height ? (
                        <div
                          className="pointer-events-none absolute border-2 border-dashed border-blue-600 bg-blue-400/20"
                          style={{
                            left: `${draft.posX}%`,
                            top: `${draft.posY}%`,
                            width: `${draft.width}%`,
                            height: `${draft.height}%`,
                          }}
                        >
                          <span className="absolute -left-3 -top-3 flex h-6 w-6 items-center justify-center rounded-full bg-blue-600 text-[11px] font-bold text-white shadow">
                            +
                          </span>
                        </div>
                      ) : (
                        <span
                          className="pointer-events-none absolute -translate-x-1/2 -translate-y-1/2 flex h-7 w-7 items-center justify-center rounded-full border-2 border-white bg-blue-600 text-xs font-bold text-white shadow-lg ring-2 ring-blue-300"
                          style={{ left: `${draft.posX}%`, top: `${draft.posY}%` }}
                        >
                          +
                        </span>
                      )
                    )}

                    {/* Saved pins / highlighted regions */}
                    {pageAnnotations.map(({ item, index }) => {
                      const isSelected = selectedId === item.id;
                      const isResolved = item.status === 'Resolved';
                      const colorBorder = isResolved
                        ? 'border-emerald-600 bg-emerald-400/15'
                        : 'border-amber-500 bg-amber-400/20';
                      const pinColor = isResolved
                        ? 'bg-emerald-600 hover:bg-emerald-700'
                        : 'bg-amber-600 hover:bg-amber-700';

                      if (item.width && item.height) {
                        return (
                          <div
                            key={item.id}
                            data-pin="true"
                            onClick={(e) => {
                              e.stopPropagation();
                              setSelectedId(item.id);
                            }}
                            title={`#${index}: ${item.content}`}
                            className={`absolute cursor-pointer rounded-sm border-2 transition ${colorBorder} ${
                              isSelected ? 'ring-2 ring-blue-500 ring-offset-1' : ''
                            }`}
                            style={{
                              left: `${item.posX}%`,
                              top: `${item.posY}%`,
                              width: `${item.width}%`,
                              height: `${item.height}%`,
                            }}
                          >
                            <span
                              className={`absolute -left-3 -top-3 flex h-6 w-6 items-center justify-center rounded-full border-2 border-white text-[11px] font-bold text-white shadow ${pinColor}`}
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
                          data-pin="true"
                          onClick={(e) => {
                            e.stopPropagation();
                            setSelectedId(item.id);
                          }}
                          title={`#${index}: ${item.content}`}
                          className={`absolute -translate-x-1/2 -translate-y-1/2 flex h-7 w-7 items-center justify-center rounded-full border-2 border-white text-xs font-bold text-white shadow-md transition ${pinColor} ${
                            isSelected ? 'scale-125 ring-2 ring-blue-500 ring-offset-1' : 'hover:scale-110'
                          }`}
                          style={{ left: `${item.posX}%`, top: `${item.posY}%` }}
                        >
                          {index}
                        </button>
                      );
                    })}
                  </div>
                </div>
              )}
            </div>
          </div>

          {/* Right Comments Sidebar */}
          <aside className="flex w-full shrink-0 flex-col border-t border-slate-200 bg-white lg:w-[360px] lg:border-l lg:border-t-0">
            <div className="border-b border-slate-200 px-4 py-3">
              <h3 className="text-sm font-bold text-slate-900">
                Ghi chú trên tệp ({annotations.length})
              </h3>
              <div className="mt-2 flex gap-1.5">
                {([
                  ['all', `Tất cả (${annotations.length})`],
                  ['Open', `Cần sửa (${openCount})`],
                  ['Resolved', `Đã xử lý (${resolvedCount})`],
                ] as const).map(([value, label]) => (
                  <button
                    key={value}
                    type="button"
                    onClick={() => setFilter(value)}
                    className={`rounded-full px-2.5 py-1 text-[11px] font-semibold transition ${
                      filter === value
                        ? 'bg-slate-900 text-white'
                        : 'bg-slate-100 text-slate-600 hover:bg-slate-200'
                    }`}
                  >
                    {label}
                  </button>
                ))}
              </div>
            </div>

            {annotationError && (
              <div role="alert" className="mx-3 mt-3 rounded-lg border border-red-200 bg-red-50 p-2.5 text-xs text-red-800">
                {annotationError}
              </div>
            )}

            {/* Draft Annotation Form */}
            {draft && (
              <form
                onSubmit={(e) => void handleSaveDraft(e)}
                className="m-3 rounded-xl border border-blue-200 bg-blue-50/60 p-3 shadow-sm"
              >
                <div className="mb-2 flex items-center justify-between text-xs font-semibold text-blue-900">
                  <span>
                    Ghi chú mới · Trang {draft.pageNumber}
                    {draft.width && draft.height ? ' (vùng khoanh)' : ' (điểm ghim)'}
                  </span>
                  <button
                    type="button"
                    onClick={() => {
                      setDraft(null);
                      setDraftText('');
                    }}
                    className="text-blue-700 hover:text-blue-900"
                    aria-label="Hủy ghi chú mới"
                  >
                    <X className="h-3.5 w-3.5" />
                  </button>
                </div>
                <textarea
                  autoFocus
                  rows={3}
                  maxLength={1000}
                  value={draftText}
                  onChange={(e) => setDraftText(e.target.value)}
                  placeholder="Mô tả nội dung sai lệch hoặc cần chỉnh sửa…"
                  className="w-full rounded-lg border border-blue-200 bg-white px-2.5 py-2 text-xs text-slate-900 focus:border-blue-500 focus:outline-none focus:ring-2 focus:ring-blue-100"
                />
                <div className="mt-2 flex justify-end gap-2">
                  <button
                    type="button"
                    onClick={() => {
                      setDraft(null);
                      setDraftText('');
                    }}
                    className="rounded-lg border border-slate-300 bg-white px-2.5 py-1 text-xs font-semibold text-slate-700 hover:bg-slate-50"
                  >
                    Hủy
                  </button>
                  <button
                    type="submit"
                    disabled={savingDraft || !draftText.trim()}
                    className="inline-flex items-center gap-1 rounded-lg bg-blue-600 px-3 py-1 text-xs font-semibold text-white hover:bg-blue-700 disabled:opacity-50"
                  >
                    {savingDraft && <Loader2 className="h-3 w-3 animate-spin" />}
                    Lưu ghi chú
                  </button>
                </div>
              </form>
            )}

            {/* Saved Comments List */}
            <div className="flex-1 overflow-y-auto p-3 space-y-2.5">
              {loadingAnnotations ? (
                <div className="py-10 text-center text-xs text-slate-500">
                  Đang tải ghi chú…
                </div>
              ) : filteredAnnotations.length === 0 ? (
                <div className="rounded-xl border border-dashed border-slate-200 bg-slate-50 p-6 text-center text-xs text-slate-500">
                  {annotations.length === 0
                    ? canAnnotate
                      ? 'Chưa có ghi chú nào. Bấm trực tiếp lên trang tài liệu để đánh dấu vị trí cần chỉnh sửa.'
                      : 'Chưa có ghi chú nào trên tệp này.'
                    : 'Không có ghi chú phù hợp bộ lọc hiện tại.'}
                </div>
              ) : (
                filteredAnnotations.map(({ item, index }) => {
                  const isSelected = selectedId === item.id;
                  const isResolved = item.status === 'Resolved';
                  const canDelete = isAdmin || (currentUserId && item.authorUserId === currentUserId);
                  return (
                    <div
                      key={item.id}
                      onClick={() => {
                        setSelectedId(item.id);
                        if (item.pageNumber !== pageNumber) setPageNumber(item.pageNumber);
                      }}
                      className={`cursor-pointer rounded-xl border p-3 transition ${
                        isSelected
                          ? 'border-blue-400 bg-blue-50/40 ring-1 ring-blue-200'
                          : isResolved
                            ? 'border-emerald-200 bg-emerald-50/30 hover:border-emerald-300'
                            : 'border-slate-200 bg-white hover:border-amber-300'
                      }`}
                    >
                      <div className="flex items-start justify-between gap-2">
                        <div className="flex items-center gap-1.5">
                          <span
                            className={`flex h-5 w-5 shrink-0 items-center justify-center rounded-full text-[10px] font-bold text-white ${
                              isResolved ? 'bg-emerald-600' : 'bg-amber-600'
                            }`}
                          >
                            {index}
                          </span>
                          <span className="text-[11px] font-semibold text-slate-700">
                            Trang {item.pageNumber}
                          </span>
                          <span
                            className={`rounded-full px-1.5 py-0.5 text-[10px] font-semibold ${
                              isResolved
                                ? 'bg-emerald-100 text-emerald-800'
                                : 'bg-amber-100 text-amber-800'
                            }`}
                          >
                            {isResolved ? 'Đã xử lý' : 'Cần sửa'}
                          </span>
                        </div>
                        <div className="flex items-center gap-1">
                          <button
                            type="button"
                            disabled={busyAnnotationId === item.id}
                            onClick={(e) => {
                              e.stopPropagation();
                              void handleToggleStatus(item);
                            }}
                            title={isResolved ? 'Mở lại ghi chú' : 'Đánh dấu đã xử lý'}
                            className={`rounded p-1 transition ${
                              isResolved
                                ? 'text-emerald-700 hover:bg-emerald-100'
                                : 'text-slate-500 hover:bg-emerald-50 hover:text-emerald-700'
                            }`}
                          >
                            {isResolved ? (
                              <RotateCcw className="h-3.5 w-3.5" />
                            ) : (
                              <CheckCircle2 className="h-3.5 w-3.5" />
                            )}
                          </button>
                          {canDelete && (
                            <button
                              type="button"
                              disabled={busyAnnotationId === item.id}
                              onClick={(e) => {
                                e.stopPropagation();
                                void handleDelete(item);
                              }}
                              title="Xóa ghi chú"
                              className="rounded p-1 text-slate-400 hover:bg-red-50 hover:text-red-600"
                            >
                              <Trash2 className="h-3.5 w-3.5" />
                            </button>
                          )}
                        </div>
                      </div>
                      <p className="mt-2 whitespace-pre-wrap break-words text-xs leading-relaxed text-slate-800">
                        {item.content}
                      </p>
                      <p className="mt-1.5 text-[10px] text-slate-500">
                        {item.authorName} · {formatTime(item.createdAt)}
                        {isResolved && item.resolvedByName && (
                          <span className="block text-emerald-700">
                            Đã xử lý bởi {item.resolvedByName}
                          </span>
                        )}
                      </p>
                    </div>
                  );
                })
              )}
            </div>

            {/* Optional footer action for Reviewers */}
            {onSendRevisionRequest && openCount > 0 && (
              <div className="border-t border-slate-200 bg-slate-50 p-3">
                <button
                  type="button"
                  onClick={handleSendRevision}
                  className="inline-flex w-full items-center justify-center gap-1.5 rounded-xl bg-amber-600 px-3 py-2.5 text-xs font-semibold text-white shadow-sm hover:bg-amber-700"
                >
                  <Send className="h-3.5 w-3.5" />
                  Đưa {openCount} ghi chú vào Yêu cầu chỉnh sửa
                </button>
              </div>
            )}
          </aside>
        </div>
      </section>
    </div>,
    document.body,
  );
};
