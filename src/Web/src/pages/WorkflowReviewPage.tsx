import { useCallback, useEffect, useMemo, useRef, useState, type FormEvent } from "react";
import { useLocation, useNavigate, useParams, useSearchParams } from "react-router-dom";
import { ArrowLeft, ChevronDown, ChevronUp, Download, Eye, FilePenLine, FileText, GitCompareArrows, History, Layers, Loader2, Paperclip } from "lucide-react";
import { useAuth } from "../auth/AuthContext";
import { annotationService } from "../services/annotationService";
import { DocumentAnnotationModal } from "../components/DocumentAnnotationModal";
import { DocumentCompareModal } from "../components/DocumentCompareModal";
import { RichTextViewer } from "../components/RichTextEditor";
import {
  ApiError,
  getReviewAddendum,
  getReviewContract,
  getWorkflowAttachments,
  downloadWorkflowAttachment,
  getWorkflowTimeline,
  submitWorkflowDecision,
} from "../services/api";
import { contractService } from "../services/contractService";
import { pricingService } from "../services/pricingService";
import { paymentService } from "../services/paymentService";
import { customerService } from "../services/customerService";
import type { ContractAddendum } from "../types/contract";
import type { PaymentStatementDto } from "../types/payment";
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
    day: "2-digit",
    month: "2-digit",
    year: "numeric",
    timeZone: "Asia/Ho_Chi_Minh",
  }).format(date);
}

function changeTypeLabel(raw?: string | null) {
  switch (raw) {
    case "PriceChange":
      return "Điều chỉnh đơn giá";
    case "ExtendTerm":
      return "Gia hạn thời hạn";
    case "PaymentTerms":
      return "Đổi điều khoản thanh toán";
    case "AddService":
      return "Bổ sung dịch vụ";
    default:
      return raw || "—";
  }
}

function parsePaymentTerms(raw?: string | null): { chips: string[]; detail: string } {
  const text = (raw ?? "").trim();
  if (!text) return { chips: [], detail: "" };
  const pipeIdx = text.indexOf("|");
  if (pipeIdx === -1) return { chips: [], detail: text };

  const first = text.slice(0, pipeIdx).trim();
  const rest = text.slice(pipeIdx + 1).trim();
  const dotIdx = rest.indexOf(".");
  if (dotIdx !== -1) {
    const second = rest.slice(0, dotIdx).trim();
    const detail = rest.slice(dotIdx + 1).trim();
    return {
      chips: [first, second].filter(Boolean),
      detail,
    };
  }
  return {
    chips: [first].filter(Boolean),
    detail: rest,
  };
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
  const supported =
    entityType === "Contract" ||
    entityType === "Addendum" ||
    entityType === "PriceList" ||
    entityType === "PaymentStatement";

  const [contract, setContract] = useState<ReviewContractDto | null>(null);
  const [addendum, setAddendum] = useState<ReviewAddendumDto | null>(null);
  const [priceList, setPriceList] = useState<PriceListDto | null>(null);
  const [paymentStatement, setPaymentStatement] = useState<PaymentStatementDto | null>(null);
  const [attachments, setAttachments] = useState<WorkflowAttachmentDto[]>([]);
  const [timeline, setTimeline] = useState<WorkflowTimelineDto | null>(null);
  const [cancelledSteps, setCancelledSteps] = useState<WorkflowTimelineStep[]>([]);
  const [loading, setLoading] = useState(true);
  const [serviceTermsExpanded, setServiceTermsExpanded] = useState(false);
  const [serviceTermsOverflow, setServiceTermsOverflow] = useState(false);
  const serviceTermsRef = useRef<HTMLDivElement | null>(null);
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
  const [refPreview, setRefPreview] = useState<{
    contractId: string;
    addendumId?: string | null;
    file: WorkflowAttachmentDto;
  } | null>(null);
  const [priceListContractExpanded, setPriceListContractExpanded] = useState(false);
  const [priceListAddenda, setPriceListAddenda] = useState<ContractAddendum[]>([]);
  const [priceListAddendumFiles, setPriceListAddendumFiles] = useState<Record<string, WorkflowAttachmentDto[]>>({});
  const [contractRefLoading, setContractRefLoading] = useState(false);
  const [contractRefError, setContractRefError] = useState("");
  const [contractRefLoadedId, setContractRefLoadedId] = useState<string | null>(null);
  const [comparePair, setComparePair] = useState<{ oldFile: WorkflowAttachmentDto; newFile: WorkflowAttachmentDto } | null>(null);
  const [annotationCounts, setAnnotationCounts] = useState<Record<string, number>>({});

  const effectiveContractId = entityType === "Contract" ? (contract?.id ?? entityId) : contractId;
  const effectiveAddendumId = entityType === "Addendum" ? entityId : null;
  const isAdmin = Boolean(user?.roles?.includes("ADMIN"));

  useEffect(() => {
    if (!effectiveContractId || entityType === "PriceList" || entityType === "PaymentStatement" || attachments.length === 0) {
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

  const handleDownloadRefFile = async (
    targetContractId: string,
    file: WorkflowAttachmentDto,
    targetAddendumId?: string,
  ) => {
    try {
      const blob = await downloadWorkflowAttachment(targetContractId, file.id, targetAddendumId);
      const url = URL.createObjectURL(blob);
      const link = document.createElement("a");
      link.href = url;
      link.download = file.fileName;
      link.click();
      window.setTimeout(() => URL.revokeObjectURL(url), 1000);
    } catch (error) {
      setContractRefError(errorText(error));
    }
  };

  const refContractId = priceList?.contractId ?? paymentStatement?.contractId ?? null;

  const handleTogglePriceListContract = async () => {
    const nextExpanded = !priceListContractExpanded;
    setPriceListContractExpanded(nextExpanded);
    if (!nextExpanded || !refContractId || contractRefLoadedId === refContractId) {
      return;
    }

    setContractRefLoading(true);
    setContractRefError("");
    try {
      const targetId = refContractId;
      const [parentRes, attRes, addendaRes] = await Promise.allSettled([
        getReviewContract(targetId),
        getWorkflowAttachments(targetId),
        contractService.getAddenda(targetId),
      ]);

      if (parentRes.status === "fulfilled") {
        const parent = parentRes.value;
        const customer = parent.customerId
          ? await customerService.getCustomerById(parent.customerId).catch(() => null)
          : null;
        setContract({
          ...parent,
          customerTaxCode: customer?.taxCode ?? parent.customerTaxCode,
        });
      } else {
        setContractRefError(errorText(parentRes.reason));
      }

      if (attRes.status === "fulfilled") {
        setAttachments(attRes.value);
      }

      if (addendaRes.status === "fulfilled") {
        const addendaList = addendaRes.value ?? [];
        setPriceListAddenda(addendaList);
        const fileEntries = await Promise.all(
          addendaList.map(async (item) => {
            try {
              const files = await getWorkflowAttachments(targetId, item.id);
              return [item.id, files] as const;
            } catch {
              return [item.id, [] as WorkflowAttachmentDto[]] as const;
            }
          }),
        );
        setPriceListAddendumFiles(Object.fromEntries(fileEntries));
      }

      setContractRefLoadedId(targetId);
    } finally {
      setContractRefLoading(false);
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
        setPaymentStatement(null);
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
        const customer = parent.customerId
          ? await customerService.getCustomerById(parent.customerId).catch(() => null)
          : null;
        setContract({
          ...parent,
          customerTaxCode: customer?.taxCode ?? parent.customerTaxCode,
        });
        setAddendum(document);
        setPriceList(null);
        setPaymentStatement(null);
        try {
          setAttachments(await getWorkflowAttachments(contractId, entityId));
        } catch (error) {
          setAttachments([]);
          setAttachmentError(errorText(error));
        }
      } else if (entityType === "PriceList") {
        const document = await pricingService.getById(entityId);
        setPriceList(document);
        setPaymentStatement(null);
        setContract(null);
        setAddendum(null);
        setAttachments([]);
        setPriceListAddenda([]);
        setPriceListAddendumFiles({});
        setPriceListContractExpanded(false);
        setContractRefLoadedId(null);
        setContractRefError("");
      } else if (entityType === "PaymentStatement") {
        const document = await paymentService.getById(entityId);
        setPaymentStatement(document);
        setPriceList(null);
        setContract(null);
        setAddendum(null);
        setAttachments([]);
        setPriceListAddenda([]);
        setPriceListAddendumFiles({});
        setPriceListContractExpanded(false);
        setContractRefLoadedId(null);
        setContractRefError("");
      } else {
        setContract(null);
        setAddendum(null);
        setPriceList(null);
        setPaymentStatement(null);
        setDocumentError(
          "Loại hồ sơ này chưa được hỗ trợ trên màn hình phê duyệt.",
        );
      }
    } catch (error) {
      setContract(null);
      setAddendum(null);
      setPriceList(null);
      setPaymentStatement(null);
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
    paymentStatement?.statusName ??
    priceList?.statusName ??
    addendum?.statusName ??
    contract?.statusName ??
    String(addendum?.status ?? contract?.status ?? "—");

  useEffect(() => {
    setServiceTermsExpanded(false);
    const el = serviceTermsRef.current;
    if (!el) {
      setServiceTermsOverflow(false);
      return;
    }
    const timer = window.setTimeout(() => {
      if (serviceTermsRef.current) {
        setServiceTermsOverflow(serviceTermsRef.current.scrollHeight > 140);
      }
    }, 0);
    return () => window.clearTimeout(timer);
  }, [contract?.id, contract?.serviceTerms, loading]);

  return (
    <div className="space-y-4 animate-fadeIn">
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
          {(contract || addendum || priceList || paymentStatement) && (() => {
            const paymentParsed = parsePaymentTerms(contract?.paymentTerms);

            return (
              <div className="space-y-4">
                {/* Card 1: Thông tin hợp đồng */}
                {contract && entityType !== "PriceList" && entityType !== "PaymentStatement" && (
                  <section className="rounded-2xl border border-slate-200 bg-white shadow-sm overflow-hidden">
                    <div className="flex flex-wrap items-center justify-between gap-2 border-b border-slate-100 px-5 py-3.5">
                      <div className="flex items-center gap-2">
                        <FileText className="h-4 w-4 text-blue-600 shrink-0" />
                        <h2 className="text-sm font-bold text-slate-900">Thông tin hợp đồng</h2>
                      </div>
                      <span className={`shrink-0 rounded-full px-3 py-0.5 text-xs font-semibold ${statusClass(documentStatus)}`}>
                        {statusLabel(documentStatus)}
                      </span>
                    </div>
                    <div className="p-5 space-y-5">
                      <div className="grid gap-x-8 gap-y-4 sm:grid-cols-2 lg:grid-cols-3">
                        <Info label="Mã hợp đồng" value={contract.code} bold />
                        <Info label="Tên hợp đồng" value={contract.title} />
                        <Info label="Loại hợp đồng" value={contract.contractType || ""} />
                        <Info label="Khách hàng" value={contract.customerName ?? inboxItem?.customerName ?? ""} />
                        <Info label="Mã số doanh nghiệp" value={contract.customerTaxCode || ""} fallback="Chưa cập nhật" />
                        <Info label="Giá trị hợp đồng" value={formatMoney(contract.contractValue, contract.currency)} accent />
                        <Info label="Ngày hiệu lực" value={formatDate(contract.effectiveFrom)} />
                        <Info label="Ngày hết hiệu lực" value={formatDate(contract.effectiveTo)} />
                        <Info
                          label={entityType === "Contract" ? "Ngày gửi" : "Ngày tạo hợp đồng"}
                          value={
                            entityType === "Contract"
                              ? (inboxItem?.submittedAt ? formatDate(inboxItem.submittedAt) : "")
                              : formatDate(contract.createdAt)
                          }
                        />
                        <Info
                          label={entityType === "Contract" ? "Người gửi / Phụ trách" : "Phụ trách hợp đồng"}
                          value={
                            entityType === "Contract"
                              ? (inboxItem?.submittedByFullName ?? contract.ownerName ?? "")
                              : (contract.ownerName ?? "")
                          }
                          fallback="Chưa cập nhật"
                        />
                      </div>

                      <div className="space-y-4 border-t border-slate-100 pt-4">
                        <div>
                          <h3 className="text-sm font-bold text-slate-900">Điều khoản thanh toán</h3>
                          {paymentParsed.chips.length > 0 && (
                            <div className="mt-2 flex flex-wrap items-center gap-2">
                              {paymentParsed.chips.map((chip, idx) => (
                                <span
                                  key={chip}
                                  className={`rounded-full px-2.5 py-0.5 text-xs font-semibold ${
                                    idx === 0
                                      ? "bg-blue-50 text-blue-700"
                                      : "bg-slate-100 text-slate-700"
                                  }`}
                                >
                                  {chip}
                                </span>
                              ))}
                            </div>
                          )}
                          <p className="mt-2 text-sm leading-relaxed text-slate-700">
                            {paymentParsed.detail || (contract.paymentTerms ? contract.paymentTerms : "Chưa cập nhật")}
                          </p>
                        </div>

                        <div>
                          <h3 className="text-sm font-bold text-slate-900">Điều khoản dịch vụ</h3>
                          <div className="mt-2 rounded-xl border border-slate-200 bg-slate-50/70 overflow-hidden">
                            <div
                              ref={serviceTermsRef}
                              className={`relative px-4 py-3 ${
                                !serviceTermsExpanded && serviceTermsOverflow
                                  ? "max-h-[132px] overflow-hidden"
                                  : ""
                              }`}
                            >
                              <RichTextViewer
                                value={contract.serviceTerms}
                                fallback="Chưa cập nhật"
                                className="text-sm leading-relaxed text-slate-700"
                              />
                              {!serviceTermsExpanded && serviceTermsOverflow && (
                                <div className="pointer-events-none absolute inset-x-0 bottom-0 h-12 bg-gradient-to-t from-slate-50 via-slate-50/85 to-transparent" />
                              )}
                            </div>
                            {serviceTermsOverflow && (
                              <div className="border-t border-slate-200/80 bg-white/70 px-4 py-2 text-center">
                                <button
                                  type="button"
                                  onClick={() => setServiceTermsExpanded((prev) => !prev)}
                                  className="inline-flex items-center gap-1 text-xs font-semibold text-blue-600 hover:text-blue-700 hover:underline"
                                >
                                  {serviceTermsExpanded ? (
                                    <>
                                      Thu gọn
                                      <ChevronUp className="h-3.5 w-3.5" />
                                    </>
                                  ) : (
                                    <>
                                      Xem thêm
                                      <ChevronDown className="h-3.5 w-3.5" />
                                    </>
                                  )}
                                </button>
                              </div>
                            )}
                          </div>
                        </div>
                      </div>
                    </div>
                  </section>
                )}

                {/* Card 2: Thông tin phụ lục */}
                {addendum && (
                  <section className="rounded-2xl border border-slate-200 bg-white shadow-sm overflow-hidden">
                    <div className="flex flex-wrap items-center justify-between gap-2 border-b border-slate-100 px-5 py-3.5">
                      <div className="flex items-center gap-2">
                        <FilePenLine className="h-4 w-4 text-blue-600 shrink-0" />
                        <h2 className="text-sm font-bold text-slate-900">Thông tin phụ lục</h2>
                      </div>
                      {!contract && (
                        <span className={`shrink-0 rounded-full px-3 py-0.5 text-xs font-semibold ${statusClass(documentStatus)}`}>
                          {statusLabel(documentStatus)}
                        </span>
                      )}
                    </div>
                    <div className="p-5 space-y-4">
                      <div className="grid gap-x-8 gap-y-4 sm:grid-cols-2 lg:grid-cols-3">
                        <Info label="Mã phụ lục" value={addendum.code} bold />
                        <div className="min-w-0">
                          <p className="text-xs font-medium text-slate-500">Loại điều chỉnh</p>
                          <span className="mt-1 inline-flex rounded-full bg-blue-50 px-2.5 py-0.5 text-xs font-semibold text-blue-700">
                            {changeTypeLabel(addendum.changeTypeName ?? addendum.changeType)}
                          </span>
                        </div>
                        <Info label="Người gửi" value={inboxItem?.submittedByFullName ?? ""} fallback="Chưa cập nhật" />
                        <Info label="Ngày hiệu lực" value={formatDate(addendum.effectiveFrom)} />
                        <Info label="Ngày tạo" value={formatDate(addendum.createdAt)} />
                        <Info label="Ngày gửi" value={inboxItem?.submittedAt ? formatDate(inboxItem.submittedAt) : ""} />
                        {addendum.newEffectiveTo && (
                          <Info label="Ngày kết thúc mới" value={formatDate(addendum.newEffectiveTo)} />
                        )}
                        {addendum.newPaymentTerms && (
                          <Info label="Điều khoản thanh toán mới" value={addendum.newPaymentTerms} wide />
                        )}
                      </div>
                      <div className="border-t border-slate-100 pt-3">
                        <p className="text-xs font-medium text-slate-500">Nội dung điều chỉnh</p>
                        {addendum.description?.trim() ? (
                          <div className="mt-1.5 rounded-xl border border-slate-200 bg-slate-50/60 p-3.5">
                            <RichTextViewer value={addendum.description} />
                          </div>
                        ) : (
                          <p className="mt-1 text-sm text-slate-800">—</p>
                        )}
                      </div>
                    </div>
                  </section>
                )}

                {/* Card: Bảng giá */}
                {priceList && (
                  <section className="rounded-2xl border border-slate-200 bg-white shadow-sm overflow-hidden">
                    <div className="flex flex-wrap items-center justify-between gap-2 border-b border-slate-100 px-5 py-3.5">
                      <div className="flex items-center gap-2">
                        <FileText className="h-4 w-4 text-blue-600 shrink-0" />
                        <h2 className="text-sm font-bold text-slate-900">Thông tin bảng giá</h2>
                      </div>
                      <span className={`shrink-0 rounded-full px-3 py-0.5 text-xs font-semibold ${statusClass(documentStatus)}`}>
                        {statusLabel(documentStatus)}
                      </span>
                    </div>
                    <div className="p-5 space-y-4">
                      <div className="grid gap-x-8 gap-y-4 sm:grid-cols-2 lg:grid-cols-3">
                        <Info label="Mã bảng giá" value={priceList.code} bold />
                        <Info label="Hợp đồng" value={inboxItem?.contractCode ?? priceList.contractId} />
                        <Info label="Khách hàng" value={inboxItem?.customerName ?? ""} />
                        <Info label="Tên bảng giá" value={priceList.name} />
                        <Info label="Nhóm dịch vụ" value={priceList.serviceCategory} />
                        <Info label="Hiệu lực" value={`${formatDate(priceList.validFrom)} – ${formatDate(priceList.validTo)}`} />
                        <Info label="Phiên bản" value={`v${priceList.version}`} />
                        <Info label="Người gửi" value={inboxItem?.submittedByFullName ?? ""} />
                        <Info label="Ngày gửi" value={inboxItem?.submittedAt ? formatDate(inboxItem.submittedAt) : ""} />
                        {priceList.rejectionReason && (
                          <Info label="Lý do từ chối / yêu cầu chỉnh sửa" value={priceList.rejectionReason} wide />
                        )}
                      </div>
                      <div className="overflow-x-auto rounded-lg border border-slate-200">
                        <table className="w-full min-w-[560px] text-left text-sm">
                          <thead className="border-b border-slate-200 bg-slate-50 text-xs font-semibold text-slate-600">
                            <tr>
                              <th className="px-3 py-2">Dịch vụ</th>
                              <th className="px-3 py-2">Đơn vị</th>
                              <th className="px-3 py-2 text-right">Đơn giá</th>
                            </tr>
                          </thead>
                          <tbody className="divide-y divide-slate-100">
                            {priceList.items.map((item) => (
                              <tr key={item.id}>
                                <td className="px-3 py-2"><strong>{item.serviceCode}</strong> · {item.serviceName}</td>
                                <td className="px-3 py-2">{item.unit}</td>
                                <td className="px-3 py-2 text-right tabular-nums">{formatMoney(item.unitPrice, priceList.currency)}</td>
                              </tr>
                            ))}
                          </tbody>
                        </table>
                      </div>
                    </div>
                  </section>
                )}

                {/* Card: Bảng thanh toán */}
                {paymentStatement && (
                  <section className="rounded-2xl border border-slate-200 bg-white shadow-sm overflow-hidden">
                    <div className="flex flex-wrap items-center justify-between gap-2 border-b border-slate-100 px-5 py-3.5">
                      <div className="flex items-center gap-2">
                        <FileText className="h-4 w-4 text-blue-600 shrink-0" />
                        <h2 className="text-sm font-bold text-slate-900">Thông tin bảng thanh toán</h2>
                      </div>
                      <span className={`shrink-0 rounded-full px-3 py-0.5 text-xs font-semibold ${statusClass(documentStatus)}`}>
                        {statusLabel(documentStatus)}
                      </span>
                    </div>
                    <div className="p-5 space-y-4">
                      <div className="grid gap-x-8 gap-y-4 sm:grid-cols-2 lg:grid-cols-3">
                        <Info label="Số bảng thanh toán" value={paymentStatement.statementNumber} bold />
                        <Info label="Hợp đồng" value={inboxItem?.contractCode ?? paymentStatement.contractId} />
                        <Info label="Khách hàng" value={inboxItem?.customerName ?? ""} />
                        <Info label="Kỳ thanh toán" value={`${paymentStatement.periodCode} — ${paymentStatement.periodName}`} />
                        <Info label="Người gửi" value={inboxItem?.submittedByFullName ?? ""} />
                        <Info label="Ngày gửi" value={inboxItem?.submittedAt ? formatDate(inboxItem.submittedAt) : ""} />
                        {paymentStatement.reconciledByName && (
                          <Info
                            label="Đối soát bởi (Khai thác)"
                            value={`${paymentStatement.reconciledByName}${paymentStatement.reconciledAt ? ` · ${formatDate(paymentStatement.reconciledAt)}` : ""}`}
                          />
                        )}
                        {paymentStatement.customerConfirmationNote && (
                          <Info
                            label="Ghi chú xác nhận đối soát"
                            value={paymentStatement.customerConfirmationNote}
                            wide
                          />
                        )}
                      </div>

                      <div className="overflow-x-auto rounded-lg border border-slate-200">
                        <table className="w-full min-w-[640px] text-left text-sm">
                          <thead className="border-b border-slate-200 bg-slate-50 text-xs font-semibold text-slate-600">
                            <tr>
                              <th className="px-3 py-2">Dịch vụ</th>
                              <th className="px-3 py-2">Đơn vị</th>
                              <th className="px-3 py-2 text-right">Đơn giá</th>
                              <th className="px-3 py-2 text-right">Sản lượng</th>
                              <th className="px-3 py-2 text-right">VAT</th>
                              <th className="px-3 py-2 text-right">Thành tiền</th>
                            </tr>
                          </thead>
                          <tbody className="divide-y divide-slate-100">
                            {paymentStatement.lines.map((line) => (
                              <tr key={line.id}>
                                <td className="px-3 py-2">
                                  <strong>{line.serviceCode}</strong> · {line.serviceName}
                                </td>
                                <td className="px-3 py-2">{line.unit}</td>
                                <td className="px-3 py-2 text-right tabular-nums">
                                  {formatMoney(line.unitPrice, "VND")}
                                </td>
                                <td className="px-3 py-2 text-right tabular-nums">{line.quantity}</td>
                                <td className="px-3 py-2 text-right tabular-nums">
                                  {formatMoney(line.vatAmount, "VND")}
                                </td>
                                <td className="px-3 py-2 text-right font-semibold tabular-nums">
                                  {formatMoney(line.lineTotal, "VND")}
                                </td>
                              </tr>
                            ))}
                          </tbody>
                        </table>
                      </div>

                      <div className="flex flex-col items-end gap-1 border-t border-slate-100 pt-3 text-sm">
                        <div className="flex w-full max-w-xs justify-between text-slate-600">
                          <span>Tiền dịch vụ</span>
                          <span className="font-semibold tabular-nums text-slate-900">
                            {formatMoney(paymentStatement.totalAmount, "VND")}
                          </span>
                        </div>
                        <div className="flex w-full max-w-xs justify-between text-slate-600">
                          <span>Thuế VAT</span>
                          <span className="font-semibold tabular-nums text-slate-900">
                            {formatMoney(paymentStatement.vatAmount, "VND")}
                          </span>
                        </div>
                        <div className="flex w-full max-w-xs justify-between border-t border-slate-200 pt-1.5 text-base font-bold text-blue-600">
                          <span>Tổng thanh toán</span>
                          <span className="tabular-nums">
                            {formatMoney(paymentStatement.grandTotal, "VND")}
                          </span>
                        </div>
                      </div>
                    </div>
                  </section>
                )}

                {/* Collapsible parent contract reference box for PriceList & PaymentStatement review */}
                {refContractId && (
                  <section className="rounded-2xl border border-slate-200 bg-white shadow-sm overflow-hidden">
                    <div className="flex flex-wrap items-center justify-between gap-2 px-5 py-3.5">
                      <div className="flex items-center gap-2 min-w-0">
                        <FileText className="h-4 w-4 text-blue-600 shrink-0" />
                        <h2 className="text-sm font-bold text-slate-900">Thông tin hợp đồng</h2>
                        {(contract?.code || inboxItem?.contractCode) && (
                          <span className="rounded-full bg-slate-100 px-2.5 py-0.5 text-xs font-semibold text-slate-700">
                            {contract?.code || inboxItem?.contractCode}
                          </span>
                        )}
                      </div>
                      <button
                        type="button"
                        onClick={() => void handleTogglePriceListContract()}
                        className="inline-flex items-center gap-1 rounded-lg border border-blue-200 bg-blue-50 px-3 py-1.5 text-xs font-semibold text-blue-700 hover:bg-blue-100 transition-colors"
                      >
                        {priceListContractExpanded ? (
                          <>
                            <span>Thu gọn</span>
                            <ChevronUp className="h-3.5 w-3.5" />
                          </>
                        ) : (
                          <>
                            <span>Xem chi tiết</span>
                            <ChevronDown className="h-3.5 w-3.5" />
                          </>
                        )}
                      </button>
                    </div>

                    {priceListContractExpanded && (
                      <div className="border-t border-slate-100 p-5 space-y-5">
                        {contractRefLoading ? (
                          <div className="flex items-center justify-center gap-2 py-6 text-xs text-slate-500">
                            <Loader2 className="h-4 w-4 animate-spin text-blue-600" />
                            <span>Đang tải thông tin hợp đồng, tệp đính kèm và phụ lục...</span>
                          </div>
                        ) : (
                          <>
                            {contractRefError && (
                              <div role="alert" className="rounded-lg border border-amber-200 bg-amber-50 p-3 text-xs text-amber-900">
                                {contractRefError}
                              </div>
                            )}

                            {contract && (() => {
                              const refPaymentParsed = parsePaymentTerms(contract.paymentTerms);
                              return (
                                <div className="space-y-4">
                                  <div className="grid gap-x-8 gap-y-4 sm:grid-cols-2 lg:grid-cols-3">
                                    <Info label="Mã hợp đồng" value={contract.code} bold />
                                    <Info label="Tên hợp đồng" value={contract.title} wide />
                                    <Info label="Khách hàng" value={contract.customerName ?? inboxItem?.customerName ?? ""} />
                                    <Info label="Mã số doanh nghiệp" value={contract.customerTaxCode || ""} fallback="Chưa cập nhật" />
                                    <Info label="Giá trị hợp đồng" value={formatMoney(contract.contractValue, contract.currency)} accent />
                                    <Info label="Ngày hiệu lực" value={formatDate(contract.effectiveFrom)} />
                                    <Info label="Ngày hết hiệu lực" value={formatDate(contract.effectiveTo)} />
                                    <Info label="Phụ trách hợp đồng" value={contract.ownerName ?? ""} fallback="Chưa cập nhật" />
                                  </div>

                                  <div className="space-y-3 border-t border-slate-100 pt-4">
                                    <div>
                                      <h3 className="text-xs font-bold text-slate-900">Điều khoản thanh toán</h3>
                                      {refPaymentParsed.chips.length > 0 && (
                                        <div className="mt-1.5 flex flex-wrap gap-1.5">
                                          {refPaymentParsed.chips.map((chip, idx) => (
                                            <span
                                              key={chip}
                                              className={`rounded-full px-2.5 py-0.5 text-xs font-semibold ${
                                                idx === 0 ? "bg-blue-50 text-blue-700" : "bg-slate-100 text-slate-700"
                                              }`}
                                            >
                                              {chip}
                                            </span>
                                          ))}
                                        </div>
                                      )}
                                      <p className="mt-1.5 text-sm text-slate-700">
                                        {refPaymentParsed.detail || contract.paymentTerms || "Chưa cập nhật"}
                                      </p>
                                    </div>

                                    <div>
                                      <h3 className="text-xs font-bold text-slate-900">Điều khoản dịch vụ</h3>
                                      <div className="mt-1.5 rounded-xl border border-slate-200 bg-slate-50/70 px-4 py-3">
                                        <RichTextViewer
                                          value={contract.serviceTerms}
                                          fallback="Chưa cập nhật"
                                          className="text-sm leading-relaxed text-slate-700"
                                        />
                                      </div>
                                    </div>
                                  </div>
                                </div>
                              );
                            })()}

                            {/* Tệp đính kèm hợp đồng */}
                            <div className="space-y-2.5 border-t border-slate-100 pt-4">
                              <div className="flex items-center justify-between gap-2">
                                <h3 className="inline-flex items-center gap-1.5 text-xs font-bold text-slate-900">
                                  <Paperclip className="h-3.5 w-3.5 text-blue-600" />
                                  <span>Tệp đính kèm hợp đồng</span>
                                </h3>
                                <span className="rounded-full bg-slate-100 px-2 py-0.5 text-[11px] font-semibold text-slate-600">
                                  {attachments.length} tệp
                                </span>
                              </div>
                              {attachments.length > 0 ? (
                                <ul className="divide-y divide-slate-100 rounded-xl border border-slate-200 bg-slate-50/40">
                                  {attachments.map((file) => (
                                    <li key={file.id} className="flex flex-wrap items-center justify-between gap-2 px-3.5 py-2.5">
                                      <div className="min-w-0">
                                        <div className="flex flex-wrap items-center gap-1.5">
                                          <span className="rounded bg-slate-200 px-1.5 py-0.5 text-[10px] font-bold text-slate-700">
                                            v{file.version ?? 1}
                                          </span>
                                          <p className="truncate text-xs font-semibold text-slate-900">{file.fileName}</p>
                                          {file.isSuperseded && (
                                            <span className="rounded-full bg-slate-200 px-2 py-0.5 text-[10px] font-semibold text-slate-600">
                                              Bản cũ
                                            </span>
                                          )}
                                        </div>
                                        <p className="mt-0.5 text-[11px] text-slate-500">
                                          {(file.sizeBytes / 1024 / 1024).toFixed(2)} MB · {formatDate(file.createdAt)}
                                        </p>
                                      </div>
                                      <div className="flex items-center gap-1.5">
                                        <button
                                          type="button"
                                          onClick={() =>
                                            setRefPreview({
                                              contractId: refContractId,
                                              addendumId: null,
                                              file,
                                            })
                                          }
                                          className="inline-flex items-center gap-1 rounded-md border border-blue-200 bg-white px-2.5 py-1 text-[11px] font-semibold text-blue-700 hover:bg-blue-50"
                                        >
                                          <Eye className="h-3 w-3" />
                                          <span>Xem</span>
                                        </button>
                                        <button
                                          type="button"
                                          onClick={() => void handleDownloadRefFile(refContractId, file)}
                                          className="inline-flex items-center gap-1 rounded-md border border-slate-200 bg-white px-2.5 py-1 text-[11px] font-semibold text-slate-700 hover:bg-slate-50"
                                        >
                                          <Download className="h-3 w-3" />
                                          <span>Tải về</span>
                                        </button>
                                      </div>
                                    </li>
                                  ))}
                                </ul>
                              ) : (
                                <p className="text-xs text-slate-500">Hợp đồng chưa có tệp đính kèm.</p>
                              )}
                            </div>

                            {/* Phụ lục hợp đồng */}
                            <div className="space-y-2.5 border-t border-slate-100 pt-4">
                              <div className="flex items-center justify-between gap-2">
                                <h3 className="inline-flex items-center gap-1.5 text-xs font-bold text-slate-900">
                                  <Layers className="h-3.5 w-3.5 text-blue-600" />
                                  <span>Phụ lục hợp đồng</span>
                                </h3>
                                <span className="rounded-full bg-slate-100 px-2 py-0.5 text-[11px] font-semibold text-slate-600">
                                  {priceListAddenda.length} phụ lục
                                </span>
                              </div>
                              {priceListAddenda.length > 0 ? (
                                <div className="space-y-2.5">
                                  {priceListAddenda.map((item) => {
                                    const files = priceListAddendumFiles[item.id] ?? [];
                                    return (
                                      <div key={item.id} className="rounded-xl border border-slate-200 bg-slate-50/40 p-3.5 space-y-2.5">
                                        <div className="flex flex-wrap items-center justify-between gap-2">
                                          <div className="flex flex-wrap items-center gap-2">
                                            <span className="text-xs font-bold text-slate-900">{item.code}</span>
                                            <span className="rounded-full border border-slate-200 bg-white px-2 py-0.5 text-[10px] font-semibold text-slate-700">
                                              {changeTypeLabel(item.changeType)}
                                            </span>
                                          </div>
                                          <span className={`rounded-full px-2.5 py-0.5 text-[11px] font-semibold ${statusClass(item.status)}`}>
                                            {statusLabel(item.status)}
                                          </span>
                                        </div>

                                        <div className="grid gap-x-6 gap-y-2 sm:grid-cols-3 text-xs">
                                          <div>
                                            <span className="text-slate-500">Hiệu lực: </span>
                                            <strong className="text-slate-800">{formatDate(item.effectiveFrom)}</strong>
                                          </div>
                                          {item.newEffectiveTo && (
                                            <div>
                                              <span className="text-slate-500">Kết thúc mới: </span>
                                              <strong className="text-slate-800">{formatDate(item.newEffectiveTo)}</strong>
                                            </div>
                                          )}
                                          {item.newPaymentTerms && (
                                            <div className="sm:col-span-3">
                                              <span className="text-slate-500">Điều khoản TT mới: </span>
                                              <span className="text-slate-800">{item.newPaymentTerms}</span>
                                            </div>
                                          )}
                                        </div>

                                        {item.description?.trim() && (
                                          <div className="rounded-lg border border-slate-200 bg-white px-3 py-2">
                                            <RichTextViewer value={item.description} className="text-xs leading-relaxed text-slate-700" />
                                          </div>
                                        )}

                                        {files.length > 0 && (
                                          <div className="flex flex-wrap gap-1.5">
                                            {files.map((file) => (
                                              <div
                                                key={file.id}
                                                className="inline-flex items-center gap-1.5 rounded-lg border border-slate-200 bg-white px-2.5 py-1 text-[11px]"
                                              >
                                                <span className="rounded bg-slate-200 px-1 py-0.5 text-[10px] font-bold text-slate-700">
                                                  v{file.version ?? 1}
                                                </span>
                                                <button
                                                  type="button"
                                                  onClick={() =>
                                                    setRefPreview({
                                                      contractId: refContractId,
                                                      addendumId: item.id,
                                                      file,
                                                    })
                                                  }
                                                  className="max-w-[200px] truncate font-medium text-blue-700 hover:underline"
                                                >
                                                  {file.fileName}
                                                </button>
                                                <button
                                                  type="button"
                                                  onClick={() => void handleDownloadRefFile(refContractId, file, item.id)}
                                                  className="text-slate-500 hover:text-slate-800"
                                                  title="Tải về"
                                                >
                                                  <Download className="h-3 w-3" />
                                                </button>
                                              </div>
                                            ))}
                                          </div>
                                        )}
                                      </div>
                                    );
                                  })}
                                </div>
                              ) : (
                                <p className="text-xs text-slate-500">Hợp đồng chưa có phụ lục nào.</p>
                              )}
                            </div>
                          </>
                        )}
                      </div>
                    )}
                  </section>
                )}
              </div>
            );
          })()}

          {entityType !== "PriceList" && entityType !== "PaymentStatement" && (
            <section className="rounded-2xl border border-slate-200 bg-white shadow-sm overflow-hidden">
              <div className="flex items-center justify-between gap-2 border-b border-slate-100 px-5 py-3.5">
                <div className="flex items-center gap-2">
                  <Paperclip className="h-4 w-4 shrink-0 text-blue-600" />
                  <h2 className="text-sm font-bold text-slate-900">Tệp đính kèm</h2>
                </div>
                <span className="rounded-full bg-slate-100 px-2.5 py-0.5 text-xs font-semibold text-slate-600">
                  {attachments.length} tệp
                </span>
              </div>
              <div className="px-5 py-2">
                {attachmentError ? (
                  <div role="alert" className="my-3 rounded-lg border border-amber-200 bg-amber-50 p-3 text-sm text-amber-900">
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
                          className={`flex flex-wrap items-center justify-between gap-3 py-3.5 ${file.isSuperseded ? "opacity-75" : ""}`}
                        >
                          <div className="min-w-0">
                            <div className="flex flex-wrap items-center gap-2">
                              <span
                                className={`inline-flex rounded-full px-2 py-0.5 text-[11px] font-semibold ${
                                  file.isSuperseded
                                    ? "bg-slate-100 text-slate-600"
                                    : "bg-blue-50 text-blue-700"
                                }`}
                              >
                                v{versionNum}
                              </span>
                              {previousFile && previewKind ? (
                                <button
                                  type="button"
                                  onClick={() => setComparePair({ oldFile: previousFile, newFile: file })}
                                  className="max-w-full truncate text-left text-sm font-semibold text-blue-700 hover:underline"
                                >
                                  {file.fileName}
                                </button>
                              ) : previewKind && !file.isSuperseded ? (
                                <button
                                  type="button"
                                  onClick={() => setPreviewFile(file)}
                                  className="max-w-full truncate text-left text-sm font-semibold text-blue-700 hover:underline"
                                >
                                  {file.fileName}
                                </button>
                              ) : (
                                <p className="truncate text-sm font-semibold text-slate-800">{file.fileName}</p>
                              )}
                              {file.isSuperseded && (
                                <span className="inline-flex rounded-full bg-slate-100 px-2 py-0.5 text-[11px] font-medium text-slate-500">
                                  Bản cũ
                                </span>
                              )}
                              {openCount > 0 && (
                                <span className="inline-flex rounded-full bg-amber-50 px-2 py-0.5 text-[11px] font-semibold text-amber-700">
                                  {openCount} ghi chú
                                </span>
                              )}
                            </div>
                            <p className="mt-1 text-xs text-slate-500">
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
                                className="inline-flex items-center gap-1.5 rounded-lg border border-emerald-200 bg-emerald-50 px-3 py-1.5 text-xs font-semibold text-emerald-800 hover:bg-emerald-100"
                              >
                                <GitCompareArrows className="h-3.5 w-3.5" />
                                So sánh &amp; Ghi chú
                              </button>
                            )}
                            {previewKind && !file.isSuperseded && !previousFile && (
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
                              className="inline-flex items-center gap-1.5 rounded-lg border border-slate-200 bg-white px-3 py-1.5 text-xs font-semibold text-slate-700 hover:bg-slate-50"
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
                  <p className="py-5 text-center text-sm text-slate-400">
                    {loading ? "Đang tải tệp…" : "Chưa có tệp đính kèm."}
                  </p>
                )}
              </div>
            </section>
          )}

          <section className="rounded-2xl border border-slate-200 bg-white shadow-sm overflow-hidden">
            <div className="flex items-center gap-2 border-b border-slate-100 px-5 py-3.5">
              <History className="h-4 w-4 shrink-0 text-blue-600" />
              <h2 className="text-sm font-bold text-slate-900">Lịch sử duyệt</h2>
            </div>
            <div className="p-5">
              {timelineError ? (
                <p role="alert" className="rounded-lg border border-red-200 bg-red-50 p-3 text-sm text-red-700">{timelineError}</p>
              ) : rows.length ? (
                <ol className="divide-y divide-slate-100">
                  {rows.map((step, index) => {
                    const actor =
                      step.approverFullName ??
                      step.assigneeFullName ??
                      step.plannedAssigneeFullName ??
                      step.approverUsername ??
                      step.assigneeUsername ??
                      step.plannedAssigneeUsername;
                    return (
                      <li key={step.stepInstanceId ?? `${step.stepOrder}-${index}`} className="flex gap-3.5 py-3.5 first:pt-0 last:pb-0">
                        <span className="mt-0.5 flex h-7 w-7 shrink-0 items-center justify-center rounded-full bg-blue-50 text-xs font-bold text-blue-700">
                          {step.stepOrder}
                        </span>
                        <div className="min-w-0 flex-1">
                          <div className="flex flex-wrap items-center justify-between gap-2">
                            <p className="text-sm font-semibold text-slate-900">{step.stepName}</p>
                            <span className={`rounded-full px-2.5 py-0.5 text-xs font-semibold ${statusClass(step.status)}`}>
                              {statusLabel(step.status)}
                            </span>
                          </div>
                          <p className="mt-0.5 text-xs text-slate-500">
                            {actor ? `Người xử lý: ${actor}` : "Chưa có thông tin người xử lý"}
                            {step.actedAt ? ` · ${formatDate(step.actedAt)}` : ""}
                          </p>
                          {step.comment && (
                            <p className="mt-2 border-l-2 border-slate-200 pl-3 whitespace-pre-wrap text-sm leading-relaxed text-slate-700">
                              {step.comment}
                            </p>
                          )}
                        </div>
                      </li>
                    );
                  })}
                </ol>
              ) : (
                <p className="py-2 text-center text-sm text-slate-400">Chưa có lịch sử hoặc tiến độ duyệt.</p>
              )}
            </div>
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
        <div className="fixed inset-0 !m-0 z-[80] flex items-center justify-center bg-slate-950/50 p-4">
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
        <div className="fixed inset-0 !m-0 z-[90] flex items-center justify-center bg-slate-950/50 p-4">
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
      {refPreview && (
        <DocumentAnnotationModal
          contractId={refPreview.contractId}
          addendumId={refPreview.addendumId ?? null}
          file={refPreview.file}
          currentUserId={user?.id}
          isAdmin={isAdmin}
          canAnnotate={false}
          onClose={() => setRefPreview(null)}
        />
      )}
      {previewFile && effectiveContractId && (
        <DocumentAnnotationModal
          contractId={effectiveContractId}
          addendumId={effectiveAddendumId}
          workflowInstanceId={workflowInstanceId || null}
          file={previewFile}
          currentUserId={user?.id}
          isAdmin={isAdmin}
          canAnnotate={canDecide}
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
          allFiles={attachments}
          workflowInstanceId={workflowInstanceId || null}
          currentUserId={user?.id}
          isAdmin={isAdmin}
          canAnnotateNew={canDecide}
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
          onClose={() => setComparePair(null)}
        />
      )}
    </div>
  );
}

function Info({
  label,
  value,
  wide = false,
  bold = false,
  accent = false,
  fallback = "—",
}: {
  label: string;
  value: string;
  wide?: boolean;
  bold?: boolean;
  accent?: boolean;
  fallback?: string;
}) {
  const isEmpty = !value || value.trim() === "" || value === "—";
  const displayText = isEmpty ? fallback : value;
  return (
    <div className={`${wide ? "sm:col-span-2 lg:col-span-3" : ""} min-w-0`}>
      <p className="text-xs font-medium text-slate-500">{label}</p>
      <p
        className={`mt-1 break-words whitespace-pre-wrap text-sm leading-snug ${
          isEmpty
            ? "text-slate-400 font-normal"
            : accent
              ? "text-blue-600 font-bold tabular-nums"
              : bold
                ? "text-slate-900 font-bold"
                : "text-slate-900 font-medium"
        }`}
      >
        {displayText}
      </p>
    </div>
  );
}
