import React, { useEffect, useMemo, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import * as pdfjsLib from 'pdfjs-dist';
import pdfWorkerUrl from 'pdfjs-dist/build/pdf.worker.min.mjs?url';
import {
  ChevronLeft,
  ChevronRight,
  GitCompareArrows,
  Link2,
  Link2Off,
  Loader2,
  MessageSquarePlus,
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

export interface CompareFileInfo {
  id: string;
  fileName: string;
  contentType: string;
  sizeBytes: number;
  version?: number;
  isSuperseded?: boolean;
  changeNote?: string | null;
}

interface DocumentCompareModalProps {
  contractId: string;
  addendumId?: string | null;
  oldFile: CompareFileInfo;
  newFile: CompareFileInfo;
  allFiles?: CompareFileInfo[];
  workflowInstanceId?: string | null;
  currentUserId?: string;
  isAdmin?: boolean;
  canAnnotateNew?: boolean;
  onAnnotationsChanged?: (attachmentId: string, openCount: number) => void;
  onSendRevisionRequest?: (summary: string) => void;
  onClose: () => void;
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

function clampPct(value: number) {
  return Math.max(0, Math.min(100, Number(value.toFixed(3))));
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
  selectableFiles?: CompareFileInfo[];
  onSelectFile?: (file: CompareFileInfo) => void;
  label: string;
  tone: 'old' | 'new';
  zoom: number;
  pageNumber: number;
  onPageChange: (page: number) => void;
  annotations?: AttachmentAnnotationDto[];
  selectedAnnotationId?: string | null;
  onSelectAnnotation?: (id: string) => void;
  canAnnotate?: boolean;
  draft?: DraftMarker | null;
  onDraftChange?: (draft: DraftMarker | null) => void;
}

const ComparePane: React.FC<PaneViewerProps> = ({
  contractId,
  addendumId = null,
  file,
  selectableFiles = [],
  onSelectFile,
  label,
  tone,
  zoom,
  pageNumber,
  onPageChange,
  annotations = [],
  selectedAnnotationId = null,
  onSelectAnnotation,
  canAnnotate = false,
  draft = null,
  onDraftChange,
}) => {
  const previewKind = useMemo(() => getPreviewKind(file), [file]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [pdfDoc, setPdfDoc] = useState<pdfjsLib.PDFDocumentProxy | null>(null);
  const [totalPages, setTotalPages] = useState(1);
  const [imageUrl, setImageUrl] = useState<string | null>(null);
  const [dragState, setDragState] = useState<DragState | null>(null);
  const canvasRef = useRef<HTMLCanvasElement | null>(null);
  const overlayRef = useRef<HTMLDivElement | null>(null);
  const renderTaskRef = useRef<pdfjsLib.RenderTask | null>(null);

  const safePage = Math.max(1, Math.min(pageNumber, totalPages));

  const toRelativePct = (clientX: number, clientY: number) => {
    const rect = overlayRef.current?.getBoundingClientRect();
    if (!rect || rect.width === 0 || rect.height === 0) return null;
    return {
      x: clampPct(((clientX - rect.left) / rect.width) * 100),
      y: clampPct(((clientY - rect.top) / rect.height) * 100),
    };
  };

  const handleOverlayMouseDown = (e: React.MouseEvent<HTMLDivElement>) => {
    if (!canAnnotate || !onDraftChange || e.button !== 0) return;
    if ((e.target as HTMLElement).closest('[data-pin="true"]')) return;
    const pt = toRelativePct(e.clientX, e.clientY);
    if (!pt) return;
    e.preventDefault();
    setDragState({ startX: pt.x, startY: pt.y, currentX: pt.x, currentY: pt.y });
  };

  const handleOverlayMouseMove = (e: React.MouseEvent<HTMLDivElement>) => {
    if (!dragState) return;
    const pt = toRelativePct(e.clientX, e.clientY);
    if (!pt) return;
    setDragState((prev) => (prev ? { ...prev, currentX: pt.x, currentY: pt.y } : null));
  };

  const handleOverlayMouseUp = () => {
    if (!dragState || !onDraftChange) return;
    const dx = Math.abs(dragState.currentX - dragState.startX);
    const dy = Math.abs(dragState.currentY - dragState.startY);
    if (dx >= 1.5 && dy >= 1.5) {
      onDraftChange({
        pageNumber: safePage,
        posX: clampPct(Math.min(dragState.startX, dragState.currentX)),
        posY: clampPct(Math.min(dragState.startY, dragState.currentY)),
        width: clampPct(dx),
        height: clampPct(dy),
      });
    } else {
      onDraftChange({
        pageNumber: safePage,
        posX: clampPct(dragState.startX),
        posY: clampPct(dragState.startY),
      });
    }
    setDragState(null);
  };

  const dragPreviewRect = dragState
    ? {
        left: Math.min(dragState.startX, dragState.currentX),
        top: Math.min(dragState.startY, dragState.currentY),
        width: Math.abs(dragState.currentX - dragState.startX),
        height: Math.abs(dragState.currentY - dragState.startY),
      }
    : null;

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
        <div className="min-w-0 flex-1">
          <div className="flex items-center gap-1.5 min-w-0">
            <span
              className={`shrink-0 rounded-full px-2 py-0.5 text-[10px] font-bold ${
                tone === 'old'
                  ? 'bg-amber-600 text-white'
                  : 'bg-emerald-600 text-white'
              }`}
            >
              {label}
            </span>
            {selectableFiles.length > 1 && onSelectFile ? (
              <select
                value={file.id}
                onChange={(e) => {
                  const chosen = selectableFiles.find((f) => f.id === e.target.value);
                  if (chosen) onSelectFile(chosen);
                }}
                aria-label={`Chọn tệp cho ${label}`}
                className="min-w-0 flex-1 max-w-[280px] truncate rounded-md border border-slate-300 bg-white px-2 py-0.5 text-xs font-semibold text-slate-900 focus:border-blue-500 focus:outline-none"
              >
                {selectableFiles.map((f) => (
                  <option key={f.id} value={f.id}>
                    v{f.version ?? 1} · {f.fileName}
                  </option>
                ))}
              </select>
            ) : (
              <p className="truncate text-xs font-semibold text-slate-900">
                {file.fileName}
              </p>
            )}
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

            {/* Annotations & optional interactive overlay */}
            {(pageAnnotations.length > 0 || canAnnotate || (draft && draft.pageNumber === safePage)) && (
              <div
                ref={overlayRef}
                onMouseDown={handleOverlayMouseDown}
                onMouseMove={handleOverlayMouseMove}
                onMouseUp={handleOverlayMouseUp}
                onMouseLeave={() => dragState && handleOverlayMouseUp()}
                className={`absolute inset-0 ${canAnnotate ? 'cursor-crosshair' : 'pointer-events-none'}`}
              >
                {dragPreviewRect && (dragPreviewRect.width > 0.5 || dragPreviewRect.height > 0.5) && (
                  <div
                    className="pointer-events-none absolute border-2 border-blue-500 bg-blue-300/25"
                    style={{
                      left: `${dragPreviewRect.left}%`,
                      top: `${dragPreviewRect.top}%`,
                      width: `${dragPreviewRect.width}%`,
                      height: `${dragPreviewRect.height}%`,
                    }}
                  />
                )}

                {draft && draft.pageNumber === safePage && (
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
                      <span className="absolute -left-2.5 -top-2.5 flex h-5 w-5 items-center justify-center rounded-full bg-blue-600 text-[10px] font-bold text-white shadow">
                        +
                      </span>
                    </div>
                  ) : (
                    <span
                      className="pointer-events-none absolute -translate-x-1/2 -translate-y-1/2 flex h-6 w-6 items-center justify-center rounded-full border-2 border-white bg-blue-600 text-[11px] font-bold text-white shadow-lg ring-2 ring-blue-300"
                      style={{ left: `${draft.posX}%`, top: `${draft.posY}%` }}
                    >
                      +
                    </span>
                  )
                )}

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
                        data-pin="true"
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
                        onClick={(e) => {
                          e.stopPropagation();
                          onSelectAnnotation?.(item.id);
                        }}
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
                      data-pin="true"
                      title={`#${index}: ${item.content}`}
                      onClick={(e) => {
                        e.stopPropagation();
                        onSelectAnnotation?.(item.id);
                      }}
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
  allFiles,
  workflowInstanceId = null,
  currentUserId,
  isAdmin = false,
  canAnnotateNew = false,
  onAnnotationsChanged,
  onSendRevisionRequest,
  onClose,
}) => {
  const [activeOldFile, setActiveOldFile] = useState<CompareFileInfo>(oldFile);
  const [activeNewFile, setActiveNewFile] = useState<CompareFileInfo>(newFile);
  const [syncPages, setSyncPages] = useState(true);
  const [oldPage, setOldPage] = useState(1);
  const [newPage, setNewPage] = useState(1);
  const [zoom, setZoom] = useState(0.85);
  const [oldAnnotations, setOldAnnotations] = useState<AttachmentAnnotationDto[]>([]);
  const [newAnnotations, setNewAnnotations] = useState<AttachmentAnnotationDto[]>([]);
  const [selectedOldId, setSelectedOldId] = useState<string | null>(null);
  const [selectedNewId, setSelectedNewId] = useState<string | null>(null);
  const [annotateMode, setAnnotateMode] = useState(canAnnotateNew);
  const [draft, setDraft] = useState<DraftMarker | null>(null);
  const [draftText, setDraftText] = useState('');
  const [savingDraft, setSavingDraft] = useState(false);
  const [annotateError, setAnnotateError] = useState('');
  const [bottomTab, setBottomTab] = useState<'old' | 'new'>('old');

  const filePool = useMemo(() => {
    const source = allFiles && allFiles.length > 0 ? allFiles : [oldFile, newFile];
    const seen = new Set<string>();
    return source.filter((f) => {
      if (seen.has(f.id)) return false;
      seen.add(f.id);
      return true;
    });
  }, [allFiles, newFile, oldFile]);

  const oldSelectableFiles = useMemo(
    () =>
      filePool
        .filter(
          (f) =>
            f.id === oldFile.id ||
            (f.id !== newFile.id && ((f.version ?? 1) <= 1 || Boolean(f.isSuperseded))),
        )
        .sort((a, b) => (a.version ?? 1) - (b.version ?? 1)),
    [filePool, newFile.id, oldFile.id],
  );

  const newSelectableFiles = useMemo(
    () =>
      filePool
        .filter(
          (f) =>
            f.id === newFile.id ||
            (f.id !== oldFile.id && (f.version ?? 1) >= 2 && !f.isSuperseded),
        )
        .sort((a, b) => (b.version ?? 1) - (a.version ?? 1)),
    [filePool, newFile.id, oldFile.id],
  );

  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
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

  useEffect(() => {
    let active = true;
    setSelectedOldId(null);
    annotationService
      .list(contractId, activeOldFile.id, addendumId)
      .then((items) => {
        if (active) setOldAnnotations(items);
      })
      .catch(() => {
        if (active) setOldAnnotations([]);
      });
    return () => {
      active = false;
    };
  }, [addendumId, contractId, activeOldFile.id]);

  useEffect(() => {
    let active = true;
    setSelectedNewId(null);
    setDraft(null);
    setDraftText('');
    setAnnotateError('');
    annotationService
      .list(contractId, activeNewFile.id, addendumId)
      .then((items) => {
        if (active) {
          setNewAnnotations(items);
          onAnnotationsChanged?.(
            activeNewFile.id,
            items.filter((x) => x.status === 'Open').length,
          );
        }
      })
      .catch(() => {
        if (active) setNewAnnotations([]);
      });
    return () => {
      active = false;
    };
  }, [addendumId, contractId, activeNewFile.id, onAnnotationsChanged]);

  const handleSaveDraft = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!draft) return;
    const trimmed = draftText.trim();
    if (!trimmed) return;
    setSavingDraft(true);
    setAnnotateError('');
    try {
      const created = await annotationService.create(
        contractId,
        activeNewFile.id,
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
      setNewAnnotations((prev) => {
        const next = [...prev, created].sort(
          (a, b) => a.pageNumber - b.pageNumber || a.createdAt.localeCompare(b.createdAt),
        );
        onAnnotationsChanged?.(
          activeNewFile.id,
          next.filter((x) => x.status === 'Open').length,
        );
        return next;
      });
      setSelectedNewId(created.id);
      setBottomTab('new');
      setDraft(null);
      setDraftText('');
    } catch (err) {
      setAnnotateError(errMsg(err, 'Không thể lưu ghi chú trên bản mới.'));
    } finally {
      setSavingDraft(false);
    }
  };

  const handleDeleteNewAnnotation = async (id: string) => {
    setAnnotateError('');
    try {
      await annotationService.remove(contractId, activeNewFile.id, id, addendumId);
      setNewAnnotations((prev) => {
        const next = prev.filter((x) => x.id !== id);
        onAnnotationsChanged?.(
          activeNewFile.id,
          next.filter((x) => x.status === 'Open').length,
        );
        return next;
      });
      if (selectedNewId === id) setSelectedNewId(null);
    } catch (err) {
      setAnnotateError(errMsg(err, 'Không thể xóa ghi chú.'));
    }
  };

  const openNewAnnotations = useMemo(
    () => newAnnotations.filter((x) => x.status === 'Open'),
    [newAnnotations],
  );

  const handleSendRevision = () => {
    const lines = newAnnotations
      .map((item, idx) => ({ item, idx: idx + 1 }))
      .filter(({ item }) => item.status === 'Open')
      .map(({ item, idx }) => `- Trang ${item.pageNumber} (#${idx}): ${item.content}`);
    const header = `Cần chỉnh sửa tệp "${activeNewFile.fileName}" (${lines.length} điểm đánh dấu):`;
    const summary = [header, ...lines].join('\n').slice(0, 1000);
    onSendRevisionRequest?.(summary);
    onClose();
  };

  const handleOldPageChange = (page: number) => {
    setOldPage(page);
    if (syncPages) setNewPage(page);
  };

  const handleNewPageChange = (page: number) => {
    setNewPage(page);
    if (syncPages) setOldPage(page);
  };

  // Khóa cuộn nền khi đang mở trình so sánh tệp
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
      className="fixed inset-0 !m-0 z-[96] flex items-center justify-center bg-slate-950/75 p-2 sm:p-4"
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
                Đối chiếu bản cũ (v{activeOldFile.version ?? 1}) ↔ bản mới (v{activeNewFile.version ?? 2})
              </h2>
              <p className="text-[11px] text-slate-500">
                {filePool.length > 2
                  ? 'Dùng ô chọn tệp ở đầu mỗi khung để chuyển đổi nhanh giữa các tệp.'
                  : 'Bên trái giữ nguyên các điểm đã đánh dấu ở lần duyệt trước để bạn kiểm tra nhanh bên phải.'}
              </p>
            </div>
          </div>

          <div className="flex flex-wrap items-center gap-2">
            {canAnnotateNew && (
              <button
                type="button"
                onClick={() => {
                  setAnnotateMode((prev) => !prev);
                  setDraft(null);
                }}
                className={`inline-flex items-center gap-1.5 rounded-lg border px-2.5 py-1.5 text-xs font-semibold transition ${
                  annotateMode
                    ? 'border-amber-400 bg-amber-50 text-amber-900'
                    : 'border-slate-300 bg-white text-slate-600 hover:bg-slate-50'
                }`}
              >
                <MessageSquarePlus className="h-3.5 w-3.5" />
                {annotateMode ? 'Đang bật ghi chú bản mới' : 'Ghi chú bản mới'}
              </button>
            )}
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
            file={activeOldFile}
            selectableFiles={oldSelectableFiles}
            onSelectFile={(f) => {
              setActiveOldFile(f);
              setOldPage(1);
            }}
            label={`Bản cũ v${activeOldFile.version ?? 1}`}
            tone="old"
            zoom={zoom}
            pageNumber={oldPage}
            onPageChange={handleOldPageChange}
            annotations={oldAnnotations}
            selectedAnnotationId={selectedOldId}
            onSelectAnnotation={(id) => {
              setSelectedOldId(id);
              setBottomTab('old');
              const found = oldAnnotations.find((a) => a.id === id);
              if (found) handleOldPageChange(found.pageNumber);
            }}
          />
          <ComparePane
            contractId={contractId}
            addendumId={addendumId}
            file={activeNewFile}
            selectableFiles={newSelectableFiles}
            onSelectFile={(f) => {
              setActiveNewFile(f);
              setNewPage(1);
            }}
            label={`Bản mới v${activeNewFile.version ?? 2}`}
            tone="new"
            zoom={zoom}
            pageNumber={newPage}
            onPageChange={handleNewPageChange}
            annotations={newAnnotations}
            selectedAnnotationId={selectedNewId}
            onSelectAnnotation={(id) => {
              setSelectedNewId(id);
              setBottomTab('new');
              const found = newAnnotations.find((a) => a.id === id);
              if (found) handleNewPageChange(found.pageNumber);
            }}
            canAnnotate={canAnnotateNew && annotateMode}
            draft={draft}
            onDraftChange={(marker) => {
              setDraft(marker);
              setDraftText('');
              setAnnotateError('');
            }}
          />
        </div>

        {/* Inline draft box when annotating directly on new version */}
        {draft && (
          <form
            onSubmit={(e) => void handleSaveDraft(e)}
            className="border-t border-blue-200 bg-blue-50 px-4 py-2.5 flex flex-wrap items-center gap-2"
          >
            <span className="shrink-0 rounded-full bg-blue-600 px-2.5 py-0.5 text-[11px] font-bold text-white">
              Ghi chú mới · Tr.{draft.pageNumber}
            </span>
            <input
              autoFocus
              type="text"
              maxLength={1000}
              value={draftText}
              onChange={(e) => setDraftText(e.target.value)}
              placeholder="Nhập nội dung cần chỉnh sửa trên bản mới…"
              className="min-w-[220px] flex-1 rounded-lg border border-blue-300 bg-white px-3 py-1.5 text-xs text-slate-900 focus:border-blue-500 focus:outline-none"
            />
            <button
              type="button"
              onClick={() => {
                setDraft(null);
                setDraftText('');
              }}
              className="rounded-lg border border-slate-300 bg-white px-3 py-1.5 text-xs font-semibold text-slate-700 hover:bg-slate-50"
            >
              Hủy
            </button>
            <button
              type="submit"
              disabled={savingDraft || !draftText.trim()}
              className="inline-flex items-center gap-1 rounded-lg bg-blue-600 px-3 py-1.5 text-xs font-semibold text-white hover:bg-blue-700 disabled:opacity-50"
            >
              {savingDraft && <Loader2 className="h-3 w-3 animate-spin" />}
              Lưu ghi chú
            </button>
          </form>
        )}

        {annotateError && (
          <div role="alert" className="border-t border-red-200 bg-red-50 px-4 py-2 text-xs text-red-800">
            {annotateError}
          </div>
        )}

        {/* Bottom strip for old & new version notes */}
        {(oldAnnotations.length > 0 || newAnnotations.length > 0) && (
          <div className="border-t border-slate-200 bg-slate-50 px-4 py-2.5 space-y-2">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <div className="flex items-center gap-1.5">
                <button
                  type="button"
                  onClick={() => setBottomTab('old')}
                  className={`rounded-full px-2.5 py-0.5 text-[11px] font-semibold transition ${
                    bottomTab === 'old'
                      ? 'bg-amber-600 text-white'
                      : 'bg-white border border-amber-200 text-amber-800 hover:bg-amber-50'
                  }`}
                >
                  Góp ý bản cũ ({oldAnnotations.length})
                </button>
                <button
                  type="button"
                  onClick={() => setBottomTab('new')}
                  className={`rounded-full px-2.5 py-0.5 text-[11px] font-semibold transition ${
                    bottomTab === 'new'
                      ? 'bg-blue-600 text-white'
                      : 'bg-white border border-blue-200 text-blue-800 hover:bg-blue-50'
                  }`}
                >
                  Ghi chú bản mới ({newAnnotations.length})
                </button>
              </div>
              {onSendRevisionRequest && openNewAnnotations.length > 0 && (
                <button
                  type="button"
                  onClick={handleSendRevision}
                  className="inline-flex items-center gap-1.5 rounded-lg bg-amber-600 px-3 py-1.5 text-[11px] font-semibold text-white hover:bg-amber-700"
                >
                  <Send className="h-3 w-3" />
                  Đưa {openNewAnnotations.length} ghi chú vào Yêu cầu chỉnh sửa
                </button>
              )}
            </div>

            {bottomTab === 'old' ? (
              oldAnnotations.length > 0 ? (
                <div className="flex gap-2 overflow-x-auto pb-0.5">
                  {oldAnnotations.map((item, idx) => (
                    <button
                      key={item.id}
                      type="button"
                      onClick={() => {
                        setSelectedOldId(item.id);
                        handleOldPageChange(item.pageNumber);
                      }}
                      className={`shrink-0 max-w-xs rounded-lg border px-2.5 py-1.5 text-left text-xs transition ${
                        selectedOldId === item.id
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
              ) : (
                <p className="text-xs text-slate-500">Không có ghi chú trên bản cũ.</p>
              )
            ) : newAnnotations.length > 0 ? (
              <div className="flex gap-2 overflow-x-auto pb-0.5">
                {newAnnotations.map((item, idx) => {
                  const canDel = isAdmin || (currentUserId && item.authorUserId === currentUserId);
                  return (
                    <div
                      key={item.id}
                      onClick={() => {
                        setSelectedNewId(item.id);
                        handleNewPageChange(item.pageNumber);
                      }}
                      className={`shrink-0 max-w-xs cursor-pointer flex items-center gap-1.5 rounded-lg border px-2.5 py-1.5 text-left text-xs transition ${
                        selectedNewId === item.id
                          ? 'border-blue-400 bg-blue-50 text-slate-900'
                          : 'border-slate-200 bg-white text-slate-700 hover:border-blue-300'
                      }`}
                    >
                      <span className="min-w-0 truncate">
                        <strong className="text-blue-700">#{idx + 1} · Tr.{item.pageNumber}:</strong>{' '}
                        {item.content}
                      </span>
                      {canDel && (
                        <button
                          type="button"
                          onClick={(e) => {
                            e.stopPropagation();
                            void handleDeleteNewAnnotation(item.id);
                          }}
                          title="Xóa ghi chú"
                          className="shrink-0 rounded p-0.5 text-slate-400 hover:bg-red-50 hover:text-red-600"
                        >
                          <Trash2 className="h-3 w-3" />
                        </button>
                      )}
                    </div>
                  );
                })}
              </div>
            ) : (
              <p className="text-xs text-slate-500">Chưa có ghi chú nào trên bản mới.</p>
            )}
          </div>
        )}
      </section>
    </div>,
    document.body,
  );
};
