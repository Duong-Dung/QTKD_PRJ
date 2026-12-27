import { useEffect, useState } from 'react';
import { contractService } from '../services/contractService';
import type { Contract } from '../types/contract';
import { ContractPricingTab } from '../components/ContractPricingTab';
import ProductionWorkspacePage from './ProductionWorkspacePage';
import PaymentWorkspacePage from './PaymentWorkspacePage';

interface Sprint3ModuleWorkspacePageProps {
  mode: 'pricing' | 'production' | 'payments';
}

export default function Sprint3ModuleWorkspacePage({ mode }: Sprint3ModuleWorkspacePageProps) {
  if (mode === 'production') {
    return <ProductionWorkspacePage />;
  }
  if (mode === 'payments') {
    return <PaymentWorkspacePage />;
  }

  return <PricingWorkspace />;
}

function PricingWorkspace() {
  const [contracts, setContracts] = useState<Contract[]>([]);
  const [selectedContractId, setSelectedContractId] = useState<string>('');
  const [isLoading, setIsLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let active = true;
    (async () => {
      setIsLoading(true);
      try {
        const paged = await contractService.getContracts({ pageSize: 100 });
        if (!active) return;
        setContracts(paged.items);
        const preferred =
          paged.items.find((c) => c.status === 'Approved' || c.status === 'Active') ??
          paged.items[0];
        setSelectedContractId(preferred?.id ?? '');
      } catch (err) {
        if (!active) return;
        setError(err instanceof Error ? err.message : 'Không thể tải danh sách hợp đồng.');
      } finally {
        if (active) setIsLoading(false);
      }
    })();
    return () => {
      active = false;
    };
  }, []);

  const selectedContract = contracts.find((c) => c.id === selectedContractId) ?? null;

  const title = 'Quản lý Biểu giá & Phiên bản';

  return (
    <div className="space-y-4">
      <div className="bg-white rounded-xl border border-[#E5E7EB] p-5 shadow-sm flex flex-col sm:flex-row sm:items-center sm:justify-between gap-3">
        <div>
          <h2 className="text-base font-bold text-[#111827]">{title}</h2>
          <p className="text-xs text-[#4B5563] mt-0.5">
            Chọn hợp đồng để thao tác nghiệp vụ trực tiếp hoặc mở chi tiết từ trang Hợp đồng.
          </p>
        </div>

        <div className="min-w-[260px]">
          <select
            aria-label="Chọn hợp đồng"
            value={selectedContractId}
            onChange={(e) => setSelectedContractId(e.target.value)}
            className="w-full h-9 px-3 rounded-lg border border-[#E5E7EB] bg-white text-xs text-[#111827]"
          >
            {contracts.length === 0 ? (
              <option value="">Chưa có hợp đồng nào</option>
            ) : (
              contracts.map((c) => (
                <option key={c.id} value={c.id}>
                  {c.code} — {c.title} ({c.status})
                </option>
              ))
            )}
          </select>
        </div>
      </div>

      {error && (
        <div className="p-3 rounded-lg bg-rose-50 border border-rose-200 text-xs text-rose-700">
          {error}
        </div>
      )}

      {isLoading ? (
        <div className="bg-white rounded-xl border border-[#E5E7EB] p-8 text-center text-xs text-[#6B7280]">
          Đang tải dữ liệu hợp đồng...
        </div>
      ) : !selectedContract ? (
        <div className="bg-white rounded-xl border border-[#E5E7EB] p-8 text-center text-xs text-[#6B7280]">
          Chưa có hợp đồng nào trong hệ thống. Vui lòng tạo và duyệt một hợp đồng trước.
        </div>
      ) : (
        <div className="bg-white rounded-xl border border-[#E5E7EB] p-6 shadow-sm">
          <ContractPricingTab
            contractId={selectedContract.id}
            contractCode={selectedContract.code}
            contractStatus={selectedContract.status}
            defaultValidFrom={selectedContract.effectiveFrom.split('T')[0]}
            defaultValidTo={selectedContract.effectiveTo.split('T')[0]}
          />
        </div>
      )}
    </div>
  );
}
