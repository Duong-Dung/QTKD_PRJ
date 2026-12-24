import { useEffect, useState } from 'react';
import { Sidebar } from '../components/Sidebar';
import { Header } from '../components/Header';
import { ContractList } from '../components/ContractList';
import { ContractForm } from '../components/ContractForm';
import { Contract, Customer } from '../types/contract';
import { contractService } from '../services/contractService';
import { customerService } from '../services/customerService';
import { useNavigate } from 'react-router-dom';

export function StandaloneContractApp() {
  const navigate = useNavigate();
  const [currentSidebarTab, setCurrentSidebarTab] = useState('contracts');
  const [view, setView] = useState<'list' | 'create' | 'detail'>('list');
  const [selectedContract, setSelectedContract] = useState<Contract | null>(null);
  const [contracts, setContracts] = useState<Contract[]>([]);
  const [customers, setCustomers] = useState<Customer[]>([]);
  const [toastMessage, setToastMessage] = useState<{ title: string; desc: string } | null>(null);

  useEffect(() => {
    let active = true;
    void (async () => {
      try {
        const [contractsPaged, customersPaged] = await Promise.all([
          contractService.getContracts({ pageSize: 100 }),
          customerService.getCustomers({ pageSize: 100 }),
        ]);
        if (!active) return;
        setContracts(contractsPaged.items ?? []);
        setCustomers(
          (customersPaged.items ?? []).map((c) => ({
            id: c.id,
            code: c.code,
            name: c.name,
            taxCode: c.taxCode,
            status: (
              c.statusName === 'Active' ||
              c.status === 1 ||
              String(c.status).toLowerCase() === 'active'
                ? 'Active'
                : 'Suspended'
            ) as 'Active' | 'Suspended',
          }))
        );
      } catch {
        if (!active) return;
        setContracts([]);
        setCustomers([]);
      }
    })();
    return () => {
      active = false;
    };
  }, []);

  const handleOpenCreate = () => {
    setSelectedContract(null);
    setView('create');
  };

  const handleOpenDetail = (contract: Contract) => {
    setSelectedContract(contract);
    setView('detail');
  };

  const handleBackToList = () => {
    setView('list');
    setSelectedContract(null);
  };

  const handleDeleteContract = (contract: Contract): string | null => {
    setContracts((previous) => previous.filter((item) => item.id !== contract.id));
    setView('list');
    setSelectedContract(null);
    setToastMessage({ title: 'Đã xóa hồ sơ', desc: `Hồ sơ ${contract.code} đã được xóa.` });
    return null;
  };

  const handleSaveContract = (
    data: Partial<Contract>,
    action: 'save_draft' | 'submit_approval'
  ) => {
    const isSubmit = action === 'submit_approval';
    const status = isSubmit ? 'PendingApproval' : 'Draft';

    if (view === 'create') {
      const newContract: Contract = {
        id: `c-${Date.now()}`,
        code: data.code || `HD-2026-${String(contracts.length + 1).padStart(4, '0')}`,
        title: data.title || '',
        contractType: data.contractType,
        customerId: data.customerId || '',
        customerName: data.customerName || '',
        customerTaxCode: data.customerTaxCode || '',
        effectiveFrom: data.effectiveFrom || '',
        effectiveTo: data.effectiveTo || '',
        contractValue: data.contractValue || 0,
        currency: data.currency || 'VND',
        paymentTerms: data.paymentTerms || '',
        serviceTerms: data.serviceTerms || '',
        status: status,
        ownerName: 'VAN PHU HIEU',
        attachments: data.attachments || [],
        createdAt: new Date().toISOString(),
        updatedAt: new Date().toISOString(),
      };

      setContracts((prev) => [newContract, ...prev]);

      if (isSubmit) {
        setToastMessage({
          title: 'Hồ sơ đã được gửi phê duyệt',
          desc: `Hợp đồng ${newContract.code} đã được chuyển sang trạng thái Chờ duyệt.`,
        });
      } else {
        setToastMessage({
          title: 'Đã lưu hợp đồng ở trạng thái Bản nháp',
          desc: 'Bạn có thể tiếp tục chỉnh sửa và gửi duyệt sau.',
        });
      }
    } else if (view === 'detail' && selectedContract) {
      const updatedList = contracts.map((c) => {
        if (c.id === selectedContract.id) {
          return {
            ...c,
            ...data,
            status: status,
            updatedAt: new Date().toISOString(),
          } as Contract;
        }
        return c;
      });

      setContracts(updatedList);

      if (isSubmit) {
        setToastMessage({
          title: 'Hồ sơ đã được gửi phê duyệt',
          desc: `Hợp đồng ${selectedContract.code} đã được chuyển sang trạng thái Chờ duyệt.`,
        });
      } else {
        setToastMessage({
          title: 'Đã cập nhật bản nháp thành công',
          desc: 'Các thay đổi của bạn đã được lưu vào hệ thống.',
        });
      }
    }

    setView('list');
    setSelectedContract(null);

    setTimeout(() => {
      setToastMessage(null);
    }, 6000);
  };

  return (
    <div className="flex h-screen w-screen overflow-hidden bg-slate-50 relative">
      {/* Top Banner to switch back to integrated portal */}
      <div className="absolute top-2 right-4 z-50">
        <button
          onClick={() => navigate('/')}
          className="px-3 py-1 bg-slate-800 text-white text-xs font-semibold rounded-full shadow hover:bg-slate-700 transition-colors flex items-center space-x-1.5"
        >
          <span>← Quay lại Cổng đăng nhập / Hệ thống chính</span>
        </button>
      </div>

      {/* Sidebar Navigation */}
      <Sidebar
        currentTab={currentSidebarTab}
        onSelectTab={(tabId) => {
          setCurrentSidebarTab(tabId);
          if (tabId === 'contracts') {
            setView('list');
          }
        }}
      />

      {/* Main App Container */}
      <div className="flex-1 flex flex-col h-full overflow-hidden">
        {/* Header Bar */}
        <Header
          breadcrumbs={[
            'Quản lý kinh doanh',
            view === 'list'
              ? 'Hợp đồng'
              : view === 'create'
              ? 'Tạo hợp đồng'
              : `Chi tiết: ${selectedContract?.code || 'Hợp đồng'}`,
          ]}
        />

        {/* View Switcher */}
        {view === 'list' ? (
          <ContractList
            contracts={contracts}
            onOpenCreate={handleOpenCreate}
            onOpenDetail={handleOpenDetail}
            toastMessage={toastMessage}
            onCloseToast={() => setToastMessage(null)}
          />
        ) : (
          <ContractForm
            mode={view}
            contract={selectedContract}
            customers={customers}
            onBack={handleBackToList}
            onSave={handleSaveContract}
            onDelete={handleDeleteContract}
          />
        )}
      </div>
    </div>
  );
}

export default StandaloneContractApp;
