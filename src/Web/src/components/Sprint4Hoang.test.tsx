import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { ContractForm } from './ContractForm';
import { ContractPaymentsTab } from './ContractPaymentsTab';
import { StatusBadge } from './StatusBadge';
import { contractService } from '../services/contractService';
import { paymentService } from '../services/paymentService';
import { productionService } from '../services/productionService';
import { getWorkflowTimeline } from '../services/api';
import type { Contract } from '../types/contract';
import type { PaymentStatementDto } from '../types/payment';

vi.mock('../services/contractService', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../services/contractService')>();
  return {
    ...actual,
    contractService: {
      ...actual.contractService,
      extendContract: vi.fn(),
      cancelContract: vi.fn(),
    },
  };
});

vi.mock('../services/paymentService', () => ({
  paymentService: {
    getByContract: vi.fn(),
    getById: vi.fn(),
    create: vi.fn(),
    preview: vi.fn(),
    reconcile: vi.fn(),
    submit: vi.fn(),
    cancel: vi.fn(),
    createAdjustment: vi.fn(),
    getWorkflowTimeline: vi.fn(),
  },
}));

vi.mock('../services/productionService', () => ({
  productionService: {
    getPeriodsByContract: vi.fn(),
  },
}));

vi.mock('../services/api', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../services/api')>();
  return { ...actual, getWorkflowTimeline: vi.fn() };
});

vi.mock('../auth/AuthContext', () => ({
  useAuth: () => ({ user: { id: 'owner-1', fullName: 'Kế toán A' } }),
}));

const baseContract: Contract = {
  id: 'ctr-1',
  code: 'HD-2026-S4',
  title: 'Hợp đồng kiểm thử Sprint 4',
  customerId: 'cus-1',
  customerName: 'Công ty Logistics Biển Đông',
  customerTaxCode: '0301234567',
  effectiveFrom: '2026-01-01',
  effectiveTo: '2026-12-31',
  contractValue: 1_000_000_000,
  currency: 'VND',
  paymentTerms: '30 ngày',
  serviceTerms: 'Bốc dỡ cảng',
  status: 'Active',
  ownerName: 'NV Kinh doanh',
  ownerId: 'u-sales',
  paymentOwnerUserId: 'owner-1',
  attachments: [],
  createdAt: '2026-01-01T00:00:00Z',
};

const approvedStatement: PaymentStatementDto = {
  id: 'pay-orig-1',
  statementNumber: 'BTT-HD-2026-S4-01',
  contractId: 'ctr-1',
  customerId: 'cus-1',
  periodId: 'per-1',
  periodCode: '2026-01',
  periodName: 'Kỳ 01/2026',
  totalAmount: 5_000_000,
  vatAmount: 500_000,
  grandTotal: 5_500_000,
  status: 5,
  statusName: 'Approved',
  workflowInstanceId: 'wf-orig-1',
  createdAt: '2026-02-01T00:00:00Z',
  lines: [
    {
      id: 'line-1',
      serviceCode: 'CONT',
      serviceName: 'Nâng hạ container',
      unit: 'Container',
      unitPrice: 500_000,
      quantity: 10,
      amount: 5_000_000,
      vatRate: 0.1,
      vatAmount: 500_000,
      lineTotal: 5_500_000,
    },
  ],
};

describe('Sprint 4 Hoang UI Components (TASK-106 & TASK-109)', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.mocked(getWorkflowTimeline).mockResolvedValue(null as never);
    vi.mocked(paymentService.getWorkflowTimeline).mockResolvedValue(null);
  });

  it('TASK-106: renders distinct Active and Expired badges and allows Extend & Cancel with mandatory reason', async () => {
    const user = userEvent.setup();
    render(
      <div>
        <StatusBadge status="Active" />
        <StatusBadge status="Expired" />
        <StatusBadge status="Cancelled" />
      </div>,
    );
    expect(screen.getByText('Hoạt động')).toBeInTheDocument();
    expect(screen.getByText('Hết hiệu lực')).toBeInTheDocument();
    expect(screen.getByText('Đã hủy')).toBeInTheDocument();

    vi.mocked(contractService.extendContract).mockResolvedValue({
      ...baseContract,
      effectiveTo: '2027-06-30',
      extendedReason: 'Gia hạn thêm 6 tháng',
      extendedAt: '2026-12-01T08:00:00Z',
    });

    vi.mocked(contractService.cancelContract).mockResolvedValue({
      ...baseContract,
      status: 'Cancelled',
      cancelledReason: 'Hai bên thống nhất thanh lý',
      cancelledAt: '2026-12-02T09:00:00Z',
    });

    const onUpdated = vi.fn();
    render(
      <ContractForm
        mode="detail"
        contract={baseContract}
        customers={[]}
        onBack={vi.fn()}
        onSave={vi.fn()}
        onContractUpdated={onUpdated}
      />,
    );

    await user.click(screen.getByRole('button', { name: /gia hạn/i }));
    const confirmExtendBtn = screen.getByRole('button', { name: /xác nhận gia hạn/i });
    expect(confirmExtendBtn).toBeDisabled();

    await user.type(screen.getByLabelText(/ngày hết hạn mới/i), '2027-06-30');
    await user.type(screen.getByLabelText(/lý do gia hạn/i), 'Gia hạn thêm 6 tháng');
    expect(confirmExtendBtn).toBeEnabled();
    await user.click(confirmExtendBtn);

    await waitFor(() => {
      expect(contractService.extendContract).toHaveBeenCalledWith('ctr-1', {
        newEffectiveTo: '2027-06-30',
        reason: 'Gia hạn thêm 6 tháng',
      });
      expect(onUpdated).toHaveBeenCalled();
    });

    await user.click(screen.getByRole('button', { name: /hủy hợp đồng/i }));
    const confirmCancelBtn = screen.getByRole('button', { name: /xác nhận hủy hợp đồng/i });
    expect(confirmCancelBtn).toBeDisabled();

    await user.type(screen.getByLabelText(/lý do hủy hợp đồng/i), 'Hai bên thống nhất thanh lý');
    await user.click(confirmCancelBtn);

    await waitFor(() => {
      expect(contractService.cancelContract).toHaveBeenCalledWith(
        'ctr-1',
        'Hai bên thống nhất thanh lý',
      );
    });
  });

  it('TASK-109: shows Create Adjustment on Approved statement, displays Adjustment badge and Original link', async () => {
    const user = userEvent.setup();
    const adjustmentStatement: PaymentStatementDto = {
      ...approvedStatement,
      id: 'pay-adj-1',
      statementNumber: 'BTT-HD-2026-S4-01-DC01',
      status: 2,
      statusName: 'Calculated',
      totalAmount: 6_000_000,
      vatAmount: 600_000,
      grandTotal: 6_600_000,
      isAdjustment: true,
      originalStatementId: 'pay-orig-1',
      originalStatementNumber: 'BTT-HD-2026-S4-01',
      adjustmentReason: 'Bổ sung 2 container phát sinh',
    };

    vi.mocked(productionService.getPeriodsByContract).mockResolvedValue([]);
    vi.mocked(paymentService.getByContract)
      .mockResolvedValueOnce([approvedStatement])
      .mockResolvedValue([adjustmentStatement, approvedStatement]);
    vi.mocked(paymentService.createAdjustment).mockResolvedValue(adjustmentStatement);

    render(
      <ContractPaymentsTab
        contractId="ctr-1"
        contractCode="HD-2026-S4"
        paymentOwnerUserId="owner-1"
      />,
    );

    await waitFor(() => {
      expect(screen.getByRole('button', { name: /tạo điều chỉnh/i })).toBeInTheDocument();
    });

    await user.click(screen.getByRole('button', { name: /tạo điều chỉnh/i }));
    const createAdjBtn = screen.getByRole('button', { name: /tạo hồ sơ điều chỉnh/i });
    expect(createAdjBtn).toBeDisabled();

    await user.type(
      screen.getByPlaceholderText(/nhập lý do điều chỉnh/i),
      'Bổ sung 2 container phát sinh',
    );
    expect(createAdjBtn).toBeEnabled();
    await user.click(createAdjBtn);

    await waitFor(() => {
      expect(paymentService.createAdjustment).toHaveBeenCalledWith(
        'pay-orig-1',
        expect.objectContaining({ reason: 'Bổ sung 2 container phát sinh' }),
      );
      expect(screen.getAllByText(/hồ sơ điều chỉnh/i).length).toBeGreaterThan(0);
      expect(screen.getByRole('button', { name: /bảng gốc: BTT-HD-2026-S4-01/i })).toBeInTheDocument();
    });
  });
});
