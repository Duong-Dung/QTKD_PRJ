import { useState, useEffect, useCallback } from 'react';
import { useLocation, useNavigate } from 'react-router-dom';
import { useAuth } from '../auth/AuthContext';
import { ContractList } from '../components/ContractList';
import { ContractForm } from '../components/ContractForm';
import type { Contract, Customer } from '../types/contract';
import { INITIAL_CONTRACTS, INITIAL_CUSTOMERS } from '../data/mockData';
import {
  contractService,
  generateIdempotencyKey,
  mapBackendDtoToContract,
} from '../services/contractService';
import { customerService } from '../services/customerService';
import { ApiError } from '../services/api';
import { CheckCircle2, X } from 'lucide-react';

export default function ContractsPage() {
  const { user } = useAuth();
  const location = useLocation();
  const navigate = useNavigate();
  const [contracts, setContracts] = useState<Contract[]>(INITIAL_CONTRACTS);
  const [customers, setCustomers] = useState<Customer[]>(INITIAL_CUSTOMERS);
  const [isLoading, setIsLoading] = useState(false);
  const [viewMode, setViewMode] = useState<'list' | 'create' | 'detail' | 'edit'>('list');
  const [selectedContract, setSelectedContract] = useState<Contract | null>(null);
  const [preselectedCustomerId, setPreselectedCustomerId] = useState<string | undefined>(undefined);
  const [toastMessage, setToastMessage] = useState<{ title: string; desc: string } | null>(null);

  // Tự động tắt Toast sau 4 giây (theo Figma Section 2.5)
  useEffect(() => {
    if (toastMessage) {
      const timer = setTimeout(() => {
        setToastMessage(null);
      }, 4000);
      return () => clearTimeout(timer);
    }
  }, [toastMessage]);

  // 1. Tải danh sách hợp đồng thực tế từ Backend Database (TASK-31)
  const loadContracts = useCallback(async () => {
    setIsLoading(true);
    try {
      const paged = await contractService.getContracts({ pageSize: 100 });
      if (paged.items && paged.items.length > 0) {
        setContracts(paged.items);
      }
    } catch (err) {
      console.warn('Không thể tải hợp đồng từ API Backend, tiếp tục với dữ liệu mẫu:', err);
    } finally {
      setIsLoading(false);
    }
  }, []);

  // 2. Tải danh sách khách hàng Active thực tế từ Backend Database (TASK-25 / TASK-22)
  const loadCustomers = useCallback(async () => {
    try {
      const paged = await customerService.getCustomers({ pageSize: 100 });
      if (paged.items && paged.items.length > 0) {
        setCustomers(
          paged.items.map((c) => {
            const isActive =
              c.statusName === 'Active' ||
              c.status === 1 ||
              String(c.status).toLowerCase() === 'active';
            return {
              id: c.id,
              code: c.code,
              name: c.name,
              taxCode: c.taxCode,
              status: (isActive ? 'Active' : 'Suspended') as 'Active' | 'Suspended',
            };
          })
        );
      }
    } catch (err) {
      console.warn('Không thể tải danh sách khách hàng từ API Backend:', err);
    }
  }, []);

  useEffect(() => {
    void loadContracts();
    void loadCustomers();
  }, [loadContracts, loadCustomers]);

  useEffect(() => {
    const navState = location.state as {
      action?: 'create' | 'detail';
      customerId?: string;
      contractId?: string;
    } | null;

    if (!navState?.action) return;

    if (navState.action === 'create') {
      setSelectedContract(null);
      setPreselectedCustomerId(navState.customerId);
      setViewMode('create');
    } else if (navState.action === 'detail' && navState.contractId) {
      const targetId = navState.contractId;
      contractService
        .getContractById(targetId)
        .then((freshContract) => {
          setSelectedContract(freshContract);
          setPreselectedCustomerId(undefined);
          setViewMode('detail');
        })
        .catch(() => {
          const fallback = contracts.find((c) => c.id === targetId);
          if (fallback) {
            setSelectedContract(fallback);
            setPreselectedCustomerId(undefined);
            setViewMode('detail');
          }
        });
    }

    navigate(location.pathname, { replace: true, state: null });
  }, [location.state, location.pathname, navigate, contracts]);

  const handleOpenCreate = () => {
    setSelectedContract(null);
    setPreselectedCustomerId(undefined);
    setViewMode('create');
  };

  // 3. Mở chi tiết hợp đồng và nạp dữ liệu đính kèm thật từ Database (TASK-31 & TASK-28)
  const handleOpenDetail = async (contract: Contract) => {
    setSelectedContract(contract);
    setViewMode('detail');
    try {
      const freshContract = await contractService.getContractById(contract.id);
      setSelectedContract(freshContract);
    } catch (err) {
      console.warn('Không thể nạp dữ liệu chi tiết từ API, dùng dữ liệu hiện có:', err);
    }
  };

  // 4. Mở trực tiếp chế độ chỉnh sửa hợp đồng (3-step wizard)
  const handleOpenEdit = async (contract: Contract) => {
    setSelectedContract(contract);
    setViewMode('edit');
    try {
      const freshContract = await contractService.getContractById(contract.id);
      setSelectedContract(freshContract);
    } catch (err) {
      console.warn('Không thể nạp dữ liệu chi tiết từ API, dùng dữ liệu hiện có:', err);
    }
  };

  const handleBack = () => {
    setViewMode('list');
    setSelectedContract(null);
    setPreselectedCustomerId(undefined);
  };

  // 5. Lưu hợp đồng thực tế vào Database qua API (TASK-27, TASK-28, TASK-47, TASK-48)
  const handleSave = async (
    contractData: Partial<Contract>,
    action: 'save_draft' | 'submit_approval',
    submitOptions?: { comment?: string; idempotencyKey?: string }
  ) => {
    const isSubmit = action === 'submit_approval';

    if (viewMode === 'create') {
      setIsLoading(true);
      let createdContractId: string | null = null;
      try {
        // 5.1. Tạo hợp đồng nháp thực tế trên PostgreSQL (TASK-27)
        const createdDto = await contractService.createContract({
          code: contractData.code || undefined,
          customerId: contractData.customerId!,
          title: contractData.title!,
          effectiveFrom: contractData.effectiveFrom!,
          effectiveTo: contractData.effectiveTo!,
          contractValue: contractData.contractValue || 0,
          currency: contractData.currency || 'VND',
          paymentTerms: contractData.paymentTerms,
          serviceTerms: contractData.serviceTerms,
          ownerUserId: user?.id,
        });
        createdContractId = createdDto.id;

        // 5.2. Upload tệp đính kèm mới nếu có (TASK-28)
        if (createdContractId && contractData.attachments && contractData.attachments.length > 0) {
          for (const att of contractData.attachments) {
            if (att.rawFile) {
              await contractService.uploadAttachment(createdContractId, att.rawFile, att.isMainDocument);
            }
          }
        }

        // 5.3. Nếu người dùng chọn Gửi trình duyệt ngay từ Wizard -> gọi API submit thật (TASK-47/48)
        if (isSubmit && createdContractId) {
          const idemKey = submitOptions?.idempotencyKey || generateIdempotencyKey();
          const submitRes = await contractService.submitContract(
            createdContractId,
            { comment: submitOptions?.comment },
            idemKey
          );
          await loadContracts();
          const fresh = await contractService.getContractById(createdContractId);
          setSelectedContract(fresh);
          setViewMode('detail');
          setToastMessage({
            title: submitRes.isIdempotentReplay ? 'Yêu cầu đã được xử lý trước đó' : 'Gửi trình duyệt thành công!',
            desc: `Hợp đồng ${fresh.code} đã chuyển sang bước ${submitRes.currentStepOrder} của quy trình duyệt.`,
          });
          return;
        }

        await loadContracts();
        setToastMessage({
          title: 'Tạo hợp đồng thành công!',
          desc: `Hợp đồng ${createdDto.code} đã được lưu ở trạng thái Bản nháp (Draft).`,
        });
        setViewMode('list');
        setSelectedContract(null);
      } catch (err) {
        // Nếu đã tạo được hợp đồng nháp nhưng bước Submit trả về lỗi (ví dụ 422 thiếu điều kiện)
        // thì chuyển sang màn hình Chi tiết hợp đồng vừa lưu để hiển thị danh sách điều kiện thiếu.
        if (createdContractId) {
          try {
            const savedDraft = await contractService.getContractById(createdContractId);
            setSelectedContract(savedDraft);
            setViewMode('detail');
            await loadContracts();
          } catch {
            // Bỏ qua nếu không nạp lại được
          }
        }
        throw err;
      } finally {
        setIsLoading(false);
      }
      return;
    }

    if ((viewMode === 'detail' || viewMode === 'edit') && selectedContract) {
      setIsLoading(true);
      try {
        // 5.4. Cập nhật hợp đồng trên PostgreSQL (TASK-61)
        const updatedDto = await contractService.updateContract(selectedContract.id, {
          title: contractData.title ?? selectedContract.title,
          effectiveFrom: contractData.effectiveFrom ?? selectedContract.effectiveFrom,
          effectiveTo: contractData.effectiveTo ?? selectedContract.effectiveTo,
          contractValue: contractData.contractValue ?? selectedContract.contractValue,
          currency: contractData.currency ?? selectedContract.currency,
          paymentTerms: contractData.paymentTerms ?? selectedContract.paymentTerms,
          serviceTerms: contractData.serviceTerms ?? selectedContract.serviceTerms,
          ownerUserId: user?.id ?? selectedContract.ownerId,
        });

        // Upload tệp đính kèm mới nếu có (TASK-28)
        if (contractData.attachments && contractData.attachments.length > 0) {
          for (const att of contractData.attachments) {
            if (att.rawFile) {
              await contractService.uploadAttachment(selectedContract.id, att.rawFile, att.isMainDocument);
            }
          }
        }

        if (isSubmit) {
          const idemKey = submitOptions?.idempotencyKey || generateIdempotencyKey();
          const submitRes = await contractService.submitContract(
            selectedContract.id,
            { comment: submitOptions?.comment },
            idemKey
          );
          const fresh = await contractService.getContractById(selectedContract.id);
          setSelectedContract(fresh);
          setContracts((prev) => prev.map((c) => (c.id === fresh.id ? fresh : c)));
          await loadContracts();
          setViewMode('detail');
          setToastMessage({
            title: submitRes.isIdempotentReplay ? 'Yêu cầu đã được xử lý trước đó' : 'Gửi trình duyệt thành công!',
            desc: `Hợp đồng ${fresh.code} đã chuyển sang bước ${submitRes.currentStepOrder} của quy trình duyệt.`,
          });
          return;
        }

        const fresh = await contractService.getContractById(selectedContract.id);
        setSelectedContract(fresh);
        setContracts((prev) => prev.map((c) => (c.id === fresh.id ? fresh : c)));
        await loadContracts();
        setToastMessage({
          title: 'Cập nhật thành công!',
          desc: `Thông tin hợp đồng ${updatedDto.code} đã được cập nhật thành công.`,
        });
        setViewMode('detail');
      } finally {
        setIsLoading(false);
      }
    }
  };

  // 6. Gửi trình duyệt trực tiếp từ màn hình Chi tiết hợp đồng (TASK-48)
  const handleSubmitContract = async (
    contractId: string,
    comment: string | undefined,
    idempotencyKey: string
  ) => {
    const submitRes = await contractService.submitContract(
      contractId,
      { comment },
      idempotencyKey
    );

    let freshContract: Contract;
    try {
      freshContract = await contractService.getContractById(contractId);
    } catch {
      freshContract = mapBackendDtoToContract(
        submitRes.contract,
        selectedContract?.attachments ?? []
      );
    }

    setSelectedContract(freshContract);
    setContracts((prev) =>
      prev.some((c) => c.id === freshContract.id)
        ? prev.map((c) => (c.id === freshContract.id ? freshContract : c))
        : [freshContract, ...prev]
    );

    void loadContracts();

    setToastMessage({
      title: submitRes.isIdempotentReplay
        ? 'Hợp đồng đã được gửi duyệt trước đó'
        : 'Gửi trình duyệt thành công!',
      desc: submitRes.isIdempotentReplay
        ? `Yêu cầu trùng Idempotency-Key cho hợp đồng ${freshContract.code} đã trả về kết quả đã xử lý (Bước ${submitRes.currentStepOrder}).`
        : `Hợp đồng ${freshContract.code} đã được chuyển sang trạng thái Đang rà soát (Bước ${submitRes.currentStepOrder}).`,
    });
  };

  // 7. Upload tệp đính kèm trực tiếp từ màn hình Chi tiết hợp đồng (TASK-28 / TASK-48)
  const handleUploadAttachmentsInDetail = async (
    contractId: string,
    files: { rawFile: File; isMainDocument: boolean }[]
  ) => {
    for (const item of files) {
      await contractService.uploadAttachment(contractId, item.rawFile, item.isMainDocument);
    }
    const fresh = await contractService.getContractById(contractId);
    setSelectedContract(fresh);
    setContracts((prev) => prev.map((c) => (c.id === fresh.id ? fresh : c)));
    setToastMessage({
      title: 'Tải lên tệp thành công',
      desc: `Đã lưu ${files.length} tệp đính kèm vào hồ sơ hợp đồng ${fresh.code}.`,
    });
  };

  // Phê duyệt hợp đồng (APR-01)
  const handleApprove = (contractId: string) => {
    setContracts((prev) =>
      prev.map((c) =>
        c.id === contractId
          ? {
              ...c,
              status: 'Approved',
              currentAssignee: 'Ban Giám đốc (Đã duyệt)',
              updatedAt: new Date().toISOString().replace('T', ' ').substring(0, 16),
            }
          : c
      )
    );
    if (selectedContract && selectedContract.id === contractId) {
      setSelectedContract((prev) =>
        prev ? { ...prev, status: 'Approved', currentAssignee: 'Ban Giám đốc (Đã duyệt)' } : null
      );
    }
    setToastMessage({
      title: 'Phê duyệt thành công!',
      desc: 'Hợp đồng đã được xác nhận phê duyệt chính thức theo quy trình APR-01.',
    });
  };

  // Từ chối phê duyệt (APR-03)
  const handleReject = (contractId: string, reason: string) => {
    setContracts((prev) =>
      prev.map((c) =>
        c.id === contractId
          ? {
              ...c,
              status: 'Rejected',
              currentAssignee: 'Kinh doanh (Đã từ chối)',
              updatedAt: new Date().toISOString().replace('T', ' ').substring(0, 16),
            }
          : c
      )
    );
    if (selectedContract && selectedContract.id === contractId) {
      setSelectedContract((prev) =>
        prev ? { ...prev, status: 'Rejected', currentAssignee: 'Kinh doanh (Đã từ chối)' } : null
      );
    }
    setToastMessage({
      title: 'Đã từ chối hợp đồng',
      desc: `Lý do: "${reason}". Hồ sơ đã được chuyển lại người lập.`,
    });
  };

  // Yêu cầu chỉnh sửa (APR-03)
  const handleRequestRevision = (contractId: string, reason: string) => {
    setContracts((prev) =>
      prev.map((c) =>
        c.id === contractId
          ? {
              ...c,
              status: 'RevisionRequested',
              currentAssignee: 'Kinh doanh (Cần chỉnh sửa)',
              updatedAt: new Date().toISOString().replace('T', ' ').substring(0, 16),
            }
          : c
      )
    );
    if (selectedContract && selectedContract.id === contractId) {
      setSelectedContract((prev) =>
        prev ? { ...prev, status: 'RevisionRequested', currentAssignee: 'Kinh doanh (Cần chỉnh sửa)' } : null
      );
    }
    setToastMessage({
      title: 'Đã gửi yêu cầu chỉnh sửa',
      desc: `Nội dung: "${reason}". Hồ sơ đã mở khóa để nhân viên cập nhật.`,
    });
  };

  return (
    <div className="contracts-page-wrapper w-full h-full flex flex-col min-h-0 relative">
      {/* Universal Floating Toast (Figma Section 2.5: Toast tự ẩn sau 4s) */}
      {toastMessage && (
        <div className="fixed bottom-6 right-6 z-50 max-w-sm w-full bg-white border border-[#E5E7EB] rounded-xl shadow-2xl p-4 flex items-start gap-3 animate-fadeIn">
          <CheckCircle2 className="w-5 h-5 text-[#16A34A] shrink-0 mt-0.5" />
          <div className="flex-1 min-w-0">
            <h4 className="text-xs font-bold text-[#111827]">{toastMessage.title}</h4>
            <p className="text-[11px] text-[#4B5563] mt-0.5">{toastMessage.desc}</p>
          </div>
          <button
            type="button"
            onClick={() => setToastMessage(null)}
            className="text-[#9CA3AF] hover:text-[#111827] p-1"
          >
            <X className="w-4 h-4" />
          </button>
        </div>
      )}

      {viewMode === 'list' ? (
        <ContractList
          contracts={contracts}
          onOpenCreate={handleOpenCreate}
          onOpenDetail={handleOpenDetail}
          onOpenEdit={handleOpenEdit}
          toastMessage={toastMessage}
          onCloseToast={() => setToastMessage(null)}
          isLoading={isLoading}
          onRefresh={loadContracts}
        />
      ) : (
        <ContractForm
          mode={viewMode}
          contract={selectedContract}
          initialCustomerId={preselectedCustomerId}
          customers={customers}
          onBack={handleBack}
          onSave={handleSave}
          onSubmitContract={handleSubmitContract}
          onUploadAttachments={handleUploadAttachmentsInDetail}
          onApprove={handleApprove}
          onReject={handleReject}
          onRequestRevision={handleRequestRevision}
        />
      )}
    </div>
  );
}
