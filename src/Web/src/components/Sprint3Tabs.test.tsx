import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { ContractPricingTab } from './ContractPricingTab';
import { ContractPeriodsTab } from './ContractPeriodsTab';
import { ContractPaymentsTab } from './ContractPaymentsTab';
import { pricingService } from '../services/pricingService';
import { productionService } from '../services/productionService';
import { paymentService } from '../services/paymentService';
import type { PriceListDto } from '../types/pricing';
import type { BillingPeriodDto } from '../types/production';
import type { PaymentStatementDto } from '../types/payment';

vi.mock('../services/pricingService', () => ({
  pricingService: {
    getCatalog: vi.fn(),
    getByContract: vi.fn(),
    getById: vi.fn(),
    create: vi.fn(),
    update: vi.fn(),
    getVersions: vi.fn(),
    createNewVersion: vi.fn(),
    checkOverlap: vi.fn(),
    submit: vi.fn(),
    approve: vi.fn(),
  },
}));

vi.mock('../services/productionService', () => ({
  productionService: {
    getPeriodsByContract: vi.fn(),
    checkOverlap: vi.fn(),
    createPeriod: vi.fn(),
    closePeriod: vi.fn(),
    unlockPeriod: vi.fn(),
  },
}));

vi.mock('../services/paymentService', () => ({
  paymentService: {
    getByContract: vi.fn(),
    getById: vi.fn(),
    create: vi.fn(),
    reconcile: vi.fn(),
    submit: vi.fn(),
    cancel: vi.fn(),
    getWorkflowTimeline: vi.fn(),
  },
}));

const samplePriceListUsed: PriceListDto = {
  id: 'pl-1',
  code: 'BG-HD01',
  name: 'Bảng giá Cảng Q1',
  contractId: 'c-1',
  serviceCategory: 'PORT_HANDLING',
  validFrom: '2026-01-01',
  validTo: '2026-03-31',
  currency: 'VND',
  version: 1,
  status: 5,
  statusName: 'Effective',
  isUsed: true,
  createdAt: '2026-01-01T00:00:00Z',
  items: [
    {
      id: 'item-1',
      serviceCode: 'BX_CONT_20',
      serviceName: 'Bốc xếp container 20ft tại cảng',
      unit: 'Container',
      unitPrice: 850000,
      vatRate: 0.1,
    },
  ],
};

const sampleClosedPeriod: BillingPeriodDto = {
  id: 'per-1',
  contractId: 'c-1',
  periodCode: '2026-01',
  name: 'Kỳ tháng 01/2026',
  fromDate: '2026-01-01',
  toDate: '2026-01-31',
  status: 2,
  statusName: 'Closed',
  isLocked: true,
  closedAt: '2026-02-01T08:00:00Z',
  closedByName: 'Vũ Khai Thác',
  createdAt: '2026-01-01T00:00:00Z',
  unlockLogs: [],
};

const sampleCalculatedStatement: PaymentStatementDto = {
  id: 'pay-1',
  statementNumber: 'BTT-HD01-2026-01',
  contractId: 'c-1',
  customerId: 'cust-1',
  periodId: 'per-1',
  periodCode: '2026-01',
  periodName: 'Kỳ tháng 01/2026',
  totalAmount: 5000000,
  vatAmount: 500000,
  grandTotal: 5500000,
  status: 2,
  statusName: 'Calculated',
  createdAt: '2026-02-01T09:00:00Z',
  lines: [
    {
      id: 'line-1',
      serviceCode: 'CONT',
      serviceName: 'Nâng hạ / xử lý container',
      unit: 'container',
      unitPrice: 500000,
      quantity: 10,
      amount: 5000000,
      vatRate: 0.1,
      vatAmount: 500000,
      lineTotal: 5500000,
    },
  ],
};

describe('Sprint 03 Hoang UI Tabs', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.mocked(pricingService.getCatalog).mockResolvedValue({
      categories: [
        { id: 'c1', code: 'PORT_HANDLING', name: 'Bốc xếp & Khai thác cảng' },
      ],
      services: [
        {
          id: 's1',
          code: 'BX_CONT_20',
          name: 'Bốc xếp container 20ft tại cảng',
          serviceCategoryId: 'c1',
          serviceCategoryCode: 'PORT_HANDLING',
          serviceCategoryName: 'Bốc xếp & Khai thác cảng',
          unitOfMeasureId: 'u1',
          defaultUnit: 'Container',
          defaultUnitPrice: 850000,
          vatRate: 0.1,
        },
      ],
      units: [{ id: 'u1', code: 'CONTAINER', name: 'Container', symbol: 'cont' }],
    });
    vi.mocked(pricingService.checkOverlap).mockResolvedValue({
      hasOverlap: false,
      conflictingPriceLists: [],
    });
    vi.mocked(productionService.checkOverlap).mockResolvedValue({
      hasOverlap: false,
      conflictingPeriods: [],
    });
    vi.mocked(paymentService.getWorkflowTimeline).mockResolvedValue(null);
  });

  it('TASK-73: shows "hãy tạo phiên bản mới" when price list isUsed and loads version history', async () => {
    const user = userEvent.setup();
    vi.mocked(pricingService.getByContract).mockResolvedValue({
      items: [samplePriceListUsed],
      pageIndex: 1,
      pageSize: 50,
      totalCount: 1,
      totalPages: 1,
    });
    vi.mocked(pricingService.getVersions).mockResolvedValue([
      { ...samplePriceListUsed, id: 'pl-2', code: 'BG-HD01-v2', version: 2, statusName: 'Draft', isUsed: false },
      samplePriceListUsed,
    ]);

    render(
      <ContractPricingTab
        contractId="c-1"
        contractCode="HD-2026-001"
        contractStatus="Approved"
      />,
    );

    await waitFor(() => {
      expect(screen.getByText(/hãy tạo phiên bản mới/i)).toBeInTheDocument();
    });
    expect(screen.queryByRole('button', { name: /^Sửa$/i })).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: /lịch sử phiên bản/i }));
    await waitFor(() => {
      expect(screen.getByText('BG-HD01-v2')).toBeInTheDocument();
      expect(screen.getByText('v2')).toBeInTheDocument();
    });
  });

  it('TASK-83: renders closed period and requires reason to unlock', async () => {
    const user = userEvent.setup();
    vi.mocked(productionService.getPeriodsByContract).mockResolvedValue([sampleClosedPeriod]);
    vi.mocked(productionService.unlockPeriod).mockResolvedValue({
      ...sampleClosedPeriod,
      status: 1,
      statusName: 'Open',
      isLocked: false,
      unlockLogs: [
        {
          id: 'log-1',
          unlockedByUserId: 'u-1',
          unlockedByName: 'Trưởng phòng',
          unlockedAt: '2026-02-02T08:00:00Z',
          reason: 'Bổ sung chứng từ sản lượng',
        },
      ],
    });

    render(
      <ContractPeriodsTab
        contractId="c-1"
        contractCode="HD-2026-001"
        contractStatus="Approved"
        contractEffectiveFrom="2026-01-01"
        contractEffectiveTo="2026-12-31"
      />,
    );

    await waitFor(() => {
      expect(screen.getByText(/Đã chốt \(Closed\)/i)).toBeInTheDocument();
    });

    await user.click(screen.getByRole('button', { name: /mở khóa/i }));
    const confirmUnlockBtn = screen.getByRole('button', { name: /xác nhận mở khóa/i });
    expect(confirmUnlockBtn).toBeDisabled();

    await user.type(
      screen.getByPlaceholderText(/nhập lý do mở khóa kỳ đã chốt/i),
      'Bổ sung chứng từ sản lượng',
    );
    expect(confirmUnlockBtn).toBeEnabled();

    await user.click(confirmUnlockBtn);
    await waitFor(() => {
      expect(productionService.unlockPeriod).toHaveBeenCalledWith(
        'per-1',
        'Bổ sung chứng từ sản lượng',
      );
    });
  });

  it('TASK-92 & TASK-93: disables Submit until Reconciled, enables Cancel before Submit, and locks actions after Submitted', async () => {
    const user = userEvent.setup();
    vi.mocked(productionService.getPeriodsByContract).mockResolvedValue([sampleClosedPeriod]);
    vi.mocked(paymentService.getByContract).mockResolvedValue([sampleCalculatedStatement]);
    vi.mocked(paymentService.reconcile).mockResolvedValue({
      ...sampleCalculatedStatement,
      status: 3,
      statusName: 'Reconciled',
      reconciledByName: 'Vũ Khai Thác',
      reconciledAt: '2026-02-02T10:00:00Z',
      customerConfirmationNote: 'KH đã ký biên bản đối soát',
    });

    const { rerender } = render(
      <ContractPaymentsTab contractId="c-1" contractCode="HD-2026-001" />,
    );

    await waitFor(() => {
      expect(screen.getByText('BTT-HD01-2026-01')).toBeInTheDocument();
    });

    // Submit disabled while Calculated, Cancel enabled
    expect(screen.getByRole('button', { name: /gửi duyệt/i })).toBeDisabled();
    expect(screen.getByRole('button', { name: /hủy bảng thanh toán/i })).toBeEnabled();

    await user.click(screen.getByRole('button', { name: /đối soát với khách hàng/i }));
    await user.type(
      screen.getByPlaceholderText(/nhập biên bản/i),
      'KH đã ký biên bản đối soát',
    );
    await user.click(screen.getByRole('button', { name: /xác nhận đối soát/i }));

    await waitFor(() => {
      expect(paymentService.reconcile).toHaveBeenCalledWith('pay-1', 'KH đã ký biên bản đối soát');
      expect(screen.getByRole('button', { name: /gửi duyệt/i })).toBeEnabled();
    });

    // Verify locked after Submitted
    vi.mocked(paymentService.getByContract).mockResolvedValue([
      {
        ...sampleCalculatedStatement,
        status: 4,
        statusName: 'Submitted',
        workflowInstanceId: 'wf-1',
      },
    ]);
    rerender(<ContractPaymentsTab contractId="c-2" contractCode="HD-2026-002" />);

    await waitFor(() => {
      expect(screen.getByRole('button', { name: /hủy bảng thanh toán/i })).toBeDisabled();
    });
  });
});
