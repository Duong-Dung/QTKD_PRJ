import { useCallback, useEffect, useMemo, useState, type FormEvent } from "react";
import { useLocation, useNavigate, useParams, useSearchParams } from "react-router-dom";
import { ArrowLeft, Download, Eye, GitCompareArrows } from "lucide-react";
import { useAuth } from "../auth/AuthContext";
import { annotationService } from "../services/annotationService";
import { DocumentAnnotationModal } from "../components/DocumentAnnotationModal";
import { DocumentCompareModal } from "../components/DocumentCompareModal";
import {
  ApiError,
  getReviewAddendum,
  getReviewContract,
  getWorkflowAttachments,
  downloadWorkflowAttachment,
  getWorkflowTimeline,
  submitWorkflowDecision,
} from "../services/api";
import { pricingService } from "../services/pricingService";
import { customerService } from "../services/customerService";
import type {
  ReviewAddendumDto,
  ReviewContractDto,
  WorkflowAttachmentDto,
  WorkflowEntityType,
  WorkflowInboxItemDto,
  WorkflowTimelineDto,
  WorkflowTimelineStep,
} from "../types/workflow";
import type { PriceListDto } from "../types/pricing";

type ReasonAction = "reject" | "request-revision";

interface WorkflowReviewPageProps {
  onInboxChanged: () => void;
}

function errorText(error: unknown) {
  if (error instanceof ApiError || error instanceof Error) return error.message;
  return "Không thể tải thông tin hồ sơ. Vui lòng thử lại.";
}

function formatDate(value?: string | null) {
  if (!value) return "—";
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return value;
  return new Intl.DateTimeFormat("vi-VN", {
    dateStyle: "medium",
    timeZone: "Asia/Ho_Chi_Minh",
  }).format(date);
}

function formatMoney(value: number, currency: string) {
  return new Intl.NumberFormat("vi-VN", {
    style: "currency",
    currency: currency || "VND",
    maximumFractionDigits: 0,
  }).format(value);
}

function formatSize(bytes: number) {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

function getPreviewKind(file: WorkflowAttachmentDto): "pdf" | "image" | null {
  const mime = (file.contentType || "").toLowerCase();
  const name = (file.fileName || "").toLowerCase();
  if (mime === "application/pdf" || name.endsWith(".pdf")) return "pdf";
  if (
    mime === "image/jpeg" ||
    mime === "image/png" ||
    mime === "image/webp" ||
    name.endsWith(".jpg") ||
    name.endsWith(".jpeg") ||
    name.endsWith(".png") ||
    name.endsWith(".webp")
  ) {
    return "image";
  }
  return null;
}

function statusLabel(status: string) {
  const labels: Record<string, string> = {
    NotStarted: "Chưa gửi duyệt",
    Running: "Đang xử lý",
    Pending: "Chờ xử lý",
    Waiting: "Chưa đến lượt",
    Approved: "Đã duyệt",
    Rejected: "Đã từ chối",
    RevisionRequested: "Yêu cầu chỉnh sửa",
    Cancelled: "Đã hủy",
    Draft: "Bản nháp",
    Submitted: "Chờ duyệt",
    UnderReview: "Đang xem xét duyệt",
    Active: "Đang hiệu lực",
    Effective: "Đang hiệu lực",
    Superseded: "Đã thay thế",
    Expired: "Hết hiệu lực",
  };
  return labels[status] ?? status;
}

function statusClass(status: string) {
  if (status === "Approved" || status === "Active" || status === "Effective") return "bg-green-50 text-green-700";
  if (status === "Rejected" || status === "Cancelled") return "bg-red-50 text-red-700";
  if (status === "Pending" || status === "Running" || status === "UnderReview" || status === "Submitted") return "bg-amber-50 text-amber-800";
  if (status === "RevisionRequested") return "bg-orange-50 text-orange-800";
  return "bg-slate-100 text-slate-600";
}

function timelineRows(
  timeline: WorkflowTimelineDto | null,
  cancelledSteps: WorkflowTimelineStep[],
): WorkflowTimelineStep[] {
  if (!timeline) return [];
  return [
    ...timeline.completedSteps,
    ...timeline.inProgressSteps,
    ...timeline.remainingSteps,
    ...cancelledSteps,
  ].sort((a, b) => a.stepOrder - b.stepOrder);
}

export default function WorkflowReviewPage({ onInboxChanged }: WorkflowReviewPageProps) {
  const { entityType: routeEntityType = "", entityId = "" } = useParams();
  const [searchParams] = useSearchParams();
  const location = useLocation();
  const navigate = useNavigate();
  const entityType = routeEntityType as WorkflowEntityType;
  const workflowInstanceId = searchParams.get("workflowInstanceId") ?? "";
  const stepInstanceId = searchParams.get("stepInstanceId") ?? "";
  const contractId = searchParams.get("contractId");
  const inboxItem = (location.state as { inboxItem?: WorkflowInboxItemDto } | null)?.inboxItem;
  const supported = entityType === "Contract" || entityType === "Addendum" || entityType === "PriceList";

  const [contract, setContract] = useState<ReviewContractDto | null>(null);
  const [addendum, setAddendum] = useState<ReviewAddendumDto | null>(null);
  const [priceList, setPriceList] = useState<PriceListDto | null>(null);
  const [attachments, setAttachments] = useState<WorkflowAttachmentDto[]>([]);
  const [timeline, setTimeline] = useState<WorkflowTimelineDto | null>(null);
  const [cancelledSteps, setCancelledSteps] = useState<WorkflowTimelineStep[]>([]);
  const [loading, setLoading] = useState(true);
  const [documentError, setDocumentError] = useState("");
  const [timelineError, setTimelineError] = useState("");
  const [attachmentError, setAttachmentError] = useState("");
  const [decisionError, setDecisionError] = useState("");
  const [decisionNotice, setDecisionNotice] = useState("");
  const [reasonAction, setReasonAction] = useState<ReasonAction | null>(null);
  const [showRejectConfirmation, setShowRejectConfirmation] = useState(false);
  const [reason, setReason] = useState("");
  const [submitting, setSubmitting] = useState(false);
  const { user } = useAuth();
  const [previewFile, setPreviewFile] = useState<WorkflowAttachmentDto | null>(null);
  const [comparePair, setComparePair] = useState<{ oldFile: WorkflowAttachmentDto; newFile: WorkflowAttachmentDto } | null>(null);
  const [annotationCounts, setAnnotationCounts] = useState<Record<string, number>>({});

  const effectiveContractId = entityType === "Contract" ? (contract?.id ?? entityId) : contractId;
  const effectiveAddendumId = entityType === "Addendum" ? entityId : null;
  const isAdmin = Boolean(user?.roles?.includes("ADMIN"));

  useEffect(() => {
    if (!effectiveContractId || entityType === "PriceList" || attachments.length === 0) {
      setAnnotationCounts({});
      return;
    }
    let active = true;
    annotationService
      .getOpenCounts(effectiveContractId, effectiveAddendumId)
      .then((counts) => {
        if (active) setAnnotationCounts(counts);
      })
      .catch(() => {
        if (active) setAnnotationCounts({});
      });
    return () => {
      active = false;
    };
  }, [attachments.length, effectiveAddendumId, effectiveContractId, entityType]);

  const handleDownloadFile = async (file: WorkflowAttachmentDto) => {
    if (!effectiveContractId) return;
    try {
      const blob = await downloadWorkflowAttachment(
        effectiveContractId,
        file.id,
        effectiveAddendumId ?? undefined,
      );
      const url = URL.createObjectURL(blob);
      const link = document.createElement("a");
      link.href = url;
      link.download = file.fileName;
      link.click();
      window.setTimeout(() => URL.revokeObjectURL(url), 1000);
    } catch (error) {
      setAttachmentError(errorText(error));
    }
  };

  const loadReview = useCallback(async () => {
    setLoading(true);
    setDocumentError("");
    setTimelineError("");
    setAttachmentError("");
    setDecisionError("");

    const timelineTask = getWorkflowTimeline(entityType, entityId)
      .then(setTimeline)
      .catch((error: unknown) => setTimelineError(errorText(error)));

    try {
      if (entityType === "Contract") {
        const document = await getReviewContract(entityId);
        const customer = document.customerId
          ? await customerService.getCustomerById(document.customerId).catch(() => null)
          : null;
        setContract({
          ...document,
          customerTaxCode: customer?.taxCode ?? document.customerTaxCode,
        });
        setAddendum(null);
        setPriceList(null);
        try {
          setAttachments(await getWorkflowAttachments(entityId));
        } catch (error) {
          setAttachments([]);
          setAttachmentError(errorText(error));
        }
      } else if (entityType === "Addendum") {
        if (!contractId) {
          throw new Error("Thiếu mã hợp đồng gốc để mở hồ sơ phụ lục.");
        }
        const [parent, document] = await Promise.all([
          getReviewContract(contractId),
          getReviewAddendum(contractId, entityId),
        ]);
        setContract(parent);
        setAddendum(document);
        setPriceList(null);
        try {
          setAttachments(await getWorkflowAttachments(contractId, entityId));
        } catch (error) {
          setAttachments([]);
          setAttachmentError(errorText(error));
        }
      } else if (entityType === "PriceList") {
        const document = await pricingService.getById(entityId);
        setPriceList(document);
        setContract(null);
        setAddendum(null);
        setAttachments([]);
      } else {
        setContract(null);
        setAddendum(null);
        setPriceList(null);
        setDocumentError(
          "Màn hình chi tiết hiện hỗ trợ Hợp đồng, Phụ lục và Bảng giá. API nghiệp vụ cho loại hồ sơ này chưa được nối vào giao diện.",
        );
      }
    } catch (error) {
      setContract(null);
      setAddendum(null);
      setPriceList(null);
      setDocumentError(errorText(error));
    } finally {
      await timelineTask;
      setLoading(false);
    }
  }, [contractId, entityId, entityType]);

  useEffect(() => {
    void loadReview();
  }, [loadReview]);

  const rows = useMemo(
    () => timelineRows(timeline, cancelledSteps),
    [cancelledSteps, timeline],
  );
  const hasDecisionIds = Boolean(workflowInstanceId && stepInstanceId);
  const canDecide =
    supported &&
    hasDecisionIds &&
    timeline?.instanceStatus === "Running" &&
    timeline.inProgressSteps.some((step) => step.stepInstanceId === stepInstanceId);

  async function sendDecision(action: "approve" | ReasonAction, comment?: string) {
    if (!workflowInstanceId || !stepInstanceId) {
      setDecisionError("Thiếu thông tin bước duyệt. Hãy quay lại hộp thư và mở hồ sơ từ danh sách.");
      return;
    }

    setSubmitting(true);
    setDecisionError("");
    setDecisionNotice("");
    try {
      const result = await submitWorkflowDecision(
        workflowInstanceId,
        stepInstanceId,
        action,
        comment,
      );
      onInboxChanged();
      const notice =
        action === "approve"
          ? "Đã ghi nhận phê duyệt."
          : action === "reject"
            ? "Đã từ chối hồ sơ. Quy trình này đã kết thúc."
            : "Đã gửi yêu cầu chỉnh sửa. Người lập hồ sơ có thể cập nhật và trình duyệt lại.";
      setDecisionNotice(notice);
      await loadReview();
      if (result.cancelledStepInstanceIds.length > 0) {
        const cancelledIds = new Set(result.cancelledStepInstanceIds);
        setCancelledSteps(
          (timeline?.remainingSteps ?? [])
            .filter((step) => step.stepInstanceId && cancelledIds.has(step.stepInstanceId))
            .map((step) => ({ ...step, status: "Cancelled" })),
        );
      } else {
        setCancelledSteps([]);
      }
    } catch (error) {
      if (error instanceof ApiError && error.status === 403) {
        setDecisionError(
          "Bạn không còn được giao xử lý bước này hoặc tài khoản không có quyền. Danh sách hồ sơ sẽ được làm mới.",
        );
      } else if (error instanceof ApiError && error.status === 409) {
        setDecisionError(
          "Hồ sơ đã được xử lý hoặc thay đổi bởi người khác. Thông tin bên dưới đã được tải lại; hãy quay về hộp thư để tiếp tục.",
        );
      } else if (error instanceof ApiError && error.status === 422) {
        setDecisionError(
          `Chưa thể xử lý hồ sơ này: ${error.message}`,
        );
      } else {
        setDecisionError(errorText(error));
      }
      if (error instanceof ApiError && (error.status === 403 || error.status === 409)) {
        await loadReview();
        onInboxChanged();
      }
    } finally {
      setSubmitting(false);
    }
  }

  function openReasonDialog(action: ReasonAction) {
    if (action === "reject") {
      setShowRejectConfirmation(true);
      return;
    }
    setReason("");
    setDecisionError("");
    setReasonAction(action);
  }

  async function submitReason(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const trimmed = reason.trim();
    if (!trimmed) return;
    const action = reasonAction;
    if (!action) return;
    setReasonAction(null);
    await sendDecision(action, trimmed);
  }

  const documentStatus =
    priceList?.statusName ??
    addendum?.statusName ??
    contract?.statusName ??
    String(addendum?.status ?? contract?.status ?? "—");

  return (
    <div className="space-y-6 animate-fadeIn">
      <header className="flex items-center justify-between">
        <button
          type="button"
          onClick={() => navigate("/approvals")}
          aria-label="Quay lại hồ sơ cần xử lý"
          title="Quay lại"
          className="inline-flex h-9 w-9 shrink-0 items-center justify-center rounded-lg border border-slate-200 bg-white text-slate-600 shadow-sm transition hover:bg-slate-50 hover:text-slate-900"
        >
          <ArrowLeft className="h-4 w-4" />
        </button>
      </header>

      {decisionNotice && <div className="rounded-lg border border-green-200 bg-green-50 p-3 text-sm text-green-800">{decisionNotice}</div>}
      {decisionError && (
        <div role="alert" className="rounded-lg border border-red-200 bg-red-50 p-4 text-sm text-red-800">
          {decisionError}
          <button type="button" onClick={() => navigate("/approvals")} className="ml-2 font-semibold underline">Về hộp thư</button>
        </div>
      )}
      {!hasDecisionIds && (
        <div role="alert" className="rounded-lg border border-amber-200 bg-amber-50 p-3 text-sm text-amber-900">
          Thiếu thông tin bước chờ xử lý. Hãy quay về hộp thư và mở hồ sơ từ dòng được giao cho bạn.
        </div>
      )}
      {documentError && (
        <div role="alert" className="rounded-lg border border-red-200 bg-red-50 p-4 text-sm text-red-800">
          {documentError}
          <button type="button" onClick={() => void loadReview()} className="ml-2 font-semibold underline">Thử lại</button>
        </div>
      )}
      {loading ? (
        <div className="rounded-xl border border-slate-200 bg-white p-12 text-center text-slate-500">Đang tải nội dung hồ sơ…</div>
      ) : (
        <>
          {(contract || addendum || priceList) && (
            <section className="rounded-2xl border border-slate-200 bg-white p-5 shadow-sm md:p-6">
              <div className="mb-5 flex flex-wrap items-center justify-between gap-3 border-b border-slate-100 pb-4">
                <div>
                  <h2 className="text-lg font-bold text-slate-900">Nội dung hồ sơ</h2>
                </div>
                <span className={`rounded-full px-3 py-1 text-xs font-semibold ${statusClass(documentStatus)}`}>
                  {statusLabel(documentStatus)}
                </span>
              </div>
              {contract && (
                <div className="grid gap-3 sm:grid-cols-2">
                  <Info label="Số hợp đồng" value={contract.code} />
                  <Info label="Loại hợp đồng" value={contract.contractType || "Chưa phân loại"} />
                  <Info label="Tiêu đề" value={contract.title} />
                  <Info label="Khách hàng" value={contract.customerName ?? inboxItem?.customerName ?? "—"} />
                  <Info label="Mã số doanh nghiệp" value={contract.customerTaxCode || "—"} />
                  <Info label="Giá trị" value={formatMoney(contract.contractValue, contract.currency)} />
                  <Info label="Ngày hiệu lực" value={`${formatDate(contract.effectiveFrom)} – ${formatDate(contract.effectiveTo)}`} />
                  <Info
                    label={entityType === "Contract" ? "Người gửi / Phụ trách" : "Phụ trách hợp đồng"}
                    value={
                      entityType === "Contract"
                        ? (inboxItem?.submittedByFullName ?? contract.ownerName ?? "—")
                        : (contract.ownerName ?? "—")
                    }
                  />
                  <Info
                    label={entityType === "Contract" ? "Ngày gửi" : "Ngày tạo hợp đồng"}
                    value={
                      entityType === "Contract"
                        ? (inboxItem?.submittedAt ? formatDate(inboxItem.submittedAt) : "—")
                        : formatDate(contract.createdAt)
                    }
                  />
                  <Info label="Điều khoản thanh toán" value={contract.paymentTerms ?? "—"} />
                  <Info label="Điều khoản dịch vụ" value={contract.serviceTerms ?? "—"} wide />
                </div>
              )}
              {addendum && (
                <div className={`${contract ? "mt-5 border-t border-slate-100 pt-5" : ""}`}>
                  {contract && (
                    <h3 className="mb-3 text-sm font-bold text-slate-800">Thông tin phụ lục</h3>
                  )}
                  <div className="grid gap-3 sm:grid-cols-2">
                    <Info label="Mã phụ lục" value={addendum.code} />
                    <Info label="Hợp đồng gốc" value={contract?.code ?? inboxItem?.contractCode ?? "—"} />
                    <Info label="Khách hàng" value={contract?.customerName ?? inboxItem?.customerName ?? "—"} />
                    <Info label="Loại điều chỉnh" value={addendum.changeTypeName ?? addendum.changeType} />
                    <Info label="Ngày hiệu lực" value={formatDate(addendum.effectiveFrom)} />
                    <Info label="Ngày kết thúc mới" value={formatDate(addendum.newEffectiveTo)} />
                    <Info label="Người gửi" value={inboxItem?.submittedByFullName ?? "—"} />
                    <Info label="Ngày tạo phụ lục" value={formatDate(addendum.createdAt)} />
                    <Info label="Ngày gửi" value={inboxItem?.submittedAt ? formatDate(inboxItem.submittedAt) : "—"} />
                    <Info label="Điều khoản thanh toán mới" value={addendum.newPaymentTerms ?? "—"} />
                    <Info label="Nội dung điều chỉnh" value={addendum.description ?? "—"} wide />
                  </div>
                </div>
              )}
              {priceList && (
                <div className="space-y-4">
                  <div className="grid gap-3 sm:grid-cols-2">
                    <Info label="Mã bảng giá" value={priceList.code} />
                    <Info label="Hợp đồng" value={inboxItem?.contractCode ?? priceList.contractId} />
                    <Info label="Khách hàng" value={inboxItem?.customerName ?? "—"} />
                    <Info label="Tên bảng giá" value={priceList.name} />
                    <Info label="Nhóm dịch vụ" value={priceList.serviceCategory} />
                    <Info label="Hiệu lực" value={`${formatDate(priceList.validFrom)} – ${formatDate(priceList.validTo)}`} />
                    <Info label="Phiên bản" value={`v${priceList.version}`} />
                    <Info label="Người gửi" value={inboxItem?.submittedByFullName ?? "—"} />
                    <Info label="Ngày gửi" value={inboxItem?.submittedAt ? formatDate(inboxItem.submittedAt) : "—"} />
                    {priceList.rejectionReason && <Info label="Lý do từ chối / yêu cầu chỉnh sửa" value={priceList.rejectionReason} wide />}
                  </div>
                  <div className="overflow-x-auto rounded-lg border border-slate-200">
                    <table className="w-full min-w-[560px] text-left text-sm">
                      <thead className="bg-slate-50 text-xs text-slate-600"><tr><th className="px-3 py-2">Dịch vụ</th><th className="px-3 py-2">Đơn vị</th><th className="px-3 py-2 text-right">Đơn giá</th></tr></thead>
                      <tbody className="divide-y divide-slate-100">{priceList.items.map((item) => (
                        <tr key={item.id}><td className="px-3 py-2"><strong>{item.serviceCode}</strong> · {item.serviceName}</td><td className="px-3 py-2">{item.unit}</td><td className="px-3 py-2 text-right">{formatMoney(item.unitPrice, priceList.currency)}</td></tr>
                      ))}</tbody>
                    </table>
                  </div>
                </div>
              )}
            </section>
          )}

          {entityType !== "PriceList" && <section className="rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
            <div className="mb-4 flex items-center justify-between border-b border-slate-100 pb-3">
              <div>
                <h2 className="text-lg font-bold text-slate-900">Tệp đính kèm</h2>
              </div>
              <span className="rounded-full bg-slate-100 px-2.5 py-1 text-xs font-semibold text-slate-600">{attachments.length} tệp</span>
            </div>
            {attachmentError ? (
              <div role="alert" className="rounded-lg border border-amber-200 bg-amber-50 p-3 text-sm text-amber-900">
                Không thể tải danh sách tệp: {attachmentError}
              </div>
            ) : attachments.length ? (
              <ul className="divide-y divide-slate-100">
                {attachments.map((file) => {
                  const previewKind = getPreviewKind(file);
                  const openCount = annotationCounts[file.id] ?? 0;
                  const previousFile = file.previousAttachmentId
                    ? attachments.find((a) => a.id === file.previousAttachmentId)
                    : undefined;
                  const versionNum = file.version ?? 1;
                  return (
                    <li
                      key={file.id}
                      className={`flex flex-wrap items-center justify-between gap-2 py-3 ${file.isSuperseded ? "opacity-75" : ""}`}
                    >
                      <div className="min-w-0">
                        <div className="flex flex-wrap items-center gap-2">
                          <span
                            className={`inline-flex rounded px-1.5 py-0.5 text-[10px] font-bold ${
                              file.isSuperseded
                                ? "bg-slate-200 text-slate-600"
                                : "bg-blue-100 text-blue-800"
                            }`}
                          >
                            v{versionNum}
                          </span>
                          {previewKind ? (
                            <button
                              type="button"
                              onClick={() => setPreviewFile(file)}
                              className="max-w-full truncate text-left font-medium text-blue-700 hover:underline"
                            >
                              {file.fileName}
                            </button>
                          ) : (
                            <p className="truncate font-medium text-slate-800">{file.fileName}</p>
                          )}
                          {file.isSuperseded && (
                            <span className="inline-flex rounded-full bg-slate-100 px-2 py-0.5 text-[10px] font-semibold text-slate-600">
                              Bản cũ
                            </span>
                          )}
                          {openCount > 0 && (
                            <span className="inline-flex rounded-full bg-amber-100 px-2 py-0.5 text-[11px] font-semibold text-amber-800">
                              {openCount} ghi chú
                            </span>
                          )}
                        </div>
                        <p className="mt-0.5 text-xs text-slate-500">
                          {file.contentType} · {formatSize(file.sizeBytes)} · {formatDate(file.createdAt)}
                          {file.isMainDocument ? " · Tài liệu chính" : ""}
                        </p>
                        {file.changeNote && (
                          <p className="mt-1 text-xs text-emerald-700">
                            <strong>Đã cập nhật:</strong> {file.changeNote}
                          </p>
                        )}
                      </div>
                      <div className="flex flex-wrap items-center gap-2">
                        {previousFile && (
                          <button
                            type="button"
                            onClick={() => setComparePair({ oldFile: previousFile, newFile: file })}
                            className="inline-flex items-center gap-1.5 rounded-lg border border-emerald-300 bg-emerald-50 px-3 py-1.5 text-xs font-semibold text-emerald-800 hover:bg-emerald-100"
                          >
                            <GitCompareArrows className="h-3.5 w-3.5" />
                            So sánh với v{previousFile.version ?? 1}
                          </button>
                        )}
                        {previewKind && (
                          <button
                            type="button"
                            onClick={() => setPreviewFile(file)}
                            className="inline-flex items-center gap-1.5 rounded-lg border border-blue-200 bg-blue-50 px-3 py-1.5 text-xs font-semibold text-blue-700 hover:bg-blue-100"
                          >
                            <Eye className="h-3.5 w-3.5" />
                            Xem &amp; Ghi chú
                          </button>
                        )}
                        <button
                          type="button"
                          className="inline-flex items-center gap-1.5 rounded-lg border border-slate-300 px-3 py-1.5 text-xs font-semibold text-slate-700 hover:bg-slate-50"
                          onClick={() => void handleDownloadFile(file)}
                        >
                          <Download className="h-3.5 w-3.5" />
                          Tải tệp
                        </button>
                      </div>
                    </li>
                  );
                })}
              </ul>
            ) : (
              <p className="rounded-lg bg-slate-50 p-4 text-sm text-slate-500">
                {loading ? "Đang tải tệp…" : "Không có tệp đính kèm hoặc API chưa trả về danh sách tệp."}
              </p>
            )}
          </section>}

          <section className="rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
            <div className="mb-4 border-b border-slate-100 pb-3">
              <h2 className="text-lg font-bold text-slate-900">Lịch sử duyệt</h2>
              <p className="mt-1 text-xs text-slate-500">
                {timeline?.workflowDefinitionName ?? "Quy trình phê duyệt"} · {statusLabel(timeline?.instanceStatus ?? "NotStarted")}
              </p>
            </div>
            {timelineError ? (
              <p role="alert" className="rounded-lg border border-red-200 bg-red-50 p-3 text-sm text-red-700">{timelineError}</p>
            ) : rows.length ? (
              <ol className="space-y-3">
                {rows.map((step, index) => {
                  const actor =
                    step.approverFullName ??
                    step.assigneeFullName ??
                    step.plannedAssigneeFullName ??
                    step.approverUsername ??
                    step.assigneeUsername ??
                    step.plannedAssigneeUsername;
                  return (
                    <li key={step.stepInstanceId ?? `${step.stepOrder}-${index}`} className="relative flex gap-3">
                      <span className="mt-1 flex h-7 w-7 shrink-0 items-center justify-center rounded-full bg-blue-50 text-xs font-bold text-blue-800">{step.stepOrder}</span>
                      <div className="min-w-0 flex-1 rounded-lg border border-slate-200 p-3">
                        <div className="flex flex-wrap items-center justify-between gap-2">
                          <p className="font-semibold text-slate-800">{step.stepName}</p>
                          <span className={`rounded-full px-2.5 py-1 text-xs font-semibold ${statusClass(step.status)}`}>{statusLabel(step.status)}</span>
                        </div>
                        <p className="mt-1 text-xs text-slate-500">
                          {actor ? `Người xử lý: ${actor}` : "Chưa có thông tin người xử lý"}
                          {step.actedAt ? ` · ${formatDate(step.actedAt)}` : ""}
                        </p>
                        {step.comment && <p className="mt-2 whitespace-pre-wrap text-sm text-slate-700">{step.comment}</p>}
                      </div>
                    </li>
                  );
                })}
              </ol>
            ) : (
              <p className="rounded-lg bg-slate-50 p-4 text-sm text-slate-500">Chưa có lịch sử hoặc tiến độ duyệt.</p>
            )}
          </section>

          {canDecide && (
            <section className="flex flex-wrap justify-end gap-3 rounded-xl border border-slate-200 bg-white p-4 shadow-sm">
              <button
                type="button"
                disabled={submitting}
                onClick={() => void sendDecision("approve")}
                className="rounded-lg bg-green-700 px-5 py-2.5 text-sm font-bold text-white hover:bg-green-800 disabled:opacity-50"
              >
                {submitting ? "Đang gửi…" : "Duyệt"}
              </button>
              <button
                type="button"
                disabled={submitting}
                onClick={() => openReasonDialog("request-revision")}
                className="rounded-lg border border-amber-400 bg-amber-50 px-5 py-2.5 text-sm font-bold text-amber-900 hover:bg-amber-100 disabled:opacity-50"
              >
                Yêu cầu chỉnh sửa
              </button>
              <button
                type="button"
                disabled={submitting}
                onClick={() => openReasonDialog("reject")}
                className="rounded-lg bg-red-700 px-5 py-2.5 text-sm font-bold text-white hover:bg-red-800 disabled:opacity-50"
              >
                Từ chối
              </button>
            </section>
          )}
          {supported && timeline?.instanceStatus === "Running" && !canDecide && !decisionError && (
            <div className="rounded-lg border border-amber-200 bg-amber-50 p-3 text-sm text-amber-900">
              Bước hiện tại không còn chờ xử lý trong phiên này. Hãy quay lại hộp thư và làm mới danh sách.
            </div>
          )}
        </>
      )}

      {reasonAction && (
        <div className="fixed inset-0 z-[80] flex items-center justify-center bg-slate-950/50 p-4">
          <form onSubmit={submitReason} className="w-full max-w-lg space-y-4 rounded-2xl bg-white p-6 shadow-2xl">
            <div>
              <h2 className="text-lg font-bold text-slate-900">
                {reasonAction === "reject" ? "Từ chối hồ sơ" : "Yêu cầu chỉnh sửa"}
              </h2>
              <p className="mt-1 text-sm text-slate-600">
                {reasonAction === "reject"
                  ? "Từ chối sẽ kết thúc quy trình hiện tại. Vui lòng ghi rõ lý do."
                  : "Vui lòng nêu rõ nội dung cần bổ sung hoặc chỉnh sửa."}
              </p>
            </div>
            <label className="block text-sm font-semibold text-slate-700">
              Lý do bắt buộc
              <textarea
                autoFocus
                required
                minLength={1}
                maxLength={1000}
                rows={5}
                value={reason}
                onChange={(event) => setReason(event.target.value)}
                className="mt-1.5 w-full resize-y rounded-lg border border-slate-300 px-3 py-2 font-normal focus:border-blue-600 focus:outline-none focus:ring-2 focus:ring-blue-100"
                placeholder="Nhập lý do (tối đa 1000 ký tự)"
              />
              <span className="mt-1 block text-right text-xs font-normal text-slate-400">{reason.length}/1000</span>
            </label>
            <div className="flex justify-end gap-3 border-t border-slate-100 pt-4">
              <button type="button" onClick={() => setReasonAction(null)} className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700">Hủy</button>
              <button type="submit" disabled={!reason.trim() || submitting} className={`rounded-lg px-4 py-2 text-sm font-semibold text-white disabled:opacity-50 ${reasonAction === "reject" ? "bg-red-700 hover:bg-red-800" : "bg-amber-700 hover:bg-amber-800"}`}>
                {reasonAction === "reject" ? "Xác nhận từ chối" : "Gửi yêu cầu chỉnh sửa"}
              </button>
            </div>
          </form>
        </div>
      )}

      {showRejectConfirmation && (
        <div className="fixed inset-0 z-[90] flex items-center justify-center bg-slate-950/50 p-4">
          <section
            role="alertdialog"
            aria-modal="true"
            aria-labelledby="reject-confirm-title"
            aria-describedby="reject-confirm-description"
            className="w-full max-w-md rounded-2xl bg-white p-6 shadow-2xl"
          >
            <div className="flex items-start gap-4">
              <div className="flex h-11 w-11 shrink-0 items-center justify-center rounded-full bg-red-100 text-xl font-bold text-red-700" aria-hidden="true">!</div>
              <div>
                <h2 id="reject-confirm-title" className="text-lg font-bold text-slate-900">Xác nhận từ chối hồ sơ</h2>
                <p id="reject-confirm-description" className="mt-2 text-sm leading-6 text-slate-600">
                  Từ chối sẽ kết thúc quy trình hiện tại và hồ sơ không thể được gửi lại. Bạn có chắc chắn muốn tiếp tục?
                </p>
              </div>
            </div>
            <div className="mt-6 flex justify-end gap-3 border-t border-slate-100 pt-4">
              <button
                type="button"
                onClick={() => setShowRejectConfirmation(false)}
                className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700 hover:bg-slate-50"
              >Hủy</button>
              <button
                type="button"
                onClick={() => {
                  setShowRejectConfirmation(false);
                  setReason("");
                  setDecisionError("");
                  setReasonAction("reject");
                }}
                className="rounded-lg bg-red-700 px-4 py-2 text-sm font-semibold text-white hover:bg-red-800"
              >Tiếp tục từ chối</button>
            </div>
          </section>
        </div>
      )}
      {previewFile && effectiveContractId && (
        <DocumentAnnotationModal
          contractId={effectiveContractId}
          addendumId={effectiveAddendumId}
          workflowInstanceId={workflowInstanceId || null}
          file={previewFile}
          currentUserId={user?.id}
          isAdmin={isAdmin}
          canAnnotate
          onClose={() => setPreviewFile(null)}
          onAnnotationsChanged={(attachmentId, openCount) => {
            setAnnotationCounts((prev) =>
              prev[attachmentId] === openCount ? prev : { ...prev, [attachmentId]: openCount },
            );
          }}
          onSendRevisionRequest={
            canDecide
              ? (summary) => {
                  setReason(summary);
                  setDecisionError("");
                  setReasonAction("request-revision");
                }
              : undefined
          }
        />
      )}
      {comparePair && effectiveContractId && (
        <DocumentCompareModal
          contractId={effectiveContractId}
          addendumId={effectiveAddendumId}
          oldFile={comparePair.oldFile}
          newFile={comparePair.newFile}
          onClose={() => setComparePair(null)}
        />
      )}
    </div>
  );
}

function Info({ label, value, wide = false }: { label: string; value: string; wide?: boolean }) {
  return (
    <div className={`${wide ? "sm:col-span-2" : ""} min-w-0 rounded-lg border border-slate-100 bg-slate-50/70 p-3.5`}>
      <p className="text-[11px] font-bold uppercase tracking-[0.08em] text-slate-500">{label}</p>
      <p className="mt-1.5 break-words whitespace-pre-wrap text-sm leading-relaxed text-slate-900">{value}</p>
    </div>
  );
}
