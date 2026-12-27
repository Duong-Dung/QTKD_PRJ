import { useCallback, useEffect, useMemo, useRef, useState, type FormEvent } from 'react';
import { AlertTriangle, FileSpreadsheet, Lock, Pencil, Plus, Trash2, Upload } from 'lucide-react';
import { ApiError } from '../services/api';
import { productionService } from '../services/productionService';
import { pricingService } from '../services/pricingService';
import type { ServiceCatalogItemDto } from '../types/pricing';
import type { BillingPeriodDto, ProductionRecordDto, ProductionTotalDto } from '../types/production';

interface ProductionRecordsTabProps {
  contractId: string;
  contractCode: string;
  contractStatus: string;
  initialFrom?: string;
  initialTo?: string;
}

function currentMonthRange() {
  const today = new Date();
  const to = new Date(today.getTime() - today.getTimezoneOffset() * 60_000).toISOString().slice(0, 10);
  return { from: `${to.slice(0, 8)}01`, to };
}

function readableImportErrors(error: ApiError): string[] {
  return Object.entries(error.errors ?? {}).flatMap(([key, messages]) =>
    messages.map((message) => {
      const line = key.match(/line_(\d+)/i)?.[1];
      return line && !message.toLocaleLowerCase('vi').includes(`dòng ${line}`)
        ? `Dòng ${line}: ${message}`
        : message;
    }),
  );
}

export function ProductionRecordsTab({
  contractId,
  contractCode,
  contractStatus,
  initialFrom,
  initialTo,
}: ProductionRecordsTabProps) {
  const initialRange = useMemo(currentMonthRange, []);
  const [from, setFrom] = useState(initialFrom || initialRange.from);
  const [to, setTo] = useState(initialTo || initialRange.to);

  useEffect(() => {
    if (initialFrom) setFrom(initialFrom);
    if (initialTo) setTo(initialTo);
    if (initialFrom) setOccurredOn(initialFrom);
  }, [initialFrom, initialTo]);
  const [records, setRecords] = useState<ProductionRecordDto[]>([]);
  const [totals, setTotals] = useState<ProductionTotalDto[]>([]);
  const [periods, setPeriods] = useState<BillingPeriodDto[]>([]);
  const [periodsLoaded, setPeriodsLoaded] = useState(false);
  const [services, setServices] = useState<ServiceCatalogItemDto[]>([]);
  const [loading, setLoading] = useState(true);
  const [hasContractPriceListServices, setHasContractPriceListServices] = useState(true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [editingId, setEditingId] = useState<string | null>(null);
  const [occurredOn, setOccurredOn] = useState(initialRange.to);
  const [serviceId, setServiceId] = useState('');
  const [quantity, setQuantity] = useState('');
  const [note, setNote] = useState('');
  const [csvErrors, setCsvErrors] = useState<string[]>([]);
  const [csvNotice, setCsvNotice] = useState('');
  const [importing, setImporting] = useState(false);
  const csvInput = useRef<HTMLInputElement | null>(null);
  const isActiveContract = contractStatus === 'Active';
  const selectedService = services.find((item) => item.id === serviceId) ?? null;

  const loadData = useCallback(async () => {
    setLoading(true);
    setPeriodsLoaded(false);
    setError(null);
    try {
      const [nextRecords, nextTotals, nextPeriods] = await Promise.all([
        productionService.getRecords(contractId, from, to),
        productionService.getTotals(contractId, from, to),
        productionService.getPeriodsByContract(contractId),
      ]);
      setRecords(nextRecords);
      setTotals(nextTotals);
      setPeriods(nextPeriods);
      setPeriodsLoaded(true);
    } catch (loadError) {
      setError(loadError instanceof Error ? loadError.message : 'Không thể tải sản lượng.');
    } finally {
      setLoading(false);
    }
  }, [contractId, from, to]);

  useEffect(() => {
    let active = true;
    Promise.all([
      pricingService.getCatalog(),
      pricingService.getByContract(contractId),
    ])
      .then(([catalog, priceListsPaged]) => {
        if (!active) return;
        const catalogById = new Map(catalog.services.map((s) => [s.id, s]));
        const allowedMap = new Map<string, ServiceCatalogItemDto>();

        for (const pl of priceListsPaged.items ?? []) {
          for (const item of pl.items ?? []) {
            if (!item.serviceCatalogItemId) continue;
            if (allowedMap.has(item.serviceCatalogItemId)) continue;
            const catItem = catalogById.get(item.serviceCatalogItemId);
            if (catItem) {
              allowedMap.set(item.serviceCatalogItemId, {
                ...catItem,
                unitOfMeasureId: item.unitOfMeasureId || catItem.unitOfMeasureId,
                defaultUnit: item.unit || catItem.defaultUnit,
              });
            } else {
              allowedMap.set(item.serviceCatalogItemId, {
                id: item.serviceCatalogItemId,
                code: item.serviceCode,
                name: item.serviceName,
                serviceCategoryId: pl.serviceCategoryId || '',
                serviceCategoryCode: pl.serviceCategory || '',
                serviceCategoryName: pl.serviceCategory || '',
                unitOfMeasureId: item.unitOfMeasureId || '',
                defaultUnit: item.unit || '',
                defaultUnitPrice: item.unitPrice,
                vatRate: item.vatRate,
              });
            }
          }
        }

        const filteredServices = Array.from(allowedMap.values());
        setHasContractPriceListServices(filteredServices.length > 0);
        setServices(filteredServices);
        setServiceId((current) =>
          filteredServices.some((s) => s.id === current)
            ? current
            : (filteredServices[0]?.id ?? ''),
        );
      })
      .catch((catalogError: unknown) => {
        if (active) setError(catalogError instanceof Error ? catalogError.message : 'Không thể tải danh mục dịch vụ.');
      });
    return () => { active = false; };
  }, [contractId]);

  useEffect(() => {
    void loadData();
  }, [loadData]);

  const closedPeriodFor = (date: string) =>
    periods.find((period) =>
      (period.statusName === 'Closed' || period.isLocked) &&
      period.fromDate <= date && date <= period.toDate,
    );

  const resetForm = () => {
    setEditingId(null);
    setOccurredOn(to);
    setServiceId(services[0]?.id ?? '');
    setQuantity('');
    setNote('');
  };

  const beginEdit = (record: ProductionRecordDto) => {
    setEditingId(record.id);
    setOccurredOn(record.occurredOn);
    setServiceId(record.serviceCatalogItemId);
    setQuantity(String(record.quantity));
    setNote(record.note);
    setError(null);
  };

  const save = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    const service = services.find((item) => item.id === serviceId);
    if (!service) {
      setError('Vui lòng chọn dịch vụ hợp lệ.');
      return;
    }
    if (!periodsLoaded) {
      setError('Chưa xác định được trạng thái các kỳ. Tạm khóa thao tác ghi để tránh sửa dữ liệu đã chốt.');
      return;
    }
    if (closedPeriodFor(occurredOn)) {
      setError('Ngày phát sinh thuộc kỳ đã chốt; không thể thêm hoặc sửa sản lượng.');
      return;
    }
    setBusy(true);
    setError(null);
    try {
      await productionService.saveRecord({
        contractId,
        serviceCatalogItemId: service.id,
        unitOfMeasureId: service.unitOfMeasureId,
        occurredOn,
        quantity: Number(quantity),
        note,
      }, editingId ?? undefined);
      resetForm();
      await loadData();
    } catch (saveError) {
      setError(saveError instanceof Error ? saveError.message : 'Không thể lưu sản lượng.');
    } finally {
      setBusy(false);
    }
  };

  const remove = async (record: ProductionRecordDto) => {
    if (closedPeriodFor(record.occurredOn)) return;
    setBusy(true);
    setError(null);
    try {
      await productionService.deleteRecord(record.id);
      await loadData();
    } catch (removeError) {
      setError(removeError instanceof Error ? removeError.message : 'Không thể xóa sản lượng.');
    } finally {
      setBusy(false);
    }
  };

  const importCsv = async (file?: File) => {
    if (!file) return;
    setImporting(true);
    setCsvErrors([]);
    setCsvNotice('');
    try {
      const result = await productionService.importCsv(file);
      setCsvNotice(`Đã nhập ${result.importedCount}/${result.totalRows} dòng sản lượng.`);
      await loadData();
    } catch (importError) {
      if (importError instanceof ApiError) {
        setCsvErrors(readableImportErrors(importError));
        if (!importError.errors) setCsvErrors([importError.message]);
      } else {
        setCsvErrors([importError instanceof Error ? importError.message : 'Không thể nhập file CSV.']);
      }
    } finally {
      setImporting(false);
    }
  };

  const downloadTemplate = async () => {
    setCsvErrors([]);
    try {
      const blob = await productionService.downloadCsvTemplate();
      const url = URL.createObjectURL(blob);
      const link = document.createElement('a');
      link.href = url;
      link.download = 'production-import-template.csv';
      link.click();
      URL.revokeObjectURL(url);
    } catch (downloadError) {
      setCsvErrors([downloadError instanceof Error ? downloadError.message : 'Không thể tải CSV mẫu.']);
    }
  };

  const formatQuantity = (value: number) => new Intl.NumberFormat('vi-VN', { maximumFractionDigits: 4 }).format(value);

  return (
    <section className="space-y-5">
      <header className="flex flex-col gap-3 sm:flex-row sm:items-end sm:justify-between">
        <div>
          <h3 className="text-sm font-bold text-slate-900">Nhập sản lượng Khai thác — {contractCode}</h3>
          <p className="mt-1 text-xs text-slate-500">Ghi nhận sản lượng theo ngày và dịch vụ; dữ liệu thuộc kỳ đã chốt chỉ xem.</p>
        </div>
        <div className="grid grid-cols-2 gap-2">
          <label className="text-[11px] font-semibold text-slate-600">Từ ngày<input aria-label="Lọc từ ngày" type="date" value={from} onChange={(event) => setFrom(event.target.value)} className="mt-1 block h-9 rounded-lg border border-slate-300 px-2 text-xs" /></label>
          <label className="text-[11px] font-semibold text-slate-600">Đến ngày<input aria-label="Lọc đến ngày" type="date" value={to} onChange={(event) => setTo(event.target.value)} className="mt-1 block h-9 rounded-lg border border-slate-300 px-2 text-xs" /></label>
        </div>
      </header>

      {error && <div role="alert" className="rounded-lg border border-rose-200 bg-rose-50 p-3 text-xs text-rose-800">{error}</div>}
      {contractStatus !== 'Active' && <div className="flex gap-2 rounded-lg border border-amber-200 bg-amber-50 p-3 text-xs text-amber-900"><AlertTriangle className="h-4 w-4 shrink-0" />Chỉ hợp đồng đang hiệu lực mới được ghi nhận sản lượng.</div>}
      {!hasContractPriceListServices && <div className="flex gap-2 rounded-lg border border-amber-200 bg-amber-50 p-3 text-xs text-amber-900"><AlertTriangle className="h-4 w-4 shrink-0" />Hợp đồng chưa có dịch vụ nào được đăng ký trong bảng giá.</div>}

      <form onSubmit={(event) => void save(event)} className="grid gap-3 rounded-xl border border-slate-200 bg-white p-4 sm:grid-cols-[1fr_1.5fr_1fr_2fr_auto] sm:items-end">
        <label className="text-[11px] font-semibold text-slate-600">Ngày phát sinh<input required type="date" value={occurredOn} onChange={(event) => setOccurredOn(event.target.value)} className="mt-1 h-9 w-full rounded-lg border border-slate-300 px-2 text-xs" /></label>
        <label className="text-[11px] font-semibold text-slate-600">Dịch vụ<select required value={serviceId} onChange={(event) => setServiceId(event.target.value)} className="mt-1 h-9 w-full rounded-lg border border-slate-300 px-2 text-xs"><option value="">Chọn dịch vụ</option>{services.map((service) => <option key={service.id} value={service.id}>{service.code} — {service.name}</option>)}</select></label>
        <label className="text-[11px] font-semibold text-slate-600">
          Sản lượng
          <div className="relative mt-1">
            <input
              required
              type="number"
              min="0"
              step="0.0001"
              value={quantity}
              onChange={(event) => setQuantity(event.target.value)}
              className={`h-9 w-full rounded-lg border border-slate-300 px-2 text-xs tabular-nums ${selectedService?.defaultUnit ? 'pr-20' : ''}`}
            />
            {selectedService?.defaultUnit && (
              <span className="pointer-events-none absolute right-2.5 top-1/2 -translate-y-1/2 text-[11px] font-medium text-slate-500">
                {selectedService.defaultUnit}
              </span>
            )}
          </div>
        </label>
        <label className="text-[11px] font-semibold text-slate-600">Ghi chú<input maxLength={1000} value={note} onChange={(event) => setNote(event.target.value)} className="mt-1 h-9 w-full rounded-lg border border-slate-300 px-2 text-xs" /></label>
        <div className="flex gap-2">
          <button type="submit" disabled={!isActiveContract || !periodsLoaded || busy || !serviceId || !!closedPeriodFor(occurredOn)} className="inline-flex h-9 items-center gap-1 rounded-lg bg-blue-700 px-3 text-xs font-semibold text-white disabled:cursor-not-allowed disabled:opacity-40">{editingId ? <Pencil className="h-3.5 w-3.5" /> : <Plus className="h-3.5 w-3.5" />}{editingId ? 'Cập nhật' : 'Thêm'}</button>
          {editingId && <button type="button" onClick={resetForm} className="h-9 rounded-lg border px-3 text-xs">Hủy</button>}
        </div>
      </form>

      {closedPeriodFor(occurredOn) && <p className="text-xs text-amber-800">Ngày đã chốt: {closedPeriodFor(occurredOn)?.name}. Không thể thêm/sửa dòng.</p>}

      <div className="flex flex-col gap-3 rounded-xl border border-slate-200 bg-slate-50 p-4 sm:flex-row sm:items-center sm:justify-between">
        <div className="flex items-start gap-2">
          <FileSpreadsheet className="mt-0.5 h-4 w-4 text-blue-800" />
          <div><p className="text-xs font-bold text-slate-900">Nhập nhiều dòng từ CSV</p><p className="mt-1 text-[11px] text-slate-500">Mẫu gồm ContractCode, ServiceCode, OccurredOn, Quantity, UnitCode và Note.</p></div>
        </div>
        <div className="flex gap-2">
          <button type="button" onClick={() => void downloadTemplate()} className="h-8 rounded-lg border border-slate-300 bg-white px-3 text-xs font-semibold">Tải mẫu</button>
          <input ref={csvInput} type="file" accept=".csv,text/csv" className="hidden" onChange={(event) => { const file = event.target.files?.[0]; event.target.value = ''; void importCsv(file); }} />
          <button type="button" disabled={importing || !periodsLoaded} onClick={() => csvInput.current?.click()} className="inline-flex h-8 items-center gap-1 rounded-lg bg-teal-700 px-3 text-xs font-semibold text-white disabled:opacity-50"><Upload className="h-3.5 w-3.5" />{importing ? 'Đang nhập…' : 'Chọn CSV'}</button>
        </div>
        {csvNotice && <p role="status" className="text-xs text-emerald-700">{csvNotice}</p>}
        {csvErrors.length > 0 && <ul role="alert" className="max-h-32 basis-full list-disc space-y-1 overflow-y-auto pl-5 text-xs text-rose-700">{csvErrors.map((message, index) => <li key={`${index}-${message}`}>{message}</li>)}</ul>}
      </div>

      <div className="rounded-xl border border-slate-200 bg-white p-4">
        <h4 className="mb-3 text-xs font-bold text-slate-900">Tổng sản lượng theo dịch vụ</h4>
        {totals.length ? <div className="flex flex-wrap gap-2">{totals.map((total) => <span key={`${total.serviceCatalogItemId}-${total.unitOfMeasureId}`} className="rounded-lg bg-blue-50 px-3 py-2 text-xs text-blue-900">{total.serviceCode}: <strong>{formatQuantity(total.quantity)} {total.unit}</strong></span>)}</div> : <p className="text-xs text-slate-500">Chưa có sản lượng trong khoảng ngày này.</p>}
      </div>

      <div className="overflow-x-auto rounded-xl border border-slate-200 bg-white">
        <table className="w-full min-w-[720px] text-left text-xs">
          <thead className="bg-slate-50 text-slate-600"><tr><th className="px-3 py-2">Ngày</th><th className="px-3 py-2">Dịch vụ</th><th className="px-3 py-2">Sản lượng</th><th className="px-3 py-2">Ghi chú</th><th className="px-3 py-2">Trạng thái kỳ</th><th className="px-3 py-2">Thao tác</th></tr></thead>
          <tbody className="divide-y divide-slate-100">
            {loading ? <tr><td colSpan={6} className="px-3 py-8 text-center text-slate-500">Đang tải sản lượng…</td></tr> : records.length === 0 ? <tr><td colSpan={6} className="px-3 py-8 text-center text-slate-500">Không có sản lượng trong khoảng ngày này.</td></tr> : records.map((record) => {
              const closedPeriod = closedPeriodFor(record.occurredOn);
              return <tr key={record.id}>
                <td className="px-3 py-2">{record.occurredOn}</td><td className="px-3 py-2"><strong>{record.serviceCode}</strong></td><td className="px-3 py-2 font-semibold tabular-nums">{formatQuantity(record.quantity)} <span className="font-normal text-slate-500">{record.unit}</span></td><td className="px-3 py-2">{record.note || '—'}</td>
                <td className="px-3 py-2">{closedPeriod ? <span className="inline-flex items-center gap-1 rounded-full bg-amber-50 px-2 py-1 text-amber-800"><Lock className="h-3 w-3" />Đã chốt</span> : <span className="text-emerald-700">Đang mở</span>}</td>
                <td className="px-3 py-2"><div className="flex gap-1"><button type="button" disabled={!periodsLoaded || !!closedPeriod || busy} onClick={() => beginEdit(record)} aria-label={`Sửa sản lượng ${record.serviceCode} ngày ${record.occurredOn}`} className="rounded p-1 text-blue-700 disabled:cursor-not-allowed disabled:opacity-30"><Pencil className="h-3.5 w-3.5" /></button><button type="button" disabled={!periodsLoaded || !!closedPeriod || busy} onClick={() => void remove(record)} aria-label={`Xóa sản lượng ${record.serviceCode} ngày ${record.occurredOn}`} className="rounded p-1 text-rose-700 disabled:cursor-not-allowed disabled:opacity-30"><Trash2 className="h-3.5 w-3.5" /></button></div></td>
              </tr>;
            })}
          </tbody>
        </table>
      </div>
    </section>
  );
}
