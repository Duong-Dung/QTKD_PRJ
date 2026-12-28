import React, { useState, useMemo, useRef, useEffect, useCallback } from 'react';
import {
  ArrowLeft,
  ChevronRight,
  UploadCloud,
  FileText,
  Trash2,
  Send,
  AlertCircle,
  Search,
  Check,
  ChevronDown,
  Clock,
  ShieldCheck,
  UserCheck,
  FileEdit,
  FilePlus2,
  Printer,
  Calendar,
  DollarSign,
  Building2,
  FileCheck2,
  HelpCircle,
  X,
  ExternalLink,
  Save,
  ArrowRight,
  Loader2,
  Lock,
  Eye,
  FileUp,
  GitCompareArrows,
  RotateCcw,
  RefreshCw,
  Ban,
  CalendarPlus,
} from 'lucide-react';
import type { Contract, Customer, Attachment } from '../types/contract';
import type { WorkflowHistoryItemDto, WorkflowTimelineDto } from '../types/workflow';
import type { AuditLogDto } from '../types/audit';
import { ApiError, downloadWorkflowAttachment, getWorkflowHistory, getWorkflowTimeline } from '../services/api';
import { auditService } from '../services/auditService';
import { AuditDiffViewer } from './AuditDiffViewer';
import { useAuth } from '../auth/AuthContext';
import { annotationService } from '../services/annotationService';
import { DocumentAnnotationModal } from './DocumentAnnotationModal';
import { DocumentCompareModal } from './DocumentCompareModal';
import { UploadNewVersionModal } from './UploadNewVersionModal';
import { DEFAULT_LOGISTICS_SERVICE_TERMS, RichTextEditor, RichTextViewer, stripHtmlText } from './RichTextEditor';
import { contractService, generateIdempotencyKey } from '../services/contractService';
import { ContractAddendaTab } from './ContractAddendaTab';
import { StatusBadge } from './StatusBadge';
import { ContractPricingTab } from './ContractPricingTab';
import { ContractPeriodsTab } from './ContractPeriodsTab';
import { ContractPaymentsTab } from './ContractPaymentsTab';
import { ContractAccountantCard } from './ContractAccountantCard';
import { ContractWorkflowProgressPanel } from './ContractWorkflowProgressPanel';

export interface SubmitErrorState {
  message: string;
  missingConditions: string[];
}

interface ContractEditSnapshot {
  code: string;
  title: string;
  contractType: string;
  selectedCustomerId: string;
  effectiveFrom: string;
  effectiveTo: string;
  contractValue: number;
  currency: string;
  paymentTermDays: string;
  paymentCycle: string;
  paymentTerms: string;
  serviceTerms: string;
  attachments: Attachment[];
}

interface ContractFormProps {
  mode: 'create' | 'detail' | 'edit';
  contract?: Contract | null;
  initialCustomerId?: string;
  customers: Customer[];
  onBack: () => void;
  onSave: (
    contractData: Partial<Contract>,
    action: 'save_draft' | 'submit_approval',
    submitOptions?: { comment?: string; idempotencyKey?: string }
  ) => Promise<void> | void;
  onSubmitContract?: (
    contractId: string,
    comment: string | undefined,
    idempotencyKey: string
  ) => Promise<void>;
  onUploadAttachments?: (
    contractId: string,
    files: { rawFile: File; isMainDocument: boolean }[]
  ) => Promise<void>;
  onDelete?: (contract: Contract) => Promise<string | null> | string | null;
  onContractUpdated?: (updated: Contract) => void;
}

export const ContractForm: React.FC<ContractFormProps> = ({
  mode,
  contract: contractProp,
  initialCustomerId,
  customers,
  onBack,
  onSave,
  onSubmitContract,
  onUploadAttachments,
  onDelete,
  onContractUpdated,
}) => {
  const [localContract, setLocalContract] = useState<Contract | null | undefined>(contractProp);
  useEffect(() => {
    setLocalContract(contractProp);
  }, [contractProp]);
  const contract = localContract ?? null;

  // Trạng thái cho phép chỉnh sửa: Mới tạo HOẶC đang ở Draft / RevisionRequested
  const isStatusEditable = mode === 'create' || mode === 'edit' || contract?.status === 'Draft' || contract?.status === 'RevisionRequested';

  // Chế độ chỉnh sửa (nếu là create hoặc edit -> luôn true; nếu là detail -> bật khi bấm "Chỉnh sửa hồ sơ")
  const [isEditing, setIsEditing] = useState<boolean>(mode === 'create' || mode === 'edit');

  // Stepper state: Bước 1 -> Bước 2 -> Bước 3
  const [currentStep, setCurrentStep] = useState<1 | 2 | 3>(1);

  // Form Fields
  const [code, setCode] = useState(contract?.code || '');
  const [title, setTitle] = useState(contract?.title || '');
  const [contractType, setContractType] = useState(contract?.contractType || (mode === 'create' ? 'Dịch vụ cảng' : ''));
  const [selectedCustomerId, setSelectedCustomerId] = useState(contract?.customerId || initialCustomerId || '');
  const [effectiveFrom, setEffectiveFrom] = useState(contract?.effectiveFrom ? contract.effectiveFrom.split('T')[0] : '');
  const [effectiveTo, setEffectiveTo] = useState(contract?.effectiveTo ? contract.effectiveTo.split('T')[0] : '');
  const [contractValue, setContractValue] = useState<number>(contract?.contractValue || 0);
  const [currency, setCurrency] = useState(contract?.currency || 'VND');

  // Step 2 Fields
  const [paymentTermDays, setPaymentTermDays] = useState<string>(String(contract?.paymentTermDays || '30 ngày'));
  const [paymentCycle, setPaymentCycle] = useState<string>(contract?.paymentCycle || 'Hàng tháng');
  const [paymentTerms, setPaymentTerms] = useState(
    contract?.paymentTerms || 'Thanh toán chuyển khoản định kỳ trong vòng 30 ngày kể từ ngày nhận đủ chứng từ hóa đơn.'
  );
  const [serviceTerms, setServiceTerms] = useState(
    contract?.serviceTerms?.trim() || DEFAULT_LOGISTICS_SERVICE_TERMS
  );

  const { user: authUser } = useAuth();
  // Step 3 Fields: Attachments
  const [attachments, setAttachments] = useState<Attachment[]>(contract?.attachments || []);
  const [previewAttachment, setPreviewAttachment] = useState<Attachment | null>(null);
  const [uploadVersionTarget, setUploadVersionTarget] = useState<Attachment | null>(null);
  const [comparePair, setComparePair] = useState<{ oldFile: Attachment; newFile: Attachment } | null>(null);
  const [annotationCounts, setAnnotationCounts] = useState<Record<string, number>>({});
  const [deletingAttachmentId, setDeletingAttachmentId] = useState<string | null>(null);
  const [showRevisionNoticeModal, setShowRevisionNoticeModal] = useState(false);
  const [showPreviousVersions, setShowPreviousVersions] = useState(false);
  const acknowledgedRevisionKeyRef = useRef<string | null>(null);

  useEffect(() => {
    if (mode !== 'detail' || !contract?.id || attachments.length === 0) {
      setAnnotationCounts({});
      return;
    }
    let active = true;
    annotationService
      .getOpenCounts(contract.id)
      .then((counts) => {
        if (active) setAnnotationCounts(counts);
      })
      .catch(() => {
        if (active) setAnnotationCounts({});
      });
    return () => {
      active = false;
    };
  }, [attachments.length, contract?.id, mode]);

  const handleDownloadContractAttachment = async (file: Attachment) => {
    if (!contract?.id) return;
    try {
      const blob = await downloadWorkflowAttachment(contract.id, file.id);
      const url = URL.createObjectURL(blob);
      const link = document.createElement('a');
      link.href = url;
      link.download = file.fileName;
      link.click();
      window.setTimeout(() => URL.revokeObjectURL(url), 1000);
    } catch (error) {
      setGeneralError(
        error instanceof Error ? error.message : 'Không thể tải xuống tệp đính kèm.'
      );
    }
  };

  // UI States
  const [isCustomerDropdownOpen, setIsCustomerDropdownOpen] = useState(false);
  const [customerSearch, setCustomerSearch] = useState('');
  const [step1Error, setStep1Error] = useState<string | null>(null);
  const [step2Error, setStep2Error] = useState<string | null>(null);
  const [generalError, setGeneralError] = useState<string | null>(null);

  // Modals & Submit state (TASK-48)
  const [showSubmitConfirmModal, setShowSubmitConfirmModal] = useState(false);
  const [showDeleteConfirmModal, setShowDeleteConfirmModal] = useState(false);
  const [isDeleting, setIsDeleting] = useState(false);
  const [deleteError, setDeleteError] = useState<string | null>(null);
  const [showExtendModal, setShowExtendModal] = useState(false);
  const [extendNewTo, setExtendNewTo] = useState('');
  const [extendReason, setExtendReason] = useState('');
  const [extendError, setExtendError] = useState<string | null>(null);
  const [showCancelContractModal, setShowCancelContractModal] = useState(false);
  const [cancelContractReason, setCancelContractReason] = useState('');
  const [cancelContractError, setCancelContractError] = useState<string | null>(null);
  const [isLifecycleBusy, setIsLifecycleBusy] = useState(false);
  const [submitComment, setSubmitComment] = useState('');
  const [submitError, setSubmitError] = useState<SubmitErrorState | null>(null);
  const [isSubmitting, setIsSubmitting] = useState(false);
  const [isUploadingFiles, setIsUploadingFiles] = useState(false);
  const [showDiscardEditConfirm, setShowDiscardEditConfirm] = useState(false);

  // Detail Tab state
  const [detailTab, setDetailTab] = useState<'info' | 'workflow' | 'annexes' | 'pricing' | 'periods' | 'payments' | 'files' | 'history'>('info');
  const [paymentOwnerUserId, setPaymentOwnerUserId] = useState<string | null>(
    contract?.paymentOwnerUserId ?? null
  );

  useEffect(() => {
    setPaymentOwnerUserId(contract?.paymentOwnerUserId ?? null);
  }, [contract?.id, contract?.paymentOwnerUserId]);

  // Workflow Timeline & History state (TASK-60 / TASK-59)
  const [timeline, setTimeline] = useState<WorkflowTimelineDto | null>(null);
  const [isLoadingTimeline, setIsLoadingTimeline] = useState(false);
  const [workflowHistory, setWorkflowHistory] = useState<WorkflowHistoryItemDto[]>([]);
  const [auditLogs, setAuditLogs] = useState<AuditLogDto[]>([]);
  const [expandedAuditId, setExpandedAuditId] = useState<string | null>(null);
  const [isLoadingHistory, setIsLoadingHistory] = useState(false);
  const [historyError, setHistoryError] = useState<string | null>(null);

  const fileInputRef = useRef<HTMLInputElement>(null);
  const detailFileInputRef = useRef<HTMLInputElement>(null);
  const submitIdempotencyKeyRef = useRef<string | null>(null);
  const isSubmittingRef = useRef(false);
  const getEditSnapshot = (): ContractEditSnapshot => ({
    code,
    title,
    contractType,
    selectedCustomerId,
    effectiveFrom,
    effectiveTo,
    contractValue,
    currency,
    paymentTermDays,
    paymentCycle,
    paymentTerms,
    serviceTerms,
    attachments: attachments.map((attachment) => ({ ...attachment })),
  });

  const editBaselineRef = useRef<ContractEditSnapshot | null>(
    mode === 'detail' ? null : getEditSnapshot()
  );

  const getEditSnapshotKey = (snapshot: ContractEditSnapshot) =>
    JSON.stringify({
      ...snapshot,
      attachments: snapshot.attachments.map(({ rawFile, ...attachment }) => ({
        ...attachment,
        rawFile: rawFile
          ? [rawFile.name, rawFile.size, rawFile.type, rawFile.lastModified]
          : null,
      })),
    });

  const beginEditing = () => {
    editBaselineRef.current = getEditSnapshot();
    setIsEditing(true);
    setCurrentStep(1);
  };

  const discardEditsAndReturn = () => {
    const baseline = editBaselineRef.current;
    if (baseline) {
      setCode(baseline.code);
      setTitle(baseline.title);
      setContractType(baseline.contractType);
      setSelectedCustomerId(baseline.selectedCustomerId);
      setEffectiveFrom(baseline.effectiveFrom);
      setEffectiveTo(baseline.effectiveTo);
      setContractValue(baseline.contractValue);
      setCurrency(baseline.currency);
      setPaymentTermDays(baseline.paymentTermDays);
      setPaymentCycle(baseline.paymentCycle);
      setPaymentTerms(baseline.paymentTerms);
      setServiceTerms(baseline.serviceTerms);
      setAttachments(baseline.attachments.map((attachment) => ({ ...attachment })));
    }
    editBaselineRef.current = null;
    setShowDiscardEditConfirm(false);
    setStep1Error(null);
    setStep2Error(null);
    setGeneralError(null);
    if (mode === 'detail') {
      setIsEditing(false);
      setCurrentStep(1);
    } else {
      onBack();
    }
  };

  const requestLeaveEditing = () => {
    const baseline = editBaselineRef.current;
    const hasUnsavedChanges =
      baseline !== null && getEditSnapshotKey(getEditSnapshot()) !== getEditSnapshotKey(baseline);

    if (hasUnsavedChanges) {
      setShowDiscardEditConfirm(true);
      return;
    }

    if (mode === 'detail') discardEditsAndReturn();
    else onBack();
  };

  // Đồng bộ hóa khi contract prop thay đổi từ ngoài vào
  useEffect(() => {
    if (contract) {
      setCode(contract.code || '');
      setTitle(contract.title || '');
      setContractType(contract.contractType || '');
      setSelectedCustomerId(contract.customerId || '');
      setEffectiveFrom(contract.effectiveFrom ? contract.effectiveFrom.split('T')[0] : '');
      setEffectiveTo(contract.effectiveTo ? contract.effectiveTo.split('T')[0] : '');
      setContractValue(contract.contractValue || 0);
      setCurrency(contract.currency || 'VND');
      if (contract.paymentTerms) setPaymentTerms(contract.paymentTerms);
      if (contract.serviceTerms) setServiceTerms(contract.serviceTerms);
      if (contract.paymentTermDays) setPaymentTermDays(String(contract.paymentTermDays));
      if (contract.paymentCycle) setPaymentCycle(contract.paymentCycle);
      if (contract.attachments) setAttachments(contract.attachments);
    }
  }, [contract]);

  useEffect(() => {
    if (mode === 'create' && initialCustomerId) {
      setSelectedCustomerId(initialCustomerId);
    }
  }, [mode, initialCustomerId]);

  useEffect(() => {
    setSubmitError(null);
    setShowSubmitConfirmModal(false);
    setShowPreviousVersions(false);
    setSubmitComment('');
    submitIdempotencyKeyRef.current = null;
  }, [contract?.id]);

  const loadTimeline = useCallback(async () => {
    const contractId = contract?.id;
    const isUuid =
      typeof contractId === 'string' &&
      /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(contractId);

    if (mode !== 'detail' || isEditing || !contractId || !isUuid) {
      setTimeline(null);
      return;
    }

    setIsLoadingTimeline(true);
    try {
      const data = await getWorkflowTimeline('Contract', contractId);
      setTimeline(data);
    } catch {
      setTimeline(null);
    } finally {
      setIsLoadingTimeline(false);
    }
  }, [mode, isEditing, contract?.id, contract?.status, contract?.updatedAt]);

  useEffect(() => {
    void loadTimeline();
  }, [loadTimeline]);

  const loadHistory = useCallback(async () => {
    const contractId = contract?.id;
    const isUuid =
      typeof contractId === 'string' &&
      /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(contractId);

    if (mode !== 'detail' || isEditing || !contractId || !isUuid) {
      setWorkflowHistory([]);
      setAuditLogs([]);
      setExpandedAuditId(null);
      setHistoryError(null);
      return;
    }

    setIsLoadingHistory(true);
    setHistoryError(null);
    try {
      const [wfResult, auditResult] = await Promise.allSettled([
        getWorkflowHistory('Contract', contractId),
        auditService.getEntityLogs('Contract', contractId),
      ]);

      const errors: string[] = [];
      if (wfResult.status === 'fulfilled') {
        setWorkflowHistory(wfResult.value);
      } else {
        setWorkflowHistory([]);
        errors.push(
          wfResult.reason instanceof Error
            ? wfResult.reason.message
            : 'Không thể tải lịch sử phê duyệt.'
        );
      }

      if (auditResult.status === 'fulfilled') {
        setAuditLogs(auditResult.value);
      } else {
        setAuditLogs([]);
        errors.push(
          auditResult.reason instanceof Error
            ? auditResult.reason.message
            : 'Không thể tải nhật ký thay đổi (Audit).'
        );
      }

      if (errors.length > 0) {
        setHistoryError(errors.join(' '));
      }
    } finally {
      setIsLoadingHistory(false);
    }
  }, [mode, isEditing, contract?.id, contract?.status, contract?.updatedAt]);

  useEffect(() => {
    void loadHistory();
  }, [loadHistory]);

  const formatHistoryDateTime = (raw?: string | null) => {
    if (!raw) return '—';
    const trimmed = raw.trim();
    const hasZone = /[zZ]|[+-]\d{2}:\d{2}$/.test(trimmed);
    const normalized = trimmed.includes('T')
      ? trimmed
      : trimmed.replace(' ', 'T') + (hasZone ? '' : 'Z');
    const date = new Date(normalized);
    if (Number.isNaN(date.getTime())) return trimmed;
    return date.toLocaleString('vi-VN', {
      day: '2-digit',
      month: '2-digit',
      year: 'numeric',
      hour: '2-digit',
      minute: '2-digit',
    });
  };

  const mergedChangeHistory = useMemo(() => {
    type ChangeEntry = {
      id: string;
      sortTime: number;
      occurredAtLabel: string;
      title: string;
      actor?: string | null;
      roundNumber?: number;
      stepLabel?: string | null;
      comment?: string | null;
      badgeLabel?: string | null;
      auditLog?: AuditLogDto;
      kind: 'create' | 'submit' | 'approve' | 'revision' | 'reject' | 'file' | 'audit';
    };

    const parseTime = (raw?: string | null) => {
      if (!raw) return 0;
      const trimmed = raw.trim();
      const hasZone = /[zZ]|[+-]\d{2}:\d{2}$/.test(trimmed);
      const normalized = trimmed.includes('T')
        ? trimmed
        : trimmed.replace(' ', 'T') + (hasZone ? '' : 'Z');
      const ms = new Date(normalized).getTime();
      return Number.isNaN(ms) ? 0 : ms;
    };

    const entries: ChangeEntry[] = [];
    const hasAuditCreate = auditLogs.some(
      (log) => log.action?.toLowerCase() === 'create'
    );

    if (contract?.createdAt && !hasAuditCreate) {
      entries.push({
        id: `contract-created-${contract.id}`,
        sortTime: parseTime(contract.createdAt),
        occurredAtLabel: formatHistoryDateTime(contract.createdAt),
        title: 'Khởi tạo hồ sơ hợp đồng',
        actor: contract.ownerName || 'Cán bộ phụ trách',
        kind: 'create',
      });
    }

    for (const log of auditLogs) {
      const actionKey = (log.action || '').toLowerCase();
      let title = `Thao tác hệ thống: ${log.action}`;
      let kind: ChangeEntry['kind'] = 'audit';

      if (actionKey === 'create') {
        title = 'Khởi tạo hồ sơ hợp đồng';
        kind = 'create';
      } else if (actionKey === 'update') {
        title = 'Cập nhật thông tin hợp đồng';
        kind = 'audit';
      } else if (actionKey === 'delete') {
        title = 'Xóa hồ sơ hợp đồng';
        kind = 'reject';
      } else if (actionKey === 'approve') {
        title = 'Phê duyệt hợp đồng';
        kind = 'approve';
      } else if (actionKey === 'reject') {
        title = 'Từ chối hợp đồng';
        kind = 'reject';
      } else if (actionKey === 'transition') {
        title = 'Chuyển trạng thái hợp đồng';
        kind = 'audit';
      } else if (actionKey === 'assignaccountant') {
        title = 'Phân công kế toán phụ trách';
        kind = 'audit';
      }

      entries.push({
        id: `audit-${log.id}`,
        sortTime: parseTime(log.timestamp),
        occurredAtLabel: formatHistoryDateTime(log.timestamp),
        title,
        actor: log.actor || 'Hệ thống',
        comment: log.note?.trim() || null,
        badgeLabel: 'Audit',
        auditLog: log,
        kind,
      });
    }

    for (const file of attachments) {
      if (file.rawFile) continue;
      const versionNum = file.version ?? 1;
      entries.push({
        id: `attachment-${file.id}`,
        sortTime: parseTime(file.uploadedAt),
        occurredAtLabel: formatHistoryDateTime(file.uploadedAt),
        title:
          versionNum > 1
            ? `Cập nhật tệp đính kèm phiên bản v${versionNum}: ${file.fileName}`
            : `Tải lên tệp đính kèm v${versionNum}: ${file.fileName}`,
        comment: file.changeNote?.trim() || null,
        kind: 'file',
      });
    }

    for (const item of workflowHistory) {
      if (item.action === 'Cancel') continue;
      const actor = item.actorFullName || item.actorUsername || 'Người dùng hệ thống';
      const stepLabel =
        item.stepOrder && item.stepName ? `Bước ${item.stepOrder}: ${item.stepName}` : item.stepName;

      let title = item.action;
      let kind: ChangeEntry['kind'] = 'submit';
      if (item.action === 'Submit') {
        title = item.roundNumber > 1 ? `Gửi trình duyệt lại (lần ${item.roundNumber})` : 'Gửi trình duyệt hợp đồng';
        kind = 'submit';
      } else if (item.action === 'Approve') {
        title = 'Phê duyệt bước xử lý';
        kind = 'approve';
      } else if (item.action === 'RequestRevision') {
        title = 'Yêu cầu chỉnh sửa hồ sơ';
        kind = 'revision';
      } else if (item.action === 'Reject') {
        title = 'Từ chối hồ sơ';
        kind = 'reject';
      }

      entries.push({
        id: `wf-${item.id}`,
        sortTime: parseTime(item.occurredAt),
        occurredAtLabel: formatHistoryDateTime(item.occurredAt),
        title,
        actor,
        roundNumber: item.roundNumber,
        stepLabel,
        comment: item.comment?.trim() || null,
        kind,
      });
    }

    return entries.sort((a, b) => b.sortTime - a.sortTime);
  }, [attachments, auditLogs, contract?.createdAt, contract?.id, contract?.ownerName, workflowHistory]);

  // Tìm yêu cầu chỉnh sửa mới nhất từ lịch sử phê duyệt
  const latestRevisionRequest = useMemo(() => {
    if (!timeline) return null;
    const revSteps = timeline.completedSteps
      .filter((step) => (step.status || '').toLowerCase() === 'revisionrequested')
      .sort((a, b) => {
        const ta = a.actedAt ? new Date(a.actedAt).getTime() : 0;
        const tb = b.actedAt ? new Date(b.actedAt).getTime() : 0;
        return tb - ta;
      });
    return revSteps[0] ?? null;
  }, [timeline]);

  // Tự động hiển thị hộp thoại yêu cầu chỉnh sửa 1 lần khi mở hồ sơ RevisionRequested
  const hasRevisionContent = Boolean(
    latestRevisionRequest || (!isLoadingTimeline && contract?.cancelledReason?.trim())
  );
  const revisionNoticeKey = contract?.id
    ? `${contract.id}:${latestRevisionRequest?.stepInstanceId ?? latestRevisionRequest?.actedAt ?? contract.cancelledReason?.trim() ?? 'rev'}`
    : null;

  useEffect(() => {
    if (
      mode !== 'detail' ||
      !contract?.id ||
      contract.status !== 'RevisionRequested' ||
      !hasRevisionContent ||
      !revisionNoticeKey
    ) {
      return;
    }
    if (acknowledgedRevisionKeyRef.current === revisionNoticeKey) return;
    setShowRevisionNoticeModal(true);
  }, [contract?.id, contract?.status, hasRevisionContent, mode, revisionNoticeKey]);

  const acknowledgeRevisionNotice = () => {
    if (revisionNoticeKey) {
      acknowledgedRevisionKeyRef.current = revisionNoticeKey;
    }
    setShowRevisionNoticeModal(false);
  };

  // Kiểm tra khách hàng có đang hoạt động (hỗ trợ cả 'Active', 1, và statusName)
  const isCustomerActive = (c?: Customer | null) => {
    if (!c) return false;
    const s = String(c.status || (c as any).statusName || '').toLowerCase();
    return s === 'active' || (c.status as any) === 1;
  };

  const activeCustomers = useMemo(() => {
    return customers.filter(isCustomerActive);
  }, [customers]);

  const filteredCustomers = useMemo(() => {
    if (!customerSearch.trim()) return activeCustomers;
    const q = customerSearch.toLowerCase();
    return activeCustomers.filter(
      (c) =>
        c.name.toLowerCase().includes(q) ||
        c.code.toLowerCase().includes(q) ||
        c.taxCode.includes(q)
    );
  }, [activeCustomers, customerSearch]);

  const selectedCustomer = useMemo(() => {
    return customers.find((c) => c.id === selectedCustomerId);
  }, [customers, selectedCustomerId]);

  // Validation rules (CTR-02)
  const hasActiveCustomer = Boolean(selectedCustomer && isCustomerActive(selectedCustomer));
  const hasValidDates = Boolean(
    effectiveFrom && effectiveTo && new Date(effectiveFrom) <= new Date(effectiveTo)
  );
  const hasAttachments = attachments.length > 0;
  const canSubmitApproval = hasActiveCustomer && hasValidDates && hasAttachments && contractValue >= 0 && title.trim() !== '';

  const formatCurrency = (val: number, cur = 'VND') => {
    return new Intl.NumberFormat('vi-VN').format(val) + (cur === 'VND' ? ' đ' : ` ${cur}`);
  };

  const handleFileUpload = async (e: React.ChangeEvent<HTMLInputElement>) => {
    if (!e.target.files || e.target.files.length === 0) return;
    const pickedFiles = Array.from(e.target.files);
    const hasExistingMain = attachments.some((a) => a.isMainDocument);

    if (mode === 'detail' && !isEditing && contract && onUploadAttachments) {
      setIsUploadingFiles(true);
      setSubmitError(null);
      try {
        await onUploadAttachments(
          contract.id,
          pickedFiles.map((file, idx) => ({
            rawFile: file,
            isMainDocument: !hasExistingMain && idx === 0,
          }))
        );
      } catch (err) {
        setSubmitError({
          message: err instanceof Error ? err.message : 'Không thể tải tệp đính kèm lên máy chủ.',
          missingConditions: err instanceof ApiError ? err.missingConditions : [],
        });
      } finally {
        setIsUploadingFiles(false);
        if (fileInputRef.current) fileInputRef.current.value = '';
        if (detailFileInputRef.current) detailFileInputRef.current.value = '';
      }
      return;
    }

    const newFiles: Attachment[] = pickedFiles.map((file, idx) => ({
      id: `file-${Date.now()}-${idx}`,
      fileName: file.name,
      contentType: file.type || 'application/octet-stream',
      sizeBytes: file.size,
      isMainDocument: !hasExistingMain && attachments.length === 0 && idx === 0,
      uploadedAt: new Date().toISOString().replace('T', ' ').substring(0, 16),
      rawFile: file,
    }));

    setAttachments((prev) => [...prev, ...newFiles]);
    if (fileInputRef.current) fileInputRef.current.value = '';
    if (detailFileInputRef.current) detailFileInputRef.current.value = '';
  };

  const handleToggleMainDoc = (id: string) => {
    if (!isStatusEditable) return;
    setAttachments((prev) =>
      prev.map((att) => ({
        ...att,
        isMainDocument: att.id === id,
      }))
    );
  };

  const handleDeleteAttachment = async (id: string) => {
    if (!isStatusEditable) return;
    const target = attachments.find((a) => a.id === id);
    if (!target) return;
    if (target.isSuperseded) return;
    if ((target.version ?? 1) <= 1 && contract?.status === 'RevisionRequested') return;

    if (!target.rawFile && contract?.id) {
      setDeletingAttachmentId(id);
      setGeneralError(null);
      try {
        await contractService.deleteAttachment(contract.id, id);
      } catch (err) {
        setGeneralError(
          err instanceof Error ? err.message : 'Không thể xóa tệp đính kèm.'
        );
        setDeletingAttachmentId(null);
        return;
      }
      setDeletingAttachmentId(null);
    }

    setAttachments((prev) => {
      const filtered = prev
        .filter((a) => a.id !== id)
        .map((a) =>
          target.previousAttachmentId && a.id === target.previousAttachmentId
            ? { ...a, isSuperseded: false, isMainDocument: target.isMainDocument || a.isMainDocument }
            : a
        );
      if (filtered.length > 0 && !filtered.some((a) => a.isMainDocument && !a.isSuperseded)) {
        const firstActive = filtered.find((a) => !a.isSuperseded);
        if (firstActive) firstActive.isMainDocument = true;
      }
      return filtered;
    });
  };

  const renderVersionedAttachmentsSection = (allowMutate: boolean) => {
    const v1Files = attachments.filter((f) => (f.version ?? 1) <= 1);
    const v2PlusFiles = attachments.filter((f) => (f.version ?? 1) >= 2);
    const latestActiveV1 = v1Files.find((f) => !f.isSuperseded) ?? v1Files[0];
    const latestActiveV2 = v2PlusFiles.find((f) => !f.isSuperseded);
    const replaceTarget = latestActiveV2 ?? latestActiveV1;
    const nextVersionLabel = (replaceTarget?.version ?? 1) + 1;
    const savedFiles = attachments.filter((f) => !f.rawFile);

    const renderFileActions = (file: Attachment, canDeleteThis: boolean) => {
      const isSavedFile = !file.rawFile;
      const previousFile = file.previousAttachmentId
        ? attachments.find((a) => a.id === file.previousAttachmentId)
        : undefined;
      return (
        <div className="flex flex-wrap items-center gap-1.5">
          {previousFile && isSavedFile && (
            <button
              type="button"
              onClick={() => setComparePair({ oldFile: previousFile, newFile: file })}
              className="inline-flex items-center gap-1 rounded-md border border-emerald-200 bg-emerald-50 px-2.5 py-1 text-[11px] font-semibold text-emerald-800 hover:bg-emerald-100"
            >
              <GitCompareArrows className="w-3 h-3" />
              <span>So sánh v{previousFile.version ?? 1}</span>
            </button>
          )}
          {isSavedFile && !previousFile && (
            <button
              type="button"
              onClick={() => setPreviewAttachment(file)}
              className="inline-flex items-center gap-1 rounded-md border border-blue-200 bg-blue-50 px-2.5 py-1 text-[11px] font-semibold text-blue-700 hover:bg-blue-100"
            >
              <Eye className="w-3 h-3" />
              <span>Xem tệp</span>
            </button>
          )}
          {isSavedFile && !previousFile && (
            <button
              type="button"
              onClick={() => void handleDownloadContractAttachment(file)}
              className="inline-flex items-center gap-1 rounded-md border border-slate-200 bg-white px-2.5 py-1 text-[11px] font-semibold text-slate-700 hover:bg-slate-50"
            >
              <span>Tải về</span>
              <ExternalLink className="w-3 h-3" />
            </button>
          )}
          {canDeleteThis && (
            <button
              type="button"
              disabled={deletingAttachmentId === file.id}
              onClick={() => void handleDeleteAttachment(file.id)}
              title="Xóa tệp"
              className="inline-flex items-center gap-1 rounded-md border border-red-200 bg-white px-2.5 py-1 text-[11px] font-semibold text-red-600 hover:bg-red-50 disabled:opacity-60"
            >
              {deletingAttachmentId === file.id ? (
                <Loader2 className="w-3 h-3 animate-spin" />
              ) : (
                <Trash2 className="w-3 h-3" />
              )}
              <span>Xóa</span>
            </button>
          )}
        </div>
      );
    };

    const renderAttachmentRow = (file: Attachment, canDeleteThis: boolean, isOlderStyle = false) => {
      const openCount = annotationCounts[file.id] ?? 0;
      const isSavedFile = !file.rawFile;
      const versionNum = file.version ?? 1;
      const showMuted = isOlderStyle || Boolean(file.isSuperseded);
      return (
        <div
          key={file.id}
          className={`flex flex-wrap items-center justify-between gap-2 rounded-lg border px-3.5 py-2.5 ${
            showMuted
              ? 'border-slate-200 bg-slate-50 opacity-85'
              : 'border-blue-100 bg-blue-50/40'
          }`}
        >
          <div className="min-w-0">
            <div className="flex flex-wrap items-center gap-1.5">
              <span
                className={`rounded px-1.5 py-0.5 text-[10px] font-bold ${
                  showMuted ? 'bg-slate-200 text-slate-600' : 'bg-blue-600 text-white'
                }`}
              >
                v{versionNum}
              </span>
              {isSavedFile ? (
                <button
                  type="button"
                  onClick={() => setPreviewAttachment(file)}
                  className="max-w-[280px] truncate text-xs font-semibold text-[#2563EB] hover:underline"
                >
                  {file.fileName}
                </button>
              ) : (
                <p className="max-w-[280px] truncate text-xs font-semibold text-[#111827]">{file.fileName}</p>
              )}
              {openCount > 0 && (
                <span className="rounded-full bg-amber-100 px-2 py-0.5 text-[10px] font-semibold text-amber-800">
                  {openCount} ghi chú
                </span>
              )}
              {file.isSuperseded && (
                <span className="rounded-full bg-slate-200 px-2 py-0.5 text-[10px] font-semibold text-slate-600">
                  Bản cũ
                </span>
              )}
            </div>
            <p className="mt-0.5 text-[11px] text-slate-500">
              {(file.sizeBytes / (1024 * 1024)).toFixed(2)} MB · {file.uploadedAt || 'Hôm nay'}
            </p>
            {file.changeNote && (
              <p className="mt-0.5 text-[11px] text-emerald-700">
                <strong>Đã cập nhật:</strong> {file.changeNote}
              </p>
            )}
          </div>
          {renderFileActions(file, canDeleteThis)}
        </div>
      );
    };

    if (!allowMutate) {
      if (attachments.length === 0) {
        return <p className="text-xs text-slate-500">Chưa có tệp đính kèm.</p>;
      }
      const sorted = [...attachments].sort((a, b) => (b.version ?? 1) - (a.version ?? 1));
      const activeFiles = sorted.filter((f) => !f.isSuperseded);
      const latestFiles = activeFiles.length > 0 ? activeFiles : [sorted[0]];
      const latestIds = new Set(latestFiles.map((f) => f.id));
      const olderFiles = sorted.filter((f) => !latestIds.has(f.id));

      return (
        <div className="space-y-2.5">
          <div className="space-y-2">
            {latestFiles.map((file) => renderAttachmentRow(file, false, false))}
          </div>

          {olderFiles.length > 0 && (
            <div className="space-y-2">
              <button
                type="button"
                onClick={() => setShowPreviousVersions((prev) => !prev)}
                className="inline-flex items-center gap-1.5 rounded-lg border border-slate-200 bg-white px-3 py-1.5 text-xs font-semibold text-slate-700 hover:bg-slate-50 transition-colors"
              >
                <ChevronDown
                  className={`h-3.5 w-3.5 text-slate-500 transition-transform ${
                    showPreviousVersions ? 'rotate-180' : ''
                  }`}
                />
                <span>
                  {showPreviousVersions
                    ? 'Ẩn phiên bản trước'
                    : `Xem phiên bản trước (${olderFiles.length})`}
                </span>
              </button>

              {showPreviousVersions && (
                <div className="space-y-2 border-l-2 border-slate-200 pl-3">
                  {olderFiles.map((file) => renderAttachmentRow(file, false, true))}
                </div>
              )}
            </div>
          )}
        </div>
      );
    }

    const activeV2Plus = v2PlusFiles
      .filter((f) => !f.isSuperseded)
      .sort((a, b) => (b.version ?? 1) - (a.version ?? 1));
    const olderV2Plus = v2PlusFiles
      .filter((f) => f.isSuperseded)
      .sort((a, b) => (b.version ?? 1) - (a.version ?? 1));
    const displayedV2Plus = activeV2Plus.length > 0 ? activeV2Plus : olderV2Plus.slice(0, 1);
    const displayedV2Ids = new Set(displayedV2Plus.map((f) => f.id));
    const hiddenV2Plus = v2PlusFiles
      .filter((f) => !displayedV2Ids.has(f.id))
      .sort((a, b) => (b.version ?? 1) - (a.version ?? 1));

    return (
      <div className="space-y-3">
        {/* Tệp phiên bản gốc (v1) */}
        <div className="rounded-xl border border-slate-200 bg-slate-50/70 p-4 space-y-2.5">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <p className="text-xs font-bold text-slate-800">Tệp phiên bản gốc</p>
            {allowMutate && v1Files.length === 0 && (
              <button
                type="button"
                onClick={() => (isEditing ? fileInputRef.current?.click() : detailFileInputRef.current?.click())}
                className="inline-flex items-center gap-1.5 rounded-lg border border-slate-300 bg-white px-3 py-1.5 text-xs font-semibold text-slate-700 hover:bg-slate-100"
              >
                <UploadCloud className="w-3.5 h-3.5" />
                <span>Đính kèm tệp</span>
              </button>
            )}
          </div>
          {v1Files.length > 0 ? (
            <div className="space-y-2">
              {v1Files.map((file) => renderAttachmentRow(file, false, true))}
            </div>
          ) : (
            <p className="text-xs text-slate-500">Chưa có tệp phiên bản gốc.</p>
          )}
        </div>

        {/* Phiên bản cập nhật (v2+) */}
        {savedFiles.length > 0 && (
          <div className="rounded-xl border border-blue-200 bg-white p-4 space-y-2.5">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <p className="text-xs font-bold text-[#111827]">Phiên bản cập nhật</p>
              {allowMutate && replaceTarget && !replaceTarget.rawFile && (
                <button
                  type="button"
                  onClick={() => setUploadVersionTarget(replaceTarget)}
                  className="inline-flex items-center gap-1.5 rounded-lg border border-amber-300 bg-amber-50 px-3 py-1.5 text-xs font-semibold text-amber-900 hover:bg-amber-100"
                >
                  <FileUp className="w-3.5 h-3.5" />
                  <span>Tải bản mới (v{nextVersionLabel})</span>
                </button>
              )}
            </div>
            {v2PlusFiles.length > 0 ? (
              <div className="space-y-2">
                {displayedV2Plus.map((file) =>
                  renderAttachmentRow(file, allowMutate && !file.isSuperseded, Boolean(file.isSuperseded))
                )}
                {hiddenV2Plus.length > 0 && (
                  <div className="space-y-2 pt-0.5">
                    <button
                      type="button"
                      onClick={() => setShowPreviousVersions((prev) => !prev)}
                      className="inline-flex items-center gap-1.5 rounded-lg border border-slate-200 bg-white px-3 py-1.5 text-xs font-semibold text-slate-700 hover:bg-slate-50 transition-colors"
                    >
                      <ChevronDown
                        className={`h-3.5 w-3.5 text-slate-500 transition-transform ${
                          showPreviousVersions ? 'rotate-180' : ''
                        }`}
                      />
                      <span>
                        {showPreviousVersions
                          ? 'Ẩn phiên bản trước'
                          : `Xem phiên bản trước (${hiddenV2Plus.length})`}
                      </span>
                    </button>
                    {showPreviousVersions && (
                      <div className="space-y-2 border-l-2 border-slate-200 pl-3">
                        {hiddenV2Plus.map((file) => renderAttachmentRow(file, false, true))}
                      </div>
                    )}
                  </div>
                )}
              </div>
            ) : (
              <div className="rounded-md border border-dashed border-slate-200 bg-slate-50 px-3 py-2 text-xs text-slate-500">
                Chưa có tệp cập nhật.
              </div>
            )}
          </div>
        )}
      </div>
    );
  };

  // Step 1 Validation & Proceed
  const handleProceedStep1 = () => {
    setStep1Error(null);
    if (!title.trim()) {
      setStep1Error('Vui lòng nhập tên hợp đồng.');
      return;
    }
    if (!hasActiveCustomer) {
      setStep1Error('Vui lòng chọn một khách hàng đang hoạt động.');
      return;
    }
    if (!effectiveFrom || !effectiveTo) {
      setStep1Error('Vui lòng nhập đầy đủ ngày bắt đầu và ngày kết thúc hiệu lực.');
      return;
    }
    if (new Date(effectiveFrom) > new Date(effectiveTo)) {
      setStep1Error('Ngày bắt đầu hiệu lực không được lớn hơn ngày kết thúc.');
      return;
    }
    setCurrentStep(2);
  };

  // Step 2 Validation & Proceed
  const handleProceedStep2 = () => {
    setStep2Error(null);
    if (!paymentTerms.trim()) {
      setStep2Error('Vui lòng nhập điều khoản thanh toán.');
      return;
    }
    if (!stripHtmlText(serviceTerms)) {
      setServiceTerms(DEFAULT_LOGISTICS_SERVICE_TERMS);
    }
    setCurrentStep(3);
  };

  // Submit Handlers (TASK-48)
  const extractSubmitError = (err: unknown): SubmitErrorState => {
    if (err instanceof ApiError) {
      return {
        message: err.message || 'Hợp đồng chưa đủ điều kiện gửi trình duyệt.',
        missingConditions: err.missingConditions ?? [],
      };
    }
    if (err instanceof Error) {
      return {
        message: err.message,
        missingConditions: [],
      };
    }
    return {
      message: 'Không thể gửi trình duyệt hợp đồng. Vui lòng thử lại.',
      missingConditions: [],
    };
  };

  const openSubmitConfirmModal = () => {
    setSubmitError(null);
    submitIdempotencyKeyRef.current = generateIdempotencyKey();
    setShowSubmitConfirmModal(true);
  };

  const closeSubmitConfirmModal = () => {
    if (isSubmittingRef.current) return;
    setShowSubmitConfirmModal(false);
    submitIdempotencyKeyRef.current = null;
  };

  const handleSaveDraft = async () => {
    if (!title.trim()) {
      setGeneralError('Vui lòng nhập tên hợp đồng trước khi lưu nháp.');
      return;
    }
    if (!contractType.trim()) {
      setGeneralError('Vui lòng chọn loại hợp đồng trước khi lưu.');
      setCurrentStep(1);
      return;
    }
    if (!contractType.trim()) {
      setGeneralError('Vui lòng chọn loại hợp đồng trước khi lưu.');
      setCurrentStep(1);
      return;
    }
    if (isSubmittingRef.current) return;
    setGeneralError(null);
    setSubmitError(null);
    const resolvedServiceTerms = stripHtmlText(serviceTerms)
      ? serviceTerms
      : DEFAULT_LOGISTICS_SERVICE_TERMS;
    const payload: Partial<Contract> = {
      code: mode === 'create' ? undefined : code,
      title,
      contractType,
      customerId: selectedCustomerId,
      customerName: selectedCustomer?.name || contract?.customerName || 'Khách hàng',
      customerTaxCode: selectedCustomer?.taxCode || contract?.customerTaxCode || '',
      effectiveFrom,
      effectiveTo,
      contractValue,
      currency,
      paymentTerms: `${paymentTermDays} | ${paymentCycle}. ${paymentTerms}`,
      paymentTermDays,
      paymentCycle,
      serviceTerms: resolvedServiceTerms,
      attachments,
    };
    isSubmittingRef.current = true;
    setIsSubmitting(true);
    try {
      await onSave(payload, 'save_draft');
      setIsEditing(false);
    } catch (err) {
      const parsed = extractSubmitError(err);
      setGeneralError(parsed.message);
      setSubmitError(parsed);
    } finally {
      isSubmittingRef.current = false;
      setIsSubmitting(false);
    }
  };

  const handleConfirmSubmitApproval = async () => {
    if (!contractType.trim()) {
      setGeneralError('Vui lòng chọn loại hợp đồng trước khi gửi duyệt.');
      setCurrentStep(1);
      setShowSubmitConfirmModal(false);
      return;
    }
    if (isSubmittingRef.current) return;
    isSubmittingRef.current = true;
    setIsSubmitting(true);
    setSubmitError(null);
    setGeneralError(null);

    const idemKey = submitIdempotencyKeyRef.current ?? generateIdempotencyKey();
    submitIdempotencyKeyRef.current = idemKey;

    try {
      if (mode === 'detail' && !isEditing && contract && onSubmitContract) {
        await onSubmitContract(contract.id, submitComment.trim() || undefined, idemKey);
      } else {
        const resolvedServiceTerms = stripHtmlText(serviceTerms)
          ? serviceTerms
          : DEFAULT_LOGISTICS_SERVICE_TERMS;
        const payload: Partial<Contract> = {
          code: mode === 'create' ? undefined : code,
          title,
          contractType,
          customerId: selectedCustomerId,
          customerName: selectedCustomer?.name || contract?.customerName || 'Khách hàng',
          customerTaxCode: selectedCustomer?.taxCode || contract?.customerTaxCode || '',
          effectiveFrom,
          effectiveTo,
          contractValue,
          currency,
          paymentTerms: `${paymentTermDays} | ${paymentCycle}. ${paymentTerms}`,
          paymentTermDays,
          paymentCycle,
          serviceTerms: resolvedServiceTerms,
          attachments,
        };
        await onSave(payload, 'submit_approval', {
          comment: submitComment.trim() || undefined,
          idempotencyKey: idemKey,
        });
      }

      setShowSubmitConfirmModal(false);
      setSubmitComment('');
      submitIdempotencyKeyRef.current = null;
      setIsEditing(false);
    } catch (err) {
      const parsed = extractSubmitError(err);
      setSubmitError(parsed);
      setGeneralError(parsed.message);
      submitIdempotencyKeyRef.current = null;
      setShowSubmitConfirmModal(false);
      setIsEditing(false);
    } finally {
      isSubmittingRef.current = false;
      setIsSubmitting(false);
    }
  };

  const renderSubmitErrorBanner = (quickActions?: {
    onEdit?: () => void;
    onAttachments?: () => void;
  }) => {
    if (!submitError) return null;
    const hasMissingConditions = submitError.missingConditions.length > 0;

    return (
      <div
        role="alert"
        className="p-4 bg-rose-50 border border-rose-200 rounded-xl shadow-sm space-y-2.5 animate-fadeIn"
      >
        <div className="flex items-start justify-between gap-3">
          <div className="flex items-start gap-2.5">
            <AlertCircle className="w-4 h-4 text-[#DC2626] shrink-0 mt-0.5" />
            <div className="space-y-1">
              <h4 className="text-xs font-bold text-rose-900">
                {hasMissingConditions
                  ? 'Hồ sơ chưa đủ điều kiện gửi trình duyệt (HTTP 422)'
                  : 'Không thể gửi trình duyệt hợp đồng'}
              </h4>
              <p className="text-xs text-rose-800">{submitError.message}</p>
            </div>
          </div>

          <button
            type="button"
            onClick={() => {
              setSubmitError(null);
              setGeneralError(null);
            }}
            aria-label="Đóng thông báo lỗi"
            className="p-1 rounded hover:bg-rose-100 text-rose-600 transition-colors"
          >
            <X className="w-4 h-4" />
          </button>
        </div>

        {hasMissingConditions && (
          <div className="pl-6 space-y-2">
            <p className="text-[11px] font-semibold uppercase tracking-wide text-rose-700">
              Danh sách điều kiện còn thiếu:
            </p>
            <ul className="list-disc pl-4 space-y-1 text-xs text-rose-900">
              {submitError.missingConditions.map((condition, index) => (
                <li key={`${condition}-${index}`}>{condition}</li>
              ))}
            </ul>
          </div>
        )}

        {quickActions && (quickActions.onEdit || quickActions.onAttachments) && (
          <div className="pl-6 pt-1 flex items-center gap-2 flex-wrap">
            {quickActions.onEdit && (
              <button
                type="button"
                onClick={quickActions.onEdit}
                className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-lg bg-white border border-rose-300 text-[11px] font-semibold text-rose-800 hover:bg-rose-100 transition-colors"
              >
                <FileEdit className="w-3.5 h-3.5" />
                <span>Bổ sung thông tin hồ sơ</span>
              </button>
            )}
            {quickActions.onAttachments && (
              <button
                type="button"
                onClick={quickActions.onAttachments}
                className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-lg bg-white border border-rose-300 text-[11px] font-semibold text-rose-800 hover:bg-rose-100 transition-colors"
              >
                <UploadCloud className="w-3.5 h-3.5" />
                <span>Kiểm tra tệp đính kèm</span>
              </button>
            )}
          </div>
        )}
      </div>
    );
  };

  const renderSubmitConfirmModal = () => {
    if (!showSubmitConfirmModal) return null;
    const displayCode = contract?.code || code || '[Hệ thống tự sinh khi lưu]';
    const displayCustomerName = selectedCustomer?.name || contract?.customerName || 'Chưa chọn';
    const displayValue = contract && !isEditing ? contract.contractValue : contractValue;
    const displayCurrency = contract && !isEditing ? contract.currency : currency;
    const displayAttachmentCount = contract && !isEditing ? contract.attachments.length : attachments.length;

    return (
      <div
        role="dialog"
        aria-modal="true"
        aria-labelledby="submit-confirm-title"
        className="fixed inset-0 !m-0 z-50 flex items-center justify-center bg-slate-900/50 backdrop-blur-sm p-4 animate-fadeIn"
      >
        <div className="bg-white rounded-xl max-w-md w-full p-6 shadow-2xl border border-[#E5E7EB] space-y-4">
          <div className="w-10 h-10 rounded-full bg-blue-50 text-[#2563EB] flex items-center justify-center mx-auto font-bold">
            <Send className="w-5 h-5" />
          </div>

          <div className="text-center space-y-1">
            <h3 id="submit-confirm-title" className="text-base font-bold text-[#111827]">
              Xác nhận gửi trình duyệt hợp đồng?
            </h3>
          </div>

          <div className="p-3 rounded-lg bg-[#F8FAFC] border border-[#E5E7EB] text-xs text-[#4B5563] space-y-1">
            <p>
              • Khách hàng: <strong className="text-[#111827]">{displayCustomerName}</strong>
            </p>
            <p>
              • Giá trị:{' '}
              <strong className="text-[#16A34A]">{formatCurrency(displayValue, displayCurrency)}</strong>
            </p>
            <p>
              • Tệp đính kèm: <strong className="text-[#111827]">{displayAttachmentCount} tài liệu</strong>
            </p>
          </div>

          <div>
            <label
              htmlFor="submit-approval-comment"
              className="block text-xs font-semibold text-[#4B5563] mb-1"
            >
              Ghi chú trình duyệt (tùy chọn)
            </label>
            <textarea
              id="submit-approval-comment"
              rows={2}
              maxLength={1000}
              disabled={isSubmitting}
              value={submitComment}
              onChange={(e) => setSubmitComment(e.target.value)}
              placeholder="Nhập ghi chú gửi người duyệt (nếu có)..."
              className="w-full p-2.5 border border-[#E5E7EB] rounded-lg text-xs text-[#111827] focus:outline-none focus:ring-2 focus:ring-[#2563EB]/20 focus:border-[#2563EB] disabled:bg-[#F3F4F6]"
            />
          </div>

          <div className="flex items-center justify-end gap-2.5 pt-2">
            <button
              type="button"
              disabled={isSubmitting}
              onClick={closeSubmitConfirmModal}
              className="px-4 py-2 text-xs font-semibold text-[#4B5563] hover:bg-[#F3F4F6] disabled:opacity-50 disabled:cursor-not-allowed rounded-lg transition-colors"
            >
              Hủy bỏ
            </button>
            <button
              type="button"
              disabled={isSubmitting}
              onClick={handleConfirmSubmitApproval}
              className="inline-flex items-center gap-1.5 px-5 py-2 text-xs font-semibold text-white bg-[#2563EB] hover:bg-blue-700 disabled:opacity-50 disabled:cursor-not-allowed rounded-lg shadow-sm transition-all"
            >
              {isSubmitting && <Loader2 className="w-3.5 h-3.5 animate-spin" />}
              <span>{isSubmitting ? 'Đang gửi trình duyệt...' : 'Xác nhận gửi'}</span>
            </button>
          </div>
        </div>
      </div>
    );
  };

  const handleConfirmDelete = async () => {
    if (!contract || !onDelete || isDeleting) return;
    setIsDeleting(true);
    setDeleteError(null);
    try {
      const errorMessage = await onDelete(contract);
      if (!errorMessage) setShowDeleteConfirmModal(false);
      else setDeleteError(errorMessage);
    } catch (error) {
      setDeleteError(error instanceof Error ? error.message : 'Không thể xóa hồ sơ. Vui lòng thử lại.');
    } finally {
      setIsDeleting(false);
    }
  };

  const renderDeleteConfirmModal = () => {
    if (!showDeleteConfirmModal || !contract) return null;
    return (
      <div
        role="dialog"
        aria-modal="true"
        aria-labelledby="delete-confirm-title"
        className="fixed inset-0 !m-0 z-50 flex items-center justify-center bg-slate-900/50 backdrop-blur-sm p-4 animate-fadeIn"
      >
        <div className="bg-white rounded-xl max-w-md w-full p-6 shadow-2xl border border-[#E5E7EB] space-y-5">
          <div className="flex items-start gap-3">
            <div className="w-10 h-10 rounded-full bg-rose-50 text-rose-600 flex items-center justify-center shrink-0">
              <Trash2 className="w-5 h-5" />
            </div>
            <div className="space-y-1">
              <h3 id="delete-confirm-title" className="text-base font-bold text-[#111827]">
                Xác nhận xóa hồ sơ?
              </h3>
              <p className="text-sm text-[#4B5563] leading-relaxed">
                Bạn có chắc muốn xóa hợp đồng <strong className="text-[#111827]">{contract.code}</strong>? Thao tác này không thể hoàn tác.
              </p>
            </div>
          </div>

          {deleteError && (
            <p role="alert" className="rounded-lg border border-rose-200 bg-rose-50 px-3 py-2 text-xs text-rose-700">
              {deleteError}
            </p>
          )}

          <div className="flex items-center justify-end gap-2.5">
            <button
              type="button"
              disabled={isDeleting}
              onClick={() => setShowDeleteConfirmModal(false)}
              className="px-4 py-2 text-xs font-semibold text-[#4B5563] border border-[#D1D5DB] rounded-lg hover:bg-[#F9FAFB] disabled:opacity-50"
            >
              Hủy
            </button>
            <button
              type="button"
              disabled={isDeleting}
              onClick={() => void handleConfirmDelete()}
              className="inline-flex items-center gap-1.5 px-4 py-2 text-xs font-semibold text-white bg-rose-600 rounded-lg hover:bg-rose-700 disabled:opacity-50"
            >
              {isDeleting && <Loader2 className="w-3.5 h-3.5 animate-spin" />}
              {isDeleting ? 'Đang xóa...' : 'Xóa hồ sơ'}
            </button>
          </div>
        </div>
      </div>
    );
  };

  const renderAttachmentAndRevisionModals = () => (
    <>
      {previewAttachment && contract?.id && (
        <DocumentAnnotationModal
          contractId={contract.id}
          file={previewAttachment}
          currentUserId={authUser?.id}
          isAdmin={Boolean(authUser?.roles?.includes('ADMIN'))}
          canAnnotate={false}
          onClose={() => setPreviewAttachment(null)}
          onAnnotationsChanged={(attachmentId, openCount) => {
            setAnnotationCounts((prev) =>
              prev[attachmentId] === openCount ? prev : { ...prev, [attachmentId]: openCount },
            );
          }}
        />
      )}
      {uploadVersionTarget && contract?.id && (
        <UploadNewVersionModal
          contractId={contract.id}
          targetFile={uploadVersionTarget}
          onClose={() => setUploadVersionTarget(null)}
          onUploaded={(newFile, oldAttachmentId) => {
            setAttachments((prev) => [
              newFile,
              ...prev.map((a) =>
                a.id === oldAttachmentId
                  ? { ...a, isSuperseded: true, isMainDocument: false }
                  : a,
              ),
            ]);
          }}
        />
      )}
      {showRevisionNoticeModal && hasRevisionContent && (
        <div
          role="alertdialog"
          aria-modal="true"
          aria-labelledby="revision-notice-title"
          className="fixed inset-0 !m-0 z-[80] flex items-center justify-center bg-slate-900/50 p-4"
        >
          <div className="w-full max-w-lg space-y-4 rounded-xl border border-amber-200 bg-white p-6 shadow-2xl">
            <div className="flex items-start gap-3">
              <div className="flex h-10 w-10 shrink-0 items-center justify-center rounded-full bg-amber-100 text-amber-700">
                <AlertCircle className="h-5 w-5" />
              </div>
              <div className="min-w-0 flex-1">
                <h2 id="revision-notice-title" className="text-base font-bold text-[#111827]">
                  Yêu cầu chỉnh sửa hồ sơ
                </h2>
                <p className="mt-0.5 text-xs text-slate-500">
                  {latestRevisionRequest
                    ? `${latestRevisionRequest.stepName}${
                        latestRevisionRequest.approverFullName
                          ? ` · ${latestRevisionRequest.approverFullName}`
                          : ''
                      }${
                        latestRevisionRequest.actedAt
                          ? ` · ${new Date(latestRevisionRequest.actedAt).toLocaleString('vi-VN')}`
                          : ''
                      }`
                    : 'Quy trình phê duyệt hợp đồng'}
                </p>
              </div>
            </div>

            <div className="rounded-lg border border-amber-200 bg-amber-50/70 p-4">
              <p className="text-[11px] font-bold uppercase tracking-wider text-amber-800">
                Nội dung người duyệt yêu cầu
              </p>
              <p className="mt-1.5 whitespace-pre-wrap text-sm leading-relaxed text-slate-800">
                {latestRevisionRequest?.comment?.trim() ||
                  contract?.cancelledReason?.trim() ||
                  'Người duyệt yêu cầu kiểm tra lại hồ sơ và ghi chú trên tệp đính kèm.'}
              </p>
            </div>

            <div className="flex justify-end border-t border-slate-100 pt-3">
              <button
                type="button"
                onClick={acknowledgeRevisionNotice}
                className="rounded-lg bg-[#2563EB] px-5 py-2 text-xs font-semibold text-white hover:bg-blue-700"
              >
                Xác nhận
              </button>
            </div>
          </div>
        </div>
      )}
      {comparePair && contract?.id && (
        <DocumentCompareModal
          contractId={contract.id}
          oldFile={comparePair.oldFile}
          newFile={comparePair.newFile}
          allFiles={attachments.filter((a) => !a.rawFile)}
          onClose={() => setComparePair(null)}
        />
      )}
    </>
  );

  const handleConfirmExtend = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!contract || isLifecycleBusy) return;
    if (!extendNewTo || !extendReason.trim()) {
      setExtendError('Vui lòng chọn ngày hết hạn mới và nhập lý do gia hạn.');
      return;
    }
    setExtendError(null);
    setIsLifecycleBusy(true);
    try {
      const updated = await contractService.extendContract(contract.id, {
        newEffectiveTo: extendNewTo,
        reason: extendReason.trim(),
      });
      const merged: Contract = { ...updated, attachments: contract.attachments };
      setLocalContract(merged);
      setEffectiveTo(merged.effectiveTo);
      setShowExtendModal(false);
      setExtendReason('');
      onContractUpdated?.(merged);
    } catch (error) {
      setExtendError(error instanceof Error ? error.message : 'Không thể gia hạn hợp đồng.');
    } finally {
      setIsLifecycleBusy(false);
    }
  };

  const handleConfirmCancelContract = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!contract || isLifecycleBusy) return;
    if (!cancelContractReason.trim()) {
      setCancelContractError('Bắt buộc nhập lý do hủy hợp đồng.');
      return;
    }
    setCancelContractError(null);
    setIsLifecycleBusy(true);
    try {
      const updated = await contractService.cancelContract(contract.id, cancelContractReason.trim());
      const merged: Contract = { ...updated, attachments: contract.attachments };
      setLocalContract(merged);
      setShowCancelContractModal(false);
      setCancelContractReason('');
      onContractUpdated?.(merged);
    } catch (error) {
      setCancelContractError(error instanceof Error ? error.message : 'Không thể hủy hợp đồng.');
    } finally {
      setIsLifecycleBusy(false);
    }
  };

  const renderExtendModal = () => {
    if (!showExtendModal || !contract) return null;
    return (
      <div
        role="dialog"
        aria-modal="true"
        aria-labelledby="extend-contract-title"
        className="fixed inset-0 z-50 flex items-center justify-center bg-slate-900/50 backdrop-blur-sm p-4 animate-fadeIn"
      >
        <form
          onSubmit={(e) => void handleConfirmExtend(e)}
          className="bg-white rounded-xl max-w-md w-full p-6 shadow-2xl border border-[#E5E7EB] space-y-4"
        >
          <div className="flex items-center justify-between">
            <h3 id="extend-contract-title" className="text-sm font-bold text-[#111827]">
              Gia hạn hợp đồng — {contract.code}
            </h3>
            <button
              type="button"
              disabled={isLifecycleBusy}
              onClick={() => setShowExtendModal(false)}
              className="p-1 text-[#9CA3AF] hover:text-[#111827]"
            >
              <X className="w-4 h-4" />
            </button>
          </div>

          {extendError && (
            <div role="alert" className="p-3 rounded-lg bg-rose-50 border border-rose-200 text-xs text-rose-700">
              {extendError}
            </div>
          )}

          <div className="text-xs space-y-3">
            <p className="text-[#4B5563]">
              Ngày hết hạn hiện tại: <strong className="text-[#111827]">{contract.effectiveTo}</strong>
            </p>
            <div>
              <label htmlFor="extend-effective-to" className="block font-semibold text-[#374151] mb-1">
                Ngày hết hạn mới <span className="text-rose-600">*</span>
              </label>
              <input
                id="extend-effective-to"
                type="date"
                required
                min={contract.effectiveTo}
                value={extendNewTo}
                onChange={(e) => setExtendNewTo(e.target.value)}
                className="w-full h-9 px-3 rounded-lg border border-[#D1D5DB] text-xs"
              />
            </div>
            <div>
              <label htmlFor="extend-reason" className="block font-semibold text-[#374151] mb-1">
                Lý do gia hạn <span className="text-rose-600">*</span>
              </label>
              <textarea
                id="extend-reason"
                rows={3}
                required
                value={extendReason}
                onChange={(e) => setExtendReason(e.target.value)}
                placeholder="Nhập lý do gia hạn hợp đồng..."
                className="w-full p-2.5 rounded-lg border border-[#D1D5DB] text-xs"
              />
            </div>
          </div>

          <div className="flex items-center justify-end gap-2 pt-2 border-t border-[#E5E7EB]">
            <button
              type="button"
              disabled={isLifecycleBusy}
              onClick={() => setShowExtendModal(false)}
              className="px-4 py-2 text-xs font-semibold text-[#4B5563] border border-[#D1D5DB] rounded-lg hover:bg-[#F9FAFB]"
            >
              Đóng
            </button>
            <button
              type="submit"
              disabled={isLifecycleBusy || !extendNewTo || !extendReason.trim()}
              className="inline-flex items-center gap-1.5 px-4 py-2 text-xs font-semibold text-white bg-[#2563EB] hover:bg-blue-700 disabled:opacity-50 rounded-lg"
            >
              {isLifecycleBusy && <Loader2 className="w-3.5 h-3.5 animate-spin" />}
              <span>Xác nhận gia hạn</span>
            </button>
          </div>
        </form>
      </div>
    );
  };

  const renderCancelContractModal = () => {
    if (!showCancelContractModal || !contract) return null;
    return (
      <div
        role="dialog"
        aria-modal="true"
        aria-labelledby="cancel-contract-title"
        className="fixed inset-0 z-50 flex items-center justify-center bg-slate-900/50 backdrop-blur-sm p-4 animate-fadeIn"
      >
        <form
          onSubmit={(e) => void handleConfirmCancelContract(e)}
          className="bg-white rounded-xl max-w-md w-full p-6 shadow-2xl border border-[#E5E7EB] space-y-4"
        >
          <div className="flex items-center justify-between">
            <h3 id="cancel-contract-title" className="text-sm font-bold text-[#111827]">
              Hủy hợp đồng — {contract.code}
            </h3>
            <button
              type="button"
              disabled={isLifecycleBusy}
              onClick={() => setShowCancelContractModal(false)}
              className="p-1 text-[#9CA3AF] hover:text-[#111827]"
            >
              <X className="w-4 h-4" />
            </button>
          </div>

          {cancelContractError && (
            <div role="alert" className="p-3 rounded-lg bg-rose-50 border border-rose-200 text-xs text-rose-700">
              {cancelContractError}
            </div>
          )}

          <div className="text-xs space-y-2">
            <p className="text-[#4B5563]">
              Hợp đồng sẽ chuyển sang trạng thái <strong>Đã hủy (Cancelled)</strong> và khóa mọi thao tác chỉnh sửa / tạo mới kỳ hoặc bảng thanh toán.
            </p>
            <label htmlFor="cancel-contract-reason" className="block font-semibold text-[#374151]">
              Lý do hủy hợp đồng <span className="text-rose-600">*</span>
            </label>
            <textarea
              id="cancel-contract-reason"
              rows={3}
              required
              value={cancelContractReason}
              onChange={(e) => setCancelContractReason(e.target.value)}
              placeholder="Nhập lý do hủy hợp đồng..."
              className="w-full p-2.5 rounded-lg border border-[#D1D5DB] text-xs"
            />
          </div>

          <div className="flex items-center justify-end gap-2 pt-2 border-t border-[#E5E7EB]">
            <button
              type="button"
              disabled={isLifecycleBusy}
              onClick={() => setShowCancelContractModal(false)}
              className="px-4 py-2 text-xs font-semibold text-[#4B5563] border border-[#D1D5DB] rounded-lg hover:bg-[#F9FAFB]"
            >
              Đóng
            </button>
            <button
              type="submit"
              disabled={isLifecycleBusy || !cancelContractReason.trim()}
              className="inline-flex items-center gap-1.5 px-4 py-2 text-xs font-semibold text-white bg-rose-600 hover:bg-rose-700 disabled:opacity-50 rounded-lg"
            >
              {isLifecycleBusy && <Loader2 className="w-3.5 h-3.5 animate-spin" />}
              <span>Xác nhận hủy hợp đồng</span>
            </button>
          </div>
        </form>
      </div>
    );
  };

  // =========================================================================
  // VIEW MODE: CHI TIẾT HỢP ĐỒNG (khi mode === 'detail' và isEditing === false)
  // =========================================================================
  if (mode === 'detail' && contract && !isEditing) {
    const isDraft = contract.status === 'Draft';
    const isRevision = contract.status === 'RevisionRequested';
    const isApproved = contract.status === 'Approved' || contract.status === 'Active';
    const canExtend = contract.status === 'Approved' || contract.status === 'Active' || contract.status === 'Expired';
    const canCancelContract =
      contract.status === 'Draft' ||
      contract.status === 'RevisionRequested' ||
      contract.status === 'Approved' ||
      contract.status === 'Active';

    const activeTimelineStep = timeline?.inProgressSteps?.[0];
    const lastCompletedStep = timeline?.completedSteps?.[timeline.completedSteps.length - 1];
    const activeAssigneeLabel = activeTimelineStep
      ? `${activeTimelineStep.assigneeFullName || activeTimelineStep.assigneeUsername || 'Người duyệt'} (Bước ${activeTimelineStep.stepOrder}: ${activeTimelineStep.stepName})`
      : lastCompletedStep && !isDraft
      ? `${lastCompletedStep.approverFullName || lastCompletedStep.approverUsername || 'Người xử lý'} (Bước ${lastCompletedStep.stepOrder}: ${lastCompletedStep.stepName})`
      : null;

    const currentAssignee =
      activeAssigneeLabel ||
      contract.currentAssignee ||
      (isDraft
        ? 'Chuyên viên Kinh doanh (Bản nháp)'
        : contract.ownerName || 'Hệ thống');

    return (
      <div className="flex-1 flex flex-col gap-3.5">
        {/* Hidden File Input for Direct Upload */}
        <input
          ref={detailFileInputRef}
          type="file"
          multiple
          onChange={handleFileUpload}
          className="hidden"
          accept=".pdf,.docx,.doc,.xlsx,.xls"
        />

        {/* Breadcrumb & Navigation */}
        <div className="flex items-center justify-between">
          <button
            type="button"
            onClick={onBack}
            aria-label="Quay lại"
            title="Quay lại"
            className="inline-flex h-9 w-9 shrink-0 items-center justify-center rounded-lg border border-slate-200 bg-white text-slate-600 shadow-sm transition hover:bg-slate-50 hover:text-slate-900"
          >
            <ArrowLeft className="w-4 h-4" />
          </button>
        </div>

        {/* Contract Header Banner */}
        <div className="bg-white rounded-xl border border-[#E5E7EB] p-6 shadow-sm">
          <div className="flex flex-col lg:flex-row lg:items-center lg:justify-between gap-4">
            <div>
              <div className="flex items-center gap-3 flex-wrap">
                <h1 className="text-xl font-bold text-[#111827] leading-tight">
                  {contract.title || contract.code}
                </h1>
                <StatusBadge status={contract.status} />
              </div>
            </div>

            {/* Hành động hồ sơ: chỉ hiển thị sửa/xóa khi trạng thái cho phép; quyết định duyệt nằm trong Hộp thư phê duyệt. */}
            <div className="flex items-center gap-2.5 flex-wrap">
              {(isDraft || isRevision) && (
                <button
                  type="button"
                  disabled={isSubmitting || isUploadingFiles}
                  onClick={() => {
                    setSubmitError(null);
                    beginEditing();
                  }}
                  className="inline-flex items-center gap-1.5 px-4 py-2 rounded-lg border border-[#D1D5DB] bg-white text-xs font-semibold text-[#1F2937] hover:bg-[#F9FAFB] disabled:cursor-not-allowed disabled:opacity-50"
                >
                  <FileEdit className="w-3.5 h-3.5" />
                  <span>Sửa hồ sơ</span>
                </button>
              )}

              {isDraft && onDelete && (
                <button
                  type="button"
                  disabled={isSubmitting || isUploadingFiles}
                  onClick={() => {
                    setDeleteError(null);
                    setShowDeleteConfirmModal(true);
                  }}
                  className="inline-flex items-center gap-1.5 px-4 py-2 rounded-lg border border-rose-200 bg-white text-xs font-semibold text-rose-700 hover:bg-rose-50 disabled:cursor-not-allowed disabled:opacity-50"
                >
                  <Trash2 className="w-3.5 h-3.5" />
                  <span>Xóa hồ sơ</span>
                </button>
              )}

              {(isDraft || isRevision) && (
                <button
                  type="button"
                  disabled={isSubmitting || isUploadingFiles}
                  onClick={openSubmitConfirmModal}
                  className="inline-flex items-center gap-1.5 px-4 py-2 rounded-lg bg-[#16A34A] hover:bg-emerald-700 disabled:opacity-50 disabled:cursor-not-allowed text-xs font-semibold text-white shadow-sm transition-all"
                >
                  {isSubmitting ? <Loader2 className="w-3.5 h-3.5 animate-spin" /> : <Send className="w-3.5 h-3.5" />}
                  <span>{isSubmitting ? 'Đang gửi...' : 'Gửi trình duyệt'}</span>
                </button>
              )}

              {isApproved && (
                <>
                  <button
                    type="button"
                    onClick={() => setDetailTab('annexes')}
                    className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg bg-[#2563EB] hover:bg-blue-700 text-xs font-semibold text-white shadow-sm transition-all"
                  >
                    <FilePlus2 className="w-3.5 h-3.5" />
                    <span>Tạo phụ lục</span>
                  </button>
                  <button
                    type="button"
                    onClick={() => window.print()}
                    className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg border border-[#E5E7EB] bg-white text-xs font-semibold text-[#4B5563] hover:bg-[#F3F4F6] transition-colors"
                  >
                    <Printer className="w-3.5 h-3.5" />
                    <span>In / Xuất PDF</span>
                  </button>
                </>
              )}

              {canExtend && (
                <button
                  type="button"
                  onClick={() => {
                    setExtendNewTo('');
                    setExtendReason('');
                    setExtendError(null);
                    setShowExtendModal(true);
                  }}
                  className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg border border-blue-200 bg-blue-50 text-xs font-semibold text-[#1E40AF] hover:bg-blue-100 transition-colors"
                >
                  <CalendarPlus className="w-3.5 h-3.5" />
                  <span>Gia hạn</span>
                </button>
              )}

              {canCancelContract && (
                <button
                  type="button"
                  onClick={() => {
                    setCancelContractReason('');
                    setCancelContractError(null);
                    setShowCancelContractModal(true);
                  }}
                  className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg border border-rose-200 bg-white text-xs font-semibold text-rose-700 hover:bg-rose-50 transition-colors"
                >
                  <Ban className="w-3.5 h-3.5" />
                  <span>Hủy hợp đồng</span>
                </button>
              )}
            </div>
          </div>
        </div>

        {renderExtendModal()}
        {renderCancelContractModal()}

        {(isDraft || isRevision) &&
          renderSubmitErrorBanner({
            onEdit: () => {
              setSubmitError(null);
              beginEditing();
            },
            onAttachments: () => {
              setDetailTab('files');
            },
          })}

        {/* Detail Tabs Bar */}
        <div className="bg-white rounded-xl border border-[#E5E7EB] shadow-sm overflow-hidden">
          <div className="border-b border-[#E5E7EB] px-6 flex items-center gap-6 overflow-x-auto">
            <button
              type="button"
              onClick={() => setDetailTab('info')}
              className={`py-3.5 text-xs font-semibold border-b-2 whitespace-nowrap transition-colors ${
                detailTab === 'info'
                  ? 'border-[#2563EB] text-[#2563EB]'
                  : 'border-transparent text-[#4B5563] hover:text-[#111827]'
              }`}
            >
              Thông tin chung
            </button>
            <button
              type="button"
              onClick={() => setDetailTab('workflow')}
              className={`py-3.5 text-xs font-semibold border-b-2 whitespace-nowrap transition-colors flex items-center gap-1.5 ${
                detailTab === 'workflow'
                  ? 'border-[#2563EB] text-[#2563EB]'
                  : 'border-transparent text-[#4B5563] hover:text-[#111827]'
              }`}
            >
              <span>Tiến độ phê duyệt</span>
              <span className="w-2 h-2 rounded-full bg-[#2563EB]" />
            </button>
            <button
              type="button"
              onClick={() => setDetailTab('annexes')}
              className={`py-3.5 text-xs font-semibold border-b-2 whitespace-nowrap transition-colors ${
                detailTab === 'annexes'
                  ? 'border-[#2563EB] text-[#2563EB]'
                  : 'border-transparent text-[#4B5563] hover:text-[#111827]'
              }`}
            >
              Phụ lục hợp đồng
            </button>
            <button
              type="button"
              onClick={() => setDetailTab('pricing')}
              className={`py-3.5 text-xs font-semibold border-b-2 whitespace-nowrap transition-colors ${
                detailTab === 'pricing'
                  ? 'border-[#2563EB] text-[#2563EB]'
                  : 'border-transparent text-[#4B5563] hover:text-[#111827]'
              }`}
            >
              Bảng giá
            </button>
            <button
              type="button"
              onClick={() => setDetailTab('periods')}
              className={`py-3.5 text-xs font-semibold border-b-2 whitespace-nowrap transition-colors ${
                detailTab === 'periods'
                  ? 'border-[#2563EB] text-[#2563EB]'
                  : 'border-transparent text-[#4B5563] hover:text-[#111827]'
              }`}
            >
              Kỳ thanh toán
            </button>
            <button
              type="button"
              onClick={() => setDetailTab('payments')}
              className={`py-3.5 text-xs font-semibold border-b-2 whitespace-nowrap transition-colors ${
                detailTab === 'payments'
                  ? 'border-[#2563EB] text-[#2563EB]'
                  : 'border-transparent text-[#4B5563] hover:text-[#111827]'
              }`}
            >
              Thanh toán
            </button>
            <button
              type="button"
              onClick={() => setDetailTab('files')}
              className={`py-3.5 text-xs font-semibold border-b-2 whitespace-nowrap transition-colors flex items-center gap-1.5 ${
                detailTab === 'files'
                  ? 'border-[#2563EB] text-[#2563EB]'
                  : 'border-transparent text-[#4B5563] hover:text-[#111827]'
              }`}
            >
              <span>Tệp đính kèm</span>
              <span className="px-1.5 py-0.2 bg-[#F3F4F6] text-[10px] rounded font-bold text-[#4B5563]">
                {attachments.length}
              </span>
            </button>
            <button
              type="button"
              onClick={() => setDetailTab('history')}
              className={`py-3.5 text-xs font-semibold border-b-2 whitespace-nowrap transition-colors ${
                detailTab === 'history'
                  ? 'border-[#2563EB] text-[#2563EB]'
                  : 'border-transparent text-[#4B5563] hover:text-[#111827]'
              }`}
            >
              Lịch sử thay đổi
            </button>
          </div>

          <div className="p-6">
            {/* Tab 1: Thông tin chung */}
            {detailTab === 'info' && (
              <div className="space-y-6">
                {contract.status === 'Expired' && (
                  <div className="rounded-lg border border-amber-200 bg-amber-50 p-3.5 text-xs text-amber-900 flex items-center justify-between gap-2">
                    <div>
                      <strong>Hợp đồng đã hết hiệu lực</strong> theo ngày kết thúc{' '}
                      <span className="font-mono font-semibold">{contract.effectiveTo}</span>. Bạn có thể bấm{' '}
                      <strong>Gia hạn</strong> để tiếp tục sử dụng hợp đồng.
                    </div>
                  </div>
                )}

                {contract.status === 'Cancelled' && (
                  <div className="rounded-lg border border-rose-200 bg-rose-50 p-3.5 text-xs text-rose-900 space-y-1">
                    <p className="font-bold">Hợp đồng đã bị hủy</p>
                    <p>
                      Lý do: <strong>{contract.cancelledReason || 'Không có ghi chú'}</strong>
                      {contract.cancelledAt && (
                        <span className="ml-2 text-rose-700">
                          • Thời điểm: {new Date(contract.cancelledAt).toLocaleString('vi-VN')}
                        </span>
                      )}
                    </p>
                  </div>
                )}

                {(contract.extendedReason || contract.extendedAt) && (
                  <div className="rounded-lg border border-blue-200 bg-blue-50/70 p-3.5 text-xs text-blue-900 space-y-1">
                    <p className="font-bold">Thông tin gia hạn hợp đồng</p>
                    <p>
                      Lý do: <strong>{contract.extendedReason || 'Gia hạn thời hạn'}</strong>
                      {contract.extendedAt && (
                        <span className="ml-2 text-blue-700">
                          • Cập nhật lúc: {new Date(contract.extendedAt).toLocaleString('vi-VN')}
                        </span>
                      )}
                    </p>
                  </div>
                )}

                <div className="grid grid-cols-1 md:grid-cols-2 gap-8 text-xs">
                  {/* Cột trái: Đối tác & Thời hạn */}
                  <div className="space-y-5">
                    <div className="bg-[#F8FAFC] p-4 rounded-lg border border-[#E5E7EB] space-y-3">
                      <h3 className="font-bold text-[#1E3A8A] uppercase tracking-wider text-[11px] flex items-center gap-1.5">
                        <Building2 className="w-3.5 h-3.5" />
                        Thông tin đối tác khách hàng
                      </h3>
                      <div className="space-y-2">
                        <div>
                          <span className="text-[#9CA3AF]">Tên doanh nghiệp:</span>
                          <p className="font-semibold text-sm text-[#111827] mt-0.5">
                            {contract.customerName}
                          </p>
                        </div>
                        <div>
                          <span className="text-[#9CA3AF]">Mã số doanh nghiệp:</span>
                          <p className="font-mono font-medium text-[#111827]">
                            {selectedCustomer?.taxCode || contract.customerTaxCode || '—'}
                          </p>
                        </div>
                      </div>
                    </div>

                    <div className="bg-[#F8FAFC] p-4 rounded-lg border border-[#E5E7EB] space-y-3">
                      <h3 className="font-bold text-[#1E3A8A] uppercase tracking-wider text-[11px] flex items-center gap-1.5">
                        <Calendar className="w-3.5 h-3.5" />
                        Thời hạn &amp; Giá trị hợp đồng
                      </h3>
                      <div className="grid grid-cols-2 gap-4">
                        <div>
                          <span className="text-[#9CA3AF]">Mã hợp đồng:</span>
                          <p className="font-mono font-bold text-[#1E3A8A] mt-0.5">
                            {contract.code}
                          </p>
                        </div>
                        <div>
                          <span className="text-[#9CA3AF]">Loại hợp đồng:</span>
                          <p className="font-semibold text-[#111827] mt-0.5">
                            {contract.contractType || 'Chưa phân loại'}
                          </p>
                        </div>
                        <div>
                          <span className="text-[#9CA3AF]">Ngày bắt đầu:</span>
                          <p className="font-medium text-[#111827] mt-0.5">{contract.effectiveFrom}</p>
                        </div>
                        <div>
                          <span className="text-[#9CA3AF]">Ngày kết thúc:</span>
                          <p className="font-medium text-[#111827] mt-0.5">{contract.effectiveTo}</p>
                        </div>
                        <div className="col-span-2 pt-2 border-t border-[#E5E7EB]">
                          <span className="text-[#9CA3AF]">Tổng giá trị hợp đồng:</span>
                          <p className="font-bold text-lg text-[#16A34A] mt-0.5">
                            {formatCurrency(contract.contractValue, contract.currency)}
                          </p>
                        </div>
                      </div>
                    </div>
                  </div>

                  {/* Cột phải: Điều khoản thanh toán & Dịch vụ */}
                  <div className="space-y-5">
                    <div className="bg-[#F8FAFC] p-4 rounded-lg border border-[#E5E7EB] space-y-3">
                      <h3 className="font-bold text-[#1E3A8A] uppercase tracking-wider text-[11px] flex items-center gap-1.5">
                        <DollarSign className="w-3.5 h-3.5" />
                        Điều khoản thanh toán
                      </h3>
                      <p className="text-[#111827] leading-relaxed">
                        {contract.paymentTerms || 'Thanh toán chuyển khoản định kỳ 30 ngày.'}
                      </p>
                    </div>

                    <div className="bg-[#F8FAFC] p-4 rounded-lg border border-[#E5E7EB] space-y-3">
                      <h3 className="font-bold text-[#1E3A8A] uppercase tracking-wider text-[11px] flex items-center gap-1.5">
                        <FileCheck2 className="w-3.5 h-3.5" />
                        Điều khoản dịch vụ &amp; Cam kết
                      </h3>
                      <RichTextViewer
                        value={contract.serviceTerms}
                        fallback="Cam kết chất lượng vận tải và an toàn bốc dỡ cảng biển."
                        className="text-[#111827] leading-relaxed"
                      />
                    </div>

                    {/* TASK-86: Kế toán phụ trách thanh toán */}
                    <ContractAccountantCard
                      contractId={contract.id}
                      contractStatus={contract.status}
                      paymentOwnerUserId={paymentOwnerUserId}
                      paymentOwnerName={contract.paymentOwnerName}
                      paymentOwnerUsername={contract.paymentOwnerUsername}
                      onAssigned={(newOwnerId) => setPaymentOwnerUserId(newOwnerId)}
                    />
                  </div>
                </div>

                {/* Phần TỆP ĐÍNH KÈM HIỂN THỊ TRỰC TIẾP TRÊN TAB THÔNG TIN CHUNG */}
                <div className="bg-[#F8FAFC] p-4 rounded-lg border border-[#E5E7EB] space-y-3">
                  <div className="flex items-center justify-between">
                    <h3 className="font-bold text-[#1E3A8A] uppercase tracking-wider text-[11px] flex items-center gap-1.5">
                      <FileText className="w-3.5 h-3.5 text-[#2563EB]" />
                      Hồ sơ &amp; Tệp đính kèm ({attachments.length} tài liệu)
                    </h3>
                  </div>

                  {renderVersionedAttachmentsSection(false)}
                </div>
              </div>
            )}

            {/* Tab 2: Tiến độ phê duyệt (tất cả quy trình liên quan đến hợp đồng) */}
            {detailTab === 'workflow' && (
              <ContractWorkflowProgressPanel
                contract={contract}
                initialContractTimeline={timeline}
              />
            )}

            {/* Tab 3: Phụ lục hợp đồng */}
            {detailTab === 'annexes' && contract && (
              <ContractAddendaTab contract={contract} />
            )}

            {/* Tab 3b: Bảng giá */}
            {detailTab === 'pricing' && (
              <ContractPricingTab
                contractId={contract.id}
                contractCode={contract.code}
                contractStatus={contract.status}
                defaultValidFrom={effectiveFrom}
                defaultValidTo={effectiveTo}
              />
            )}

            {/* Tab 3c: Kỳ thanh toán */}
            {detailTab === 'periods' && (
              <ContractPeriodsTab
                contractId={contract.id}
                contractCode={contract.code}
                contractStatus={contract.status}
                contractEffectiveFrom={effectiveFrom}
                contractEffectiveTo={effectiveTo}
              />
            )}

            {/* Tab 3d: Thanh toán */}
            {detailTab === 'payments' && (
              <ContractPaymentsTab
                contractId={contract.id}
                contractCode={contract.code}
                paymentOwnerUserId={paymentOwnerUserId}
              />
            )}

            {/* Tab 4: Tệp đính kèm */}
            {detailTab === 'files' && (
              <div className="space-y-4">
                <div>
                  <h3 className="text-sm font-bold text-[#111827]">
                    Tệp đính kèm ({attachments.length} tệp)
                  </h3>
                </div>
                {renderVersionedAttachmentsSection(isStatusEditable)}
              </div>
            )}

            {/* Tab 5: Lịch sử thay đổi */}
            {detailTab === 'history' && (
              <div className="space-y-3 text-xs">
                <div className="flex items-center justify-between">
                  <p className="text-xs font-bold text-[#111827]">
                    Lịch sử thay đổi ({mergedChangeHistory.length} sự kiện)
                  </p>
                  <button
                    type="button"
                    onClick={() => void loadHistory()}
                    disabled={isLoadingHistory}
                    className="inline-flex items-center gap-1.5 rounded-lg border border-slate-200 bg-white px-2.5 py-1.5 text-[11px] font-semibold text-slate-700 hover:bg-slate-50 disabled:opacity-60"
                  >
                    <RefreshCw className={`h-3.5 w-3.5 ${isLoadingHistory ? 'animate-spin' : ''}`} />
                    <span>Làm mới</span>
                  </button>
                </div>

                {historyError && (
                  <div className="rounded-lg border border-red-200 bg-red-50 px-3.5 py-2.5 text-xs text-red-700">
                    {historyError}
                  </div>
                )}

                {isLoadingHistory && workflowHistory.length === 0 && auditLogs.length === 0 ? (
                  <div className="flex items-center justify-center gap-2 rounded-lg border border-[#E5E7EB] bg-[#F8FAFC] py-8 text-xs text-slate-500">
                    <Loader2 className="h-4 w-4 animate-spin text-[#2563EB]" />
                    <span>Đang tải lịch sử thay đổi...</span>
                  </div>
                ) : mergedChangeHistory.length === 0 ? (
                  <div className="rounded-lg border border-[#E5E7EB] bg-[#F8FAFC] py-8 text-center text-xs text-slate-500">
                    Chưa có lịch sử thay đổi nào cho hợp đồng này.
                  </div>
                ) : (
                  <div className="space-y-2.5">
                    {mergedChangeHistory.map((entry) => {
                      const styleMap = {
                        create: {
                          bg: 'bg-blue-50 text-blue-600',
                          border: 'border-slate-200 bg-white',
                          icon: <Clock className="w-4 h-4" />,
                        },
                        submit: {
                          bg: 'bg-sky-50 text-sky-600',
                          border: 'border-slate-200 bg-white',
                          icon: <Send className="w-4 h-4" />,
                        },
                        approve: {
                          bg: 'bg-emerald-50 text-emerald-600',
                          border: 'border-emerald-200 bg-emerald-50/30',
                          icon: <Check className="w-4 h-4" />,
                        },
                        revision: {
                          bg: 'bg-amber-100 text-amber-700',
                          border: 'border-amber-200 bg-amber-50/40',
                          icon: <RotateCcw className="w-4 h-4" />,
                        },
                        reject: {
                          bg: 'bg-red-100 text-red-700',
                          border: 'border-red-200 bg-red-50/40',
                          icon: <Ban className="w-4 h-4" />,
                        },
                        file: {
                          bg: 'bg-indigo-50 text-indigo-600',
                          border: 'border-slate-200 bg-white',
                          icon: <FileUp className="w-4 h-4" />,
                        },
                        audit: {
                          bg: 'bg-violet-50 text-violet-600',
                          border: 'border-violet-200/70 bg-violet-50/20',
                          icon: <FileEdit className="w-4 h-4" />,
                        },
                      }[entry.kind];

                      const hasDiff = Boolean(
                        entry.auditLog &&
                          (entry.auditLog.beforeJson || entry.auditLog.afterJson)
                      );
                      const isExpanded = expandedAuditId === entry.id;

                      return (
                        <div
                          key={entry.id}
                          className={`rounded-xl border p-3.5 flex items-start gap-3 ${styleMap.border}`}
                        >
                          <div
                            className={`flex h-8 w-8 shrink-0 items-center justify-center rounded-lg ${styleMap.bg}`}
                          >
                            {styleMap.icon}
                          </div>
                          <div className="min-w-0 flex-1">
                            <div className="flex flex-wrap items-center justify-between gap-2">
                              <div className="flex flex-wrap items-center gap-1.5">
                                <p className="font-semibold text-[#111827]">{entry.title}</p>
                                {entry.roundNumber && (
                                  <span className="rounded-full bg-slate-100 px-2 py-0.5 text-[10px] font-semibold text-slate-600">
                                    Vòng {entry.roundNumber}
                                  </span>
                                )}
                                {entry.badgeLabel && (
                                  <span className="rounded-full bg-violet-100 px-2 py-0.5 text-[10px] font-semibold text-violet-700">
                                    {entry.badgeLabel}
                                  </span>
                                )}
                              </div>
                              <span className="text-[11px] text-slate-500 tabular-nums">
                                {entry.occurredAtLabel}
                              </span>
                            </div>

                            {(entry.actor || entry.stepLabel) && (
                              <p className="mt-0.5 text-[11px] text-slate-600">
                                {entry.actor ? `Thực hiện bởi: ${entry.actor}` : ''}
                                {entry.actor && entry.stepLabel ? ' · ' : ''}
                                {entry.stepLabel || ''}
                              </p>
                            )}

                            {entry.comment && (
                              <p className="mt-1.5 rounded-lg border border-slate-200/80 bg-white/90 px-2.5 py-1.5 text-[11px] text-slate-700 whitespace-pre-wrap">
                                {entry.comment}
                              </p>
                            )}

                            {hasDiff && entry.auditLog && (
                              <div className="mt-2">
                                <button
                                  type="button"
                                  onClick={() =>
                                    setExpandedAuditId((prev) =>
                                      prev === entry.id ? null : entry.id
                                    )
                                  }
                                  className="inline-flex items-center gap-1 rounded-md border border-slate-200 bg-white px-2.5 py-1 text-[11px] font-semibold text-[#2563EB] hover:bg-blue-50/60"
                                >
                                  <span>{isExpanded ? 'Ẩn thay đổi' : 'Xem thay đổi'}</span>
                                  <ChevronDown
                                    className={`h-3.5 w-3.5 transition-transform ${
                                      isExpanded ? 'rotate-180' : ''
                                    }`}
                                  />
                                </button>
                                {isExpanded && (
                                  <div className="mt-2 space-y-1.5">
                                    <AuditDiffViewer
                                      beforeJson={entry.auditLog.beforeJson}
                                      afterJson={entry.auditLog.afterJson}
                                    />
                                    {entry.auditLog.correlationId && (
                                      <p className="text-[10px] text-slate-400 font-mono">
                                        CorrelationId: {entry.auditLog.correlationId}
                                      </p>
                                    )}
                                  </div>
                                )}
                              </div>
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
        </div>

        {/* Modal nhập lý do Từ chối / Yêu cầu chỉnh sửa (APR-03) */}
        {renderDeleteConfirmModal()}
        {renderSubmitConfirmModal()}
        {renderAttachmentAndRevisionModals()}
      </div>
    );
  }

  // =========================================================================
  // EDIT / CREATE MODE: WIZARD 3 BƯỚC ĐẦY ĐỦ
  // Cho phép chỉnh sửa toàn diện tất cả các thông tin và quản lý tệp đính kèm
  // =========================================================================
  return (
    <div className="flex-1 flex flex-col space-y-4">
      {/* Top Breadcrumb & Action */}
      <div className="flex items-center">
        <button
          type="button"
          onClick={requestLeaveEditing}
          aria-label="Quay lại"
          title="Quay lại"
          className="inline-flex h-9 w-9 shrink-0 items-center justify-center rounded-lg border border-slate-200 bg-white text-slate-600 shadow-sm transition hover:bg-slate-50 hover:text-slate-900"
        >
          <ArrowLeft className="w-4 h-4" />
        </button>
      </div>

      {/* Stepper Header (Figma Section 3.4.2) */}
      <div className="bg-white rounded-xl border border-[#E5E7EB] p-5 shadow-sm">
        <div className="flex items-center justify-center max-w-2xl mx-auto">
          {/* Step 1 */}
          <div
            className="flex items-center gap-2 cursor-pointer"
            onClick={() => setCurrentStep(1)}
          >
            <span
              className={`w-7 h-7 rounded-full text-xs font-bold flex items-center justify-center transition-colors ${
                currentStep > 1
                  ? 'bg-[#16A34A] text-white'
                  : currentStep === 1
                  ? 'bg-[#2563EB] text-white ring-4 ring-[#DBEAFE]'
                  : 'bg-[#F3F4F6] text-[#4B5563]'
              }`}
            >
              {currentStep > 1 ? '✓' : '1'}
            </span>
            <span
              className={`text-xs font-semibold ${
                currentStep === 1
                  ? 'text-[#2563EB]'
                  : currentStep > 1
                  ? 'text-[#16A34A]'
                  : 'text-[#9CA3AF]'
              }`}
            >
              Thông tin chung
            </span>
          </div>

          <div className="flex-1 h-0.5 mx-4 bg-[#E5E7EB]" />

          {/* Step 2 */}
          <div
            className="flex items-center gap-2 cursor-pointer"
            onClick={() => {
              if (title.trim() && hasActiveCustomer) setCurrentStep(2);
            }}
          >
            <span
              className={`w-7 h-7 rounded-full text-xs font-bold flex items-center justify-center transition-colors ${
                currentStep > 2
                  ? 'bg-[#16A34A] text-white'
                  : currentStep === 2
                  ? 'bg-[#2563EB] text-white ring-4 ring-[#DBEAFE]'
                  : 'bg-[#F3F4F6] text-[#4B5563]'
              }`}
            >
              {currentStep > 2 ? '✓' : '2'}
            </span>
            <span
              className={`text-xs font-semibold ${
                currentStep === 2
                  ? 'text-[#2563EB]'
                  : currentStep > 2
                  ? 'text-[#16A34A]'
                  : 'text-[#9CA3AF]'
              }`}
            >
              Điều khoản
            </span>
          </div>

          <div className="flex-1 h-0.5 mx-4 bg-[#E5E7EB]" />

          {/* Step 3 */}
          <div
            className="flex items-center gap-2 cursor-pointer"
            onClick={() => {
              if (title.trim() && hasActiveCustomer) setCurrentStep(3);
            }}
          >
            <span
              className={`w-7 h-7 rounded-full text-xs font-bold flex items-center justify-center transition-colors ${
                currentStep === 3
                  ? 'bg-[#2563EB] text-white ring-4 ring-[#DBEAFE]'
                  : 'bg-[#F3F4F6] text-[#4B5563]'
              }`}
            >
              3
            </span>
            <span
              className={`text-xs font-semibold ${
                currentStep === 3 ? 'text-[#2563EB]' : 'text-[#9CA3AF]'
              }`}
            >
              Đính kèm &amp; gửi
            </span>
          </div>
        </div>
      </div>

      {/* Error alert boxes */}
      {step1Error && currentStep === 1 && (
        <div className="p-3.5 bg-rose-50 border border-rose-200 rounded-lg flex items-center gap-2.5 text-xs text-rose-800 animate-fadeIn">
          <AlertCircle className="w-4 h-4 text-[#DC2626] shrink-0" />
          <span>{step1Error}</span>
        </div>
      )}
      {step2Error && currentStep === 2 && (
        <div className="p-3.5 bg-rose-50 border border-rose-200 rounded-lg flex items-center gap-2.5 text-xs text-rose-800 animate-fadeIn">
          <AlertCircle className="w-4 h-4 text-[#DC2626] shrink-0" />
          <span>{step2Error}</span>
        </div>
      )}
      {submitError ? (
        renderSubmitErrorBanner()
      ) : (
        generalError && (
          <div className="p-3.5 bg-rose-50 border border-rose-200 rounded-lg flex items-center gap-2.5 text-xs text-rose-800 animate-fadeIn">
            <AlertCircle className="w-4 h-4 text-[#DC2626] shrink-0" />
            <span>{generalError}</span>
          </div>
        )
      )}

      {/* Main Wizard Form Card */}
      <div className="bg-white rounded-xl border border-[#E5E7EB] p-6 shadow-sm">
        {/* STEP 1: Thông tin chung */}
        {currentStep === 1 && (
          <div className="space-y-6">
            <div className="border-b border-[#E5E7EB] pb-3 flex items-start justify-between gap-3 flex-wrap">
              <div>
                <h2 className="text-sm font-bold text-[#1E3A8A] uppercase tracking-wider">
                  Bước 1 – Thông tin hợp đồng &amp; Pháp nhân đối tác
                </h2>
                <p className="text-xs text-[#4B5563] mt-0.5">
                  Cập nhật thông tin cơ bản của hồ sơ. Khách hàng phải ở trạng thái Đang hoạt động để ký kết.
                </p>
              </div>

              {code && (
                <span className="inline-flex items-center gap-1.5 rounded-full bg-[#EFF6FF] border border-[#DBEAFE] px-3 py-1 text-[11px] font-medium text-[#1E3A8A]">
                  <Lock className="w-3 h-3" />
                  <span>
                    Mã HĐ: <strong className="font-mono">{code}</strong>
                  </span>
                </span>
              )}
            </div>

            <div className="space-y-5">
              <div className="grid grid-cols-1 sm:grid-cols-3 gap-5">
                {/* Tên hợp đồng */}
                <div className="sm:col-span-2">
                  <label className="block text-xs font-semibold text-[#4B5563] mb-1.5">
                    Tên hợp đồng <span className="text-[#DC2626]">*</span>
                  </label>
                  <input
                    type="text"
                    value={title}
                    onChange={(e) => setTitle(e.target.value)}
                    placeholder="Nhập tên hợp đồng (ví dụ: Hợp đồng dịch vụ logistics tổng hợp - Cty Nam Á 2026)"
                    className="w-full px-3 py-2 border border-[#E5E7EB] rounded-lg text-xs text-[#111827] focus:outline-none focus:ring-2 focus:ring-[#2563EB]/20 focus:border-[#2563EB]"
                  />
                </div>

                {/* Loại hợp đồng */}
                <div>
                  <label className="block text-xs font-semibold text-[#4B5563] mb-1.5">
                    Loại hợp đồng <span className="text-[#DC2626]">*</span>
                  </label>
                  <select
                    value={contractType}
                    onChange={(e) => setContractType(e.target.value)}
                    className="w-full px-3 py-2 border border-[#E5E7EB] bg-white rounded-lg text-xs font-medium text-[#111827] focus:outline-none focus:ring-2 focus:ring-[#2563EB]/20 focus:border-[#2563EB]"
                  >
                    <option value="Dịch vụ cảng">Dịch vụ cảng biển</option>
                    <option value="Vận chuyển hàng hóa">Vận chuyển hàng hóa</option>
                    <option value="Kho bãi & lưu kho">Kho bãi &amp; lưu kho bãi</option>
                    <option value="Dịch vụ logistics tích hợp">Dịch vụ logistics tích hợp trọn gói</option>
                  </select>
                </div>
              </div>

              <div className="grid grid-cols-1 sm:grid-cols-2 gap-5">
                {/* Khách hàng Dropdown with Search */}
                <div className="sm:col-span-2 relative">
                <label className="block text-xs font-semibold text-[#4B5563] mb-1.5">
                  Khách hàng đối tác <span className="text-[#DC2626]">*</span>
                </label>
                <button
                  type="button"
                  onClick={() => setIsCustomerDropdownOpen(!isCustomerDropdownOpen)}
                  className="w-full px-3 py-2 border border-[#E5E7EB] rounded-lg text-xs text-left flex items-center justify-between bg-white hover:border-[#9CA3AF] focus:outline-none focus:ring-2 focus:ring-[#2563EB]/20 focus:border-[#2563EB]"
                >
                  {selectedCustomer ? (
                    <span className="font-medium text-[#111827]">
                      {selectedCustomer.name} ({selectedCustomer.code}) — MSDN: {selectedCustomer.taxCode}
                    </span>
                  ) : (
                    <span className="text-[#9CA3AF]">
                      {contract?.customerName ? `${contract.customerName} (MSDN: ${contract.customerTaxCode || '—'})` : 'Chọn khách hàng đang hoạt động...'}
                    </span>
                  )}
                  <ChevronDown className="w-4 h-4 text-[#9CA3AF]" />
                </button>

                {isCustomerDropdownOpen && (
                  <div className="absolute top-full left-0 right-0 mt-1 bg-white rounded-xl border border-[#E5E7EB] shadow-xl z-30 p-2 text-xs animate-fadeIn">
                    <div className="relative mb-2">
                      <Search className="w-4 h-4 text-[#9CA3AF] absolute left-3 top-1/2 -translate-y-1/2" />
                      <input
                        type="text"
                        placeholder="Tìm tên công ty, mã KH hoặc mã số doanh nghiệp..."
                        value={customerSearch}
                        onChange={(e) => setCustomerSearch(e.target.value)}
                        className="w-full pl-9 pr-3 py-1.5 border border-[#E5E7EB] rounded-lg text-xs outline-none focus:border-[#2563EB]"
                        autoFocus
                      />
                    </div>

                    <div className="max-h-48 overflow-y-auto divide-y divide-[#E5E7EB]">
                      {filteredCustomers.length > 0 ? (
                        filteredCustomers.map((c) => (
                          <div
                            key={c.id}
                            onClick={() => {
                              setSelectedCustomerId(c.id);
                              setIsCustomerDropdownOpen(false);
                            }}
                            className="p-2.5 hover:bg-[#EFF6FF] cursor-pointer rounded-lg flex items-center justify-between transition-colors"
                          >
                            <div>
                              <p className="font-semibold text-[#111827]">{c.name}</p>
                              <p className="text-[11px] text-[#4B5563]">
                                Mã: {c.code} • MSDN: {c.taxCode}
                              </p>
                            </div>
                            <span className="px-2 py-0.5 rounded text-[10px] font-bold bg-emerald-50 text-[#16A34A] border border-emerald-200">
                              Đang hoạt động
                            </span>
                          </div>
                        ))
                      ) : (
                        <p className="p-3 text-center text-[#9CA3AF]">
                          Không có khách hàng hoạt động phù hợp
                        </p>
                      )}
                    </div>
                  </div>
                )}
              </div>

              {/* Hiệu lực từ ngày - đến ngày */}
              <div>
                <label className="block text-xs font-semibold text-[#4B5563] mb-1.5">
                  Hiệu lực từ ngày <span className="text-[#DC2626]">*</span>
                </label>
                <input
                  type="date"
                  value={effectiveFrom}
                  onChange={(e) => setEffectiveFrom(e.target.value)}
                  className="w-full px-3 py-2 border border-[#E5E7EB] rounded-lg text-xs text-[#111827] focus:outline-none focus:ring-2 focus:ring-[#2563EB]/20 focus:border-[#2563EB]"
                />
              </div>

              <div>
                <label className="block text-xs font-semibold text-[#4B5563] mb-1.5">
                  Hiệu lực đến ngày <span className="text-[#DC2626]">*</span>
                </label>
                <input
                  type="date"
                  value={effectiveTo}
                  onChange={(e) => setEffectiveTo(e.target.value)}
                  className="w-full px-3 py-2 border border-[#E5E7EB] rounded-lg text-xs text-[#111827] focus:outline-none focus:ring-2 focus:ring-[#2563EB]/20 focus:border-[#2563EB]"
                />
              </div>

              {/* Giá trị hợp đồng & Tiền tệ */}
              <div>
                <label className="block text-xs font-semibold text-[#4B5563] mb-1.5">
                  Giá trị hợp đồng <span className="text-[#DC2626]">*</span>
                </label>
                <input
                  type="number"
                  min="0"
                  step="1000000"
                  value={contractValue || ''}
                  onChange={(e) => setContractValue(Number(e.target.value) || 0)}
                  placeholder="0"
                  className="w-full px-3 py-2 border border-[#E5E7EB] rounded-lg text-xs font-medium text-[#111827] focus:outline-none focus:ring-2 focus:ring-[#2563EB]/20 focus:border-[#2563EB]"
                />
              </div>

              <div>
                <label className="block text-xs font-semibold text-[#4B5563] mb-1.5">
                  Đơn vị tiền tệ <span className="text-[#DC2626]">*</span>
                </label>
                <select
                  value={currency}
                  onChange={(e) => setCurrency(e.target.value)}
                  className="w-full px-3 py-2 border border-[#E5E7EB] bg-white rounded-lg text-xs font-medium text-[#111827] focus:outline-none focus:ring-2 focus:ring-[#2563EB]/20 focus:border-[#2563EB]"
                >
                  <option value="VND">VND (Việt Nam Đồng)</option>
                  <option value="USD">USD (Đô la Mỹ)</option>
                </select>
              </div>
              </div>
            </div>

            {/* Step 1 Actions */}
            <div className="pt-4 border-t border-[#E5E7EB] flex items-center justify-between">
              {mode === 'create' && (
                <button
                  type="button"
                  onClick={onBack}
                  className="px-4 py-2 border border-[#E5E7EB] text-xs font-semibold text-[#4B5563] hover:bg-[#F3F4F6] rounded-lg transition-colors"
                >
                  Hủy
                </button>
              )}

              <div className="flex items-center gap-2.5">
                <button
                  type="button"
                  onClick={handleSaveDraft}
                  className="inline-flex items-center gap-1.5 px-4 py-2 border border-[#E5E7EB] text-xs font-semibold text-[#1E3A8A] hover:bg-[#EFF6FF] rounded-lg transition-colors"
                >
                  <Save className="w-3.5 h-3.5" />
                  <span>Lưu nháp</span>
                </button>

                <button
                  type="button"
                  onClick={handleProceedStep1}
                  className="inline-flex items-center gap-1.5 px-4 py-2 bg-[#2563EB] hover:bg-blue-700 text-xs font-semibold text-white rounded-lg shadow-sm transition-all"
                >
                  <span>Tiếp theo</span>
                  <ChevronRight className="w-4 h-4" />
                </button>
              </div>
            </div>
          </div>
        )}

        {/* STEP 2: Điều khoản */}
        {currentStep === 2 && (
          <div className="space-y-6">
            <div className="border-b border-[#E5E7EB] pb-3">
              <h2 className="text-sm font-bold text-[#1E3A8A] uppercase tracking-wider">
                Bước 2 – Điều khoản thanh toán &amp; Cam kết dịch vụ
              </h2>
              <p className="text-xs text-[#4B5563] mt-0.5">
                Xác lập kỳ hạn thanh toán, chu kỳ đối soát và quy định chất lượng logistics cam kết.
              </p>
            </div>

            <div className="grid grid-cols-1 sm:grid-cols-2 gap-5">
              {/* Hạn thanh toán */}
              <div>
                <label className="block text-xs font-semibold text-[#4B5563] mb-1.5">
                  Hạn thanh toán <span className="text-[#DC2626]">*</span>
                </label>
                <select
                  value={paymentTermDays}
                  onChange={(e) => setPaymentTermDays(e.target.value)}
                  className="w-full px-3 py-2 border border-[#E5E7EB] bg-white rounded-lg text-xs font-medium text-[#111827] focus:outline-none focus:ring-2 focus:ring-[#2563EB]/20 focus:border-[#2563EB]"
                >
                  <option value="15 ngày">15 ngày kể từ ngày xuất hóa đơn</option>
                  <option value="30 ngày">30 ngày kể từ ngày xuất hóa đơn</option>
                  <option value="45 ngày">45 ngày kể từ ngày xuất hóa đơn</option>
                  <option value="60 ngày">60 ngày kể từ ngày xuất hóa đơn</option>
                </select>
              </div>

              {/* Kỳ thanh toán */}
              <div>
                <label className="block text-xs font-semibold text-[#4B5563] mb-1.5">
                  Kỳ thanh toán <span className="text-[#DC2626]">*</span>
                </label>
                <select
                  value={paymentCycle}
                  onChange={(e) => setPaymentCycle(e.target.value)}
                  className="w-full px-3 py-2 border border-[#E5E7EB] bg-white rounded-lg text-xs font-medium text-[#111827] focus:outline-none focus:ring-2 focus:ring-[#2563EB]/20 focus:border-[#2563EB]"
                >
                  <option value="Hàng tháng">Hàng tháng (Định kỳ ngày 25)</option>
                  <option value="Theo đợt">Theo từng đợt giao nhận hàng</option>
                  <option value="Khi phát sinh">Thanh toán ngay khi phát sinh dịch vụ</option>
                </select>
              </div>

              {/* Ghi chú thanh toán */}
              <div className="sm:col-span-2">
                <label className="block text-xs font-semibold text-[#4B5563] mb-1.5">
                  Ghi chú điều khoản thanh toán
                </label>
                <input
                  type="text"
                  value={paymentTerms}
                  onChange={(e) => setPaymentTerms(e.target.value)}
                  placeholder="Nhập ghi chú điều khoản thanh toán..."
                  className="w-full px-3 py-2 border border-[#E5E7EB] rounded-lg text-xs text-[#111827] focus:outline-none focus:ring-2 focus:ring-[#2563EB]/20 focus:border-[#2563EB]"
                />
              </div>

              {/* Điều khoản dịch vụ */}
              <div className="sm:col-span-2">
                <div className="mb-1.5 flex flex-wrap items-center justify-between gap-2">
                  <label className="block text-xs font-semibold text-[#4B5563]">
                    Nội dung điều khoản dịch vụ logistics
                  </label>
                  <button
                    type="button"
                    onClick={() => setServiceTerms(DEFAULT_LOGISTICS_SERVICE_TERMS)}
                    className="rounded-md border border-blue-200 bg-blue-50 px-2.5 py-1 text-[11px] font-semibold text-blue-700 hover:bg-blue-100 transition-colors"
                  >
                    Dùng mẫu chuẩn
                  </button>
                </div>
                <RichTextEditor
                  value={serviceTerms}
                  onChange={setServiceTerms}
                  maxLength={2000}
                  minHeight={180}
                  placeholder="Để trống sẽ tự động áp dụng mẫu điều khoản logistics chuẩn khi lưu..."
                />
              </div>
            </div>

            {/* Step 2 Actions */}
            <div className="pt-4 border-t border-[#E5E7EB] flex items-center justify-between">
              <button
                type="button"
                onClick={() => setCurrentStep(1)}
                aria-label="Quay lại"
                title="Quay lại"
                className="p-2 border border-[#E5E7EB] text-[#4B5563] hover:text-[#111827] hover:bg-[#F3F4F6] rounded-lg transition-colors"
              >
                <ArrowLeft className="w-4 h-4" />
              </button>

              <div className="flex items-center gap-2.5">
                <button
                  type="button"
                  onClick={handleSaveDraft}
                  className="inline-flex items-center gap-1.5 px-4 py-2 border border-[#E5E7EB] text-xs font-semibold text-[#1E3A8A] hover:bg-[#EFF6FF] rounded-lg transition-colors"
                >
                  <Save className="w-3.5 h-3.5" />
                  <span>Lưu nháp</span>
                </button>

                <button
                  type="button"
                  onClick={handleProceedStep2}
                  className="inline-flex items-center gap-1.5 px-4 py-2 bg-[#2563EB] hover:bg-blue-700 text-xs font-semibold text-white rounded-lg shadow-sm transition-all"
                >
                  <span>Tiếp theo</span>
                  <ChevronRight className="w-4 h-4" />
                </button>
              </div>
            </div>
          </div>
        )}

        {/* STEP 3: Đính kèm & xem lại (Figma Section 3.4.2 Contract/Create-Step3) */}
        {currentStep === 3 && (
          <div className="space-y-6">
            <div className="border-b border-[#E5E7EB] pb-3">
              <h2 className="text-sm font-bold text-[#1E3A8A] uppercase tracking-wider">
                Bước 3 – Tệp đính kèm &amp; Tóm tắt hồ sơ trình duyệt
              </h2>
              <p className="text-xs text-[#4B5563] mt-0.5">
                Tải lên bản thảo hợp đồng đã ký nháy (PDF, DOCX) và kiểm tra lại toàn bộ thông tin trước khi chuyển cấp rà soát.
              </p>
            </div>

            {/* File Upload Zone */}
            <div>
              <label className="block text-xs font-semibold text-[#4B5563] mb-1.5">
                Tệp hồ sơ đính kèm <span className="text-[#DC2626]">*</span> (yêu cầu ít nhất 1 tệp văn bản khi gửi duyệt)
              </label>

              <input
                ref={fileInputRef}
                type="file"
                multiple
                onChange={handleFileUpload}
                className="hidden"
                accept=".pdf,.png,.jpg,.jpeg"
              />

              {mode === 'detail' && contract?.id ? (
                renderVersionedAttachmentsSection(true)
              ) : (
                <>
                  <div
                    onClick={() => fileInputRef.current?.click()}
                    className="border-2 border-dashed border-[#DBEAFE] hover:border-[#2563EB] bg-[#EFF6FF]/40 hover:bg-[#EFF6FF]/70 rounded-xl p-6 text-center cursor-pointer transition-colors"
                  >
                    <UploadCloud className="w-8 h-8 text-[#2563EB] mx-auto mb-2" />
                    <p className="text-xs font-bold text-[#1E3A8A]">
                      Kéo thả tệp vào đây hoặc <span className="text-[#2563EB] underline">Chọn tệp từ máy tính</span>
                    </p>
                    <p className="text-[11px] text-[#9CA3AF] mt-1">
                      Hỗ trợ định dạng PDF, PNG, JPG – dung lượng tối đa 10 MB mỗi tệp
                    </p>
                  </div>

                  {/* Uploaded Files Table */}
                  {attachments.length > 0 && (
                    <div className="mt-4 border border-[#E5E7EB] rounded-lg overflow-hidden divide-y divide-[#E5E7EB]">
                      {attachments.map((file) => (
                        <div key={file.id} className="p-3 flex items-center justify-between hover:bg-[#F8FAFC]">
                          <div className="flex items-center gap-3">
                            <FileText className="w-4 h-4 text-[#2563EB] shrink-0" />
                            <div>
                              <p className="text-xs font-medium text-[#111827]">{file.fileName}</p>
                              <span className="text-[10px] text-[#9CA3AF]">
                                {(file.sizeBytes / (1024 * 1024)).toFixed(2)} MB • {file.uploadedAt || 'Hôm nay'}
                              </span>
                            </div>
                          </div>

                          <div className="flex items-center gap-3">
                            <button
                              type="button"
                              onClick={() => handleToggleMainDoc(file.id)}
                              className={`px-2 py-0.5 rounded text-[10px] font-semibold transition-colors ${
                                file.isMainDocument
                                  ? 'bg-[#16A34A] text-white'
                                  : 'bg-[#F3F4F6] text-[#4B5563] hover:bg-[#E5E7EB]'
                              }`}
                            >
                              {file.isMainDocument ? '✓ Tệp chính' : 'Đặt làm tệp chính'}
                            </button>

                            <button
                              type="button"
                              onClick={() => void handleDeleteAttachment(file.id)}
                              className="p-1 text-[#9CA3AF] hover:text-[#DC2626] transition-colors"
                              title="Xóa tệp"
                            >
                              <Trash2 className="w-3.5 h-3.5" />
                            </button>
                          </div>
                        </div>
                      ))}
                    </div>
                  )}
                </>
              )}
            </div>

            {/* Tóm tắt hồ sơ (Figma Section 3.4.2) */}
            <div className="p-4 rounded-xl bg-[#F8FAFC] border border-[#E5E7EB] space-y-2.5">
              <h3 className="text-xs font-bold text-[#1E3A8A] uppercase tracking-wider">
                Tóm tắt thông tin hồ sơ
              </h3>
              <div className="grid grid-cols-1 sm:grid-cols-2 gap-2 text-xs">
                <div>
                  <span className="text-[#9CA3AF]">Khách hàng: </span>
                  <strong className="text-[#111827]">
                    {selectedCustomer?.name || contract?.customerName || 'Chưa chọn'}
                  </strong>
                </div>
                <div>
                  <span className="text-[#9CA3AF]">Mã HĐ: </span>
                  <strong className="font-mono text-[#111827]">
                    {code || '[Hệ thống tự sinh khi lưu]'}
                  </strong>
                </div>
                <div>
                  <span className="text-[#9CA3AF]">Thời hạn hiệu lực: </span>
                  <strong className="text-[#111827]">
                    {effectiveFrom || '—'} đến {effectiveTo || '—'}
                  </strong>
                </div>
                <div>
                  <span className="text-[#9CA3AF]">Tổng giá trị: </span>
                  <strong className="text-[#16A34A]">{formatCurrency(contractValue, currency)}</strong>
                </div>
                <div className="sm:col-span-2">
                  <span className="text-[#9CA3AF]">Điều khoản: </span>
                  <span className="text-[#111827]">
                    {paymentTermDays}, {paymentCycle}
                  </span>
                </div>
              </div>
            </div>

            {/* Step 3 Actions */}
            <div className="pt-4 border-t border-[#E5E7EB] flex items-center justify-between">
              <button
                type="button"
                disabled={isSubmitting || isUploadingFiles}
                onClick={() => setCurrentStep(2)}
                aria-label="Quay lại"
                title="Quay lại"
                className="p-2 border border-[#E5E7EB] text-[#4B5563] hover:text-[#111827] hover:bg-[#F3F4F6] disabled:opacity-50 disabled:cursor-not-allowed rounded-lg transition-colors"
              >
                <ArrowLeft className="w-4 h-4" />
              </button>

              <div className="flex items-center gap-2.5">
                <button
                  type="button"
                  disabled={isSubmitting || isUploadingFiles}
                  onClick={handleSaveDraft}
                  className="inline-flex items-center gap-1.5 px-4 py-2 border border-[#E5E7EB] text-xs font-semibold text-[#1E3A8A] hover:bg-[#EFF6FF] disabled:opacity-50 disabled:cursor-not-allowed rounded-lg transition-colors"
                >
                  {isSubmitting ? <Loader2 className="w-3.5 h-3.5 animate-spin" /> : <Save className="w-3.5 h-3.5" />}
                  <span>{isSubmitting ? 'Đang lưu...' : mode === 'detail' ? 'Lưu thay đổi' : 'Lưu nháp'}</span>
                </button>

                <div className="relative group">
                  <button
                    type="button"
                    disabled={!canSubmitApproval || isSubmitting || isUploadingFiles}
                    onClick={openSubmitConfirmModal}
                    className="inline-flex items-center gap-1.5 px-5 py-2 bg-[#2563EB] hover:bg-blue-700 disabled:opacity-40 disabled:cursor-not-allowed text-xs font-semibold text-white rounded-lg shadow-sm transition-all"
                  >
                    {isSubmitting ? <Loader2 className="w-3.5 h-3.5 animate-spin" /> : <Send className="w-3.5 h-3.5" />}
                    <span>{isSubmitting ? 'Đang gửi...' : 'Gửi trình duyệt'}</span>
                  </button>

                  {!canSubmitApproval && (
                    <div className="absolute bottom-full right-0 mb-2 hidden group-hover:block w-64 p-2 bg-slate-900 text-white text-[11px] rounded-lg shadow-xl z-50">
                      Chỉ gửi duyệt khi chọn khách hàng đang hoạt động, ngày hiệu lực hợp lệ và có ít nhất 1 tệp đính kèm.
                    </div>
                  )}
                </div>
              </div>
            </div>
          </div>
        )}
      </div>

      {/* Confirmation Modal (Figma Frame Contract/Submit-Confirm #11) */}
      {renderSubmitConfirmModal()}

      {showDiscardEditConfirm && (
        <div
          role="dialog"
          aria-modal="true"
          aria-labelledby="discard-edit-title"
          className="fixed inset-0 !m-0 z-[70] flex items-center justify-center bg-slate-900/50 p-4"
        >
          <div className="w-full max-w-md space-y-4 rounded-xl border border-[#E5E7EB] bg-white p-6 shadow-2xl">
            <div>
              <h2 id="discard-edit-title" className="text-base font-bold text-[#111827]">
                Bỏ các thay đổi chưa lưu?
              </h2>
              <p className="mt-2 text-sm leading-relaxed text-[#4B5563]">
                Bạn đã chỉnh sửa thông tin hồ sơ. Nếu quay lại, các thay đổi này sẽ bị hủy.
              </p>
            </div>
            <div className="flex flex-wrap justify-end gap-2 border-t border-[#E5E7EB] pt-4">
              <button
                type="button"
                onClick={() => setShowDiscardEditConfirm(false)}
                className="rounded-lg border border-[#E5E7EB] px-4 py-2 text-xs font-semibold text-[#4B5563] hover:bg-[#F3F4F6]"
              >
                Tiếp tục chỉnh sửa
              </button>
              <button
                type="button"
                onClick={discardEditsAndReturn}
                className="rounded-lg bg-[#2563EB] px-4 py-2 text-xs font-semibold text-white hover:bg-blue-700"
              >
                Bỏ thay đổi và quay lại
              </button>
            </div>
          </div>
        </div>
      )}
      {renderAttachmentAndRevisionModals()}
    </div>
  );
};
