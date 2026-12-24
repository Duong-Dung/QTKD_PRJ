import React, { useEffect, useMemo, useState } from 'react';
import {
  AlertCircle,
  Check,
  CheckCircle2,
  Loader2,
  Search,
  UserCheck,
  UserCog,
  X,
} from 'lucide-react';
import { ApiError, getCurrentUser, getUsers } from '../services/api';
import { contractService } from '../services/contractService';
import type { UserDto } from '../types/identity';

interface ContractAccountantCardProps {
  contractId: string;
  contractStatus?: string;
  paymentOwnerUserId?: string | null;
  paymentOwnerName?: string | null;
  paymentOwnerUsername?: string | null;
  onAssigned?: (newOwnerUserId: string) => void;
}

const ACCOUNTING_DEPARTMENT_CODE = 'TCKT';

function canManageContractAccountant(user: UserDto | null): boolean {
  if (!user) return false;
  const roles = (user.roles || []).map((r) => r.trim().toUpperCase());
  const permissions = (user.permissions || []).map((p) => p.trim().toLowerCase());
  const deptCode = user.department?.code?.trim().toUpperCase();
  const hasPermission =
    permissions.length === 0 || permissions.includes('contract.assign_accountant');
  const isAdmin = roles.includes('ADMIN');
  const isAccountingManager =
    roles.includes('MANAGER') && deptCode === ACCOUNTING_DEPARTMENT_CODE;
  return hasPermission && (isAdmin || isAccountingManager);
}

export const ContractAccountantCard: React.FC<ContractAccountantCardProps> = ({
  contractId,
  contractStatus,
  paymentOwnerUserId,
  paymentOwnerName,
  paymentOwnerUsername,
  onAssigned,
}) => {
  const [currentUser, setCurrentUser] = useState<UserDto | null>(null);
  const [allUsers, setAllUsers] = useState<UserDto[]>([]);
  const [assignedUserId, setAssignedUserId] = useState<string | null>(paymentOwnerUserId ?? null);
  const [isLoading, setIsLoading] = useState<boolean>(true);
  const [isModalOpen, setIsModalOpen] = useState<boolean>(false);
  const [searchQuery, setSearchQuery] = useState<string>('');
  const [selectedUserId, setSelectedUserId] = useState<string>('');
  const [isSaving, setIsSaving] = useState<boolean>(false);
  const [saveError, setSaveError] = useState<string | null>(null);
  const [successMessage, setSuccessMessage] = useState<string | null>(null);

  useEffect(() => {
    setAssignedUserId(paymentOwnerUserId ?? null);
  }, [paymentOwnerUserId]);

  useEffect(() => {
    let cancelled = false;
    setIsLoading(true);

    (async () => {
      try {
        const me = await getCurrentUser();
        if (cancelled) return;
        setCurrentUser(me);

        // Nạp danh sách người dùng nếu có quyền xem (Admin / Quản lý)
        try {
          const users = await getUsers();
          if (!cancelled) {
            setAllUsers(users);
          }
        } catch {
          // Nhân viên không có quyền xem danh sách user vẫn xem được thông tin cơ bản
        }
      } catch {
        // Bỏ qua nếu phiên chưa sẵn sàng
      } finally {
        if (!cancelled) {
          setIsLoading(false);
        }
      }
    })();

    return () => {
      cancelled = true;
    };
  }, [contractId]);

  const canAssign = useMemo(() => canManageContractAccountant(currentUser), [currentUser]);
  const isContractEligible =
    !contractStatus || contractStatus === 'Approved' || contractStatus === 'Active';

  // Danh sách chọn CHỈ gồm người phòng Kế toán (TCKT) đang hoạt động
  const activeAccountants = useMemo(() => {
    return allUsers
      .filter(
        (u) =>
          u.isActive === true &&
          u.department?.code?.trim().toUpperCase() === ACCOUNTING_DEPARTMENT_CODE
      )
      .sort((a, b) => a.fullName.localeCompare(b.fullName, 'vi'));
  }, [allUsers]);

  const assignedUser = useMemo(() => {
    if (!assignedUserId) return null;
    if (currentUser && currentUser.id === assignedUserId) return currentUser;
    return allUsers.find((u) => u.id === assignedUserId) ?? null;
  }, [assignedUserId, allUsers, currentUser]);

  const filteredAccountants = useMemo(() => {
    const q = searchQuery.trim().toLowerCase();
    if (!q) return activeAccountants;
    return activeAccountants.filter(
      (u) =>
        u.fullName.toLowerCase().includes(q) ||
        u.username.toLowerCase().includes(q) ||
        (u.email ?? '').toLowerCase().includes(q)
    );
  }, [activeAccountants, searchQuery]);

  const handleOpenModal = () => {
    setSaveError(null);
    setSuccessMessage(null);
    setSearchQuery('');
    const initial =
      assignedUserId && activeAccountants.some((u) => u.id === assignedUserId)
        ? assignedUserId
        : activeAccountants[0]?.id ?? '';
    setSelectedUserId(initial);
    setIsModalOpen(true);
  };

  const handleSave = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!selectedUserId) {
      setSaveError('Vui lòng chọn nhân sự phòng Kế toán đang hoạt động.');
      return;
    }

    setIsSaving(true);
    setSaveError(null);
    try {
      const updated = await contractService.assignContractAccountant(contractId, selectedUserId);
      const nextOwnerId = updated.paymentOwnerUserId ?? selectedUserId;
      setAssignedUserId(nextOwnerId);
      onAssigned?.(nextOwnerId);
      setIsModalOpen(false);
      setSuccessMessage('Đã cập nhật Kế toán phụ trách hợp đồng thành công.');
    } catch (err) {
      if (err instanceof ApiError) {
        setSaveError(err.message);
      } else {
        setSaveError('Không thể cập nhật Kế toán phụ trách. Vui lòng thử lại.');
      }
    } finally {
      setIsSaving(false);
    }
  };

  return (
    <div className="bg-[#F8FAFC] p-4 rounded-lg border border-[#E5E7EB] space-y-3">
      <div className="flex items-center justify-between gap-2">
        <h3 className="font-bold text-[#1E3A8A] uppercase tracking-wider text-[11px] flex items-center gap-1.5">
          <UserCheck className="w-3.5 h-3.5" />
          Kế toán phụ trách thanh toán
        </h3>

        {canAssign && (
          <button
            type="button"
            disabled={!isContractEligible}
            title={
              isContractEligible
                ? undefined
                : 'Chỉ gán/đổi Kế toán cho hợp đồng đã duyệt (Approved) hoặc đang hiệu lực (Active).'
            }
            onClick={handleOpenModal}
            className="inline-flex items-center gap-1.5 px-2.5 py-1 bg-white hover:bg-[#EFF6FF] border border-[#CBD5E1] hover:border-[#2563EB] disabled:opacity-50 disabled:cursor-not-allowed rounded-lg text-[11px] font-semibold text-[#1E3A8A] transition-colors"
          >
            <UserCog className="w-3.5 h-3.5" />
            <span>{assignedUserId ? 'Đổi Kế toán' : 'Gán Kế toán'}</span>
          </button>
        )}
      </div>

      {canAssign && !isContractEligible && (
        <p className="text-[11px] text-[#6B7280]">
          Chỉ có thể gán hoặc đổi Kế toán phụ trách khi hợp đồng ở trạng thái Đã duyệt (Approved) hoặc Đang hiệu lực (Active).
        </p>
      )}

      {isLoading ? (
        <div className="flex items-center gap-2 text-xs text-[#6B7280] py-1">
          <Loader2 className="w-3.5 h-3.5 animate-spin" />
          <span>Đang tải thông tin Kế toán phụ trách...</span>
        </div>
      ) : assignedUser ? (
        <div className="flex items-center justify-between gap-3 bg-white p-3 rounded-lg border border-[#E5E7EB]">
          <div className="flex items-center gap-3 min-w-0">
            <div className="w-8 h-8 rounded-full bg-[#EFF6FF] text-[#1D4ED8] font-bold text-xs flex items-center justify-center shrink-0">
              {assignedUser.fullName
                .split(' ')
                .filter(Boolean)
                .slice(-2)
                .map((part) => part[0]?.toUpperCase())
                .join('') || 'KT'}
            </div>
            <div className="min-w-0">
              <p className="font-semibold text-xs text-[#111827] truncate">
                {assignedUser.fullName}
              </p>
              <p className="text-[11px] text-[#6B7280] truncate">
                @{assignedUser.username} · {assignedUser.email}
              </p>
            </div>
          </div>
          <div className="flex items-center gap-1.5 shrink-0">
            {assignedUser.isActive === false && (
              <span className="inline-flex items-center px-2 py-0.5 rounded-full text-[10px] font-semibold bg-amber-50 text-amber-800 border border-amber-200">
                Tài khoản đã khóa
              </span>
            )}
            <span className="inline-flex items-center px-2 py-0.5 rounded-full text-[10px] font-semibold bg-[#ECFDF5] text-[#047857] border border-[#A7F3D0]">
              {assignedUser.department?.name || 'Tài chính - Kế toán'}
            </span>
          </div>
        </div>
      ) : assignedUserId ? (
        <div className="flex items-center justify-between gap-3 bg-white p-3 rounded-lg border border-[#E5E7EB]">
          <div className="flex items-center gap-3 min-w-0">
            <div className="w-8 h-8 rounded-full bg-[#EFF6FF] text-[#1D4ED8] font-bold text-xs flex items-center justify-center shrink-0">
              {(paymentOwnerName || 'KT')
                .split(' ')
                .filter(Boolean)
                .slice(-2)
                .map((part) => part[0]?.toUpperCase())
                .join('') || 'KT'}
            </div>
            <div className="min-w-0">
              <p className="font-semibold text-xs text-[#111827] truncate">
                {paymentOwnerName || 'Đã gán Kế toán phụ trách'}
              </p>
              <p className="text-[11px] text-[#6B7280] truncate">
                {paymentOwnerUsername ? `Mã NV: @${paymentOwnerUsername}` : assignedUserId}
              </p>
            </div>
          </div>
          <span className="inline-flex items-center px-2 py-0.5 rounded-full text-[10px] font-semibold bg-[#ECFDF5] text-[#047857] border border-[#A7F3D0] shrink-0">
            Tài chính - Kế toán
          </span>
        </div>
      ) : (
        <div className="bg-white p-3 rounded-lg border border-dashed border-[#D1D5DB] text-xs text-[#6B7280]">
          Chưa gán Kế toán phụ trách cho hợp đồng này.
        </div>
      )}

      {successMessage && (
        <div className="flex items-center gap-1.5 text-[11px] text-[#047857] bg-[#ECFDF5] border border-[#A7F3D0] rounded-lg px-2.5 py-1.5">
          <CheckCircle2 className="w-3.5 h-3.5 shrink-0" />
          <span>{successMessage}</span>
        </div>
      )}

      {/* Modal chọn Kế toán phụ trách */}
      {isModalOpen && (
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-slate-900/40 backdrop-blur-[1px] p-4">
          <div className="bg-white rounded-2xl shadow-xl border border-[#E5E7EB] w-full max-w-md overflow-hidden">
            <div className="px-5 py-4 border-b border-[#E5E7EB] flex items-center justify-between">
              <div className="flex items-center gap-2">
                <UserCog className="w-4 h-4 text-[#1E3A8A]" />
                <h4 className="font-bold text-sm text-[#111827]">
                  {assignedUserId ? 'Đổi Kế toán phụ trách' : 'Gán Kế toán phụ trách'}
                </h4>
              </div>
              <button
                type="button"
                onClick={() => setIsModalOpen(false)}
                className="p-1 text-[#6B7280] hover:text-[#111827] rounded-lg hover:bg-[#F3F4F6]"
                aria-label="Đóng"
              >
                <X className="w-4 h-4" />
              </button>
            </div>

            <form onSubmit={handleSave} className="p-5 space-y-4">
              <div className="space-y-2.5">
                <label
                  htmlFor="contract-accountant-search"
                  className="block text-xs font-semibold text-[#374151]"
                >
                  Tìm và chọn nhân sự phòng Tài chính - Kế toán (đang hoạt động)
                </label>

                {activeAccountants.length === 0 ? (
                  <div className="p-3 rounded-lg bg-[#FEF3C7] border border-[#FDE68A] text-xs text-[#92400E]">
                    Hiện không có nhân sự phòng Kế toán (TCKT) nào đang hoạt động.
                  </div>
                ) : (
                  <>
                    <div className="relative">
                      <Search className="w-4 h-4 text-[#9CA3AF] absolute left-3 top-1/2 -translate-y-1/2 pointer-events-none" />
                      <input
                        id="contract-accountant-search"
                        type="search"
                        value={searchQuery}
                        onChange={(e) => setSearchQuery(e.target.value)}
                        placeholder="Nhập tên, mã nhân viên (@username) hoặc email..."
                        autoFocus
                        className="w-full rounded-xl border border-[#D1D5DB] bg-white pl-9 pr-3 py-2 text-xs text-[#111827] placeholder-[#9CA3AF] focus:border-[#2563EB] focus:outline-none focus:ring-2 focus:ring-[#2563EB]/20"
                      />
                    </div>

                    <div className="max-h-56 overflow-y-auto rounded-xl border border-[#E5E7EB] divide-y divide-[#F3F4F6] bg-white">
                      {filteredAccountants.length === 0 ? (
                        <div className="p-4 text-center text-xs text-[#6B7280]">
                          Không tìm thấy nhân sự Kế toán phù hợp với &ldquo;{searchQuery}&rdquo;.
                        </div>
                      ) : (
                        filteredAccountants.map((acc) => {
                          const isSelected = acc.id === selectedUserId;
                          return (
                            <button
                              key={acc.id}
                              type="button"
                              onClick={() => setSelectedUserId(acc.id)}
                              className={`w-full px-3.5 py-2.5 text-left flex items-center justify-between gap-2 transition-colors ${
                                isSelected
                                  ? 'bg-[#EFF6FF] text-[#1E3A8A]'
                                  : 'hover:bg-[#F9FAFB] text-[#111827]'
                              }`}
                            >
                              <div className="min-w-0">
                                <p className="text-xs font-semibold truncate">{acc.fullName}</p>
                                <p className="text-[11px] text-[#6B7280] truncate">
                                  @{acc.username} · {acc.email}
                                </p>
                              </div>
                              {isSelected && (
                                <Check className="w-4 h-4 text-[#2563EB] shrink-0" />
                              )}
                            </button>
                          );
                        })
                      )}
                    </div>
                  </>
                )}
              </div>

              {saveError && (
                <div className="flex items-start gap-2 rounded-xl bg-[#FEF2F2] border border-[#FECACA] p-3 text-xs text-[#B91C1C]">
                  <AlertCircle className="w-4 h-4 shrink-0 mt-0.5" />
                  <span>{saveError}</span>
                </div>
              )}

              <div className="flex items-center justify-end gap-2 pt-2 border-t border-[#F3F4F6]">
                <button
                  type="button"
                  onClick={() => setIsModalOpen(false)}
                  disabled={isSaving}
                  className="px-3.5 py-2 rounded-xl border border-[#D1D5DB] bg-white text-xs font-semibold text-[#374151] hover:bg-[#F9FAFB] disabled:opacity-50"
                >
                  Hủy
                </button>
                <button
                  type="submit"
                  disabled={isSaving || activeAccountants.length === 0 || !selectedUserId}
                  className="inline-flex items-center gap-1.5 px-4 py-2 rounded-xl bg-[#1E3A8A] hover:bg-[#1E40AF] text-white text-xs font-semibold transition-colors disabled:opacity-50"
                >
                  {isSaving && <Loader2 className="w-3.5 h-3.5 animate-spin" />}
                  <span>Lưu phân công</span>
                </button>
              </div>
            </form>
          </div>
        </div>
      )}
    </div>
  );
};
