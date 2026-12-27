import { useEffect, useState } from "react";
import { useLocation, useNavigate } from "react-router-dom";
import { Search, Loader2, RefreshCw, AlertCircle, CheckCircle2, Ban, RotateCcw, Calendar } from "lucide-react";
import { ApiError, getWorkflowInbox } from "../services/api";
import type {
  WorkflowEntityType,
  WorkflowInboxItemDto,
  WorkflowInboxResponse,
} from "../types/workflow";

const entityTypeOptions: { value: WorkflowEntityType | ""; label: string }[] = [
  { value: "", label: "Tất cả loại hồ sơ" },
  { value: "Contract", label: "Hợp đồng" },
  { value: "Addendum", label: "Phụ lục hợp đồng" },
  { value: "PriceList", label: "Biểu giá" },
  { value: "PaymentStatement", label: "Bảng thanh toán" },
];

const pageSize = 6;

function messageOf(error: unknown) {
  if (!(error instanceof ApiError)) {
    return "Không thể tải hồ sơ cần xử lý. Vui lòng thử lại.";
  }
  if (error.status === 403) {
    return "Tài khoản hiện không có quyền truy cập hộp thư xử lý. Hãy kiểm tra trạng thái tài khoản.";
  }
  if (error.status === 401) {
    return "Phiên đăng nhập đã hết hạn. Vui lòng đăng nhập lại.";
  }
  return error.message;
}

function entityLabel(type: WorkflowEntityType) {
  return entityTypeOptions.find((option) => option.value === type)?.label ?? type;
}

function formatDate(value: string) {
  return new Intl.DateTimeFormat("vi-VN", {
    dateStyle: "medium",
    timeStyle: "short",
    timeZone: "Asia/Ho_Chi_Minh",
  }).format(new Date(value));
}

export default function WorkflowInboxPage() {
  const navigate = useNavigate();
  const location = useLocation();
  const [entityType, setEntityType] = useState<WorkflowEntityType | "">("");
  const [searchKeyword, setSearchKeyword] = useState("");
  const [view, setView] = useState<"Pending" | "History">("Pending");
  const [pageIndex, setPageIndex] = useState(1);
  const [reloadIndex, setReloadIndex] = useState(0);
  const [result, setResult] = useState<WorkflowInboxResponse | null>(null);
  const [counts, setCounts] = useState<{ Pending: number | null; History: number | null }>({
    Pending: null,
    History: null,
  });
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");

  useEffect(() => {
    const state = location.state as { notice?: string } | null;
    if (state?.notice) {
      setNotice(state.notice);
      navigate(location.pathname, { replace: true, state: null });
    }
  }, [location.pathname, location.state, navigate]);

  useEffect(() => {
    let active = true;
    setLoading(true);
    getWorkflowInbox({
      pageIndex,
      pageSize,
      view,
      ...(entityType ? { entityType } : {}),
    })
      .then((response) => {
        if (!active) return;
        setResult(response);
        setCounts((prev) => ({ ...prev, [view]: response.totalCount }));
        setError("");
      })
      .catch((requestError: unknown) => {
        if (!active) return;
        setError(messageOf(requestError));
        setResult(null);
      })
      .finally(() => {
        if (active) setLoading(false);
      });
    return () => {
      active = false;
    };
  }, [entityType, pageIndex, reloadIndex, view]);

  useEffect(() => {
    let active = true;
    const otherView: "Pending" | "History" = view === "Pending" ? "History" : "Pending";
    getWorkflowInbox({
      pageIndex: 1,
      pageSize: 1,
      view: otherView,
      ...(entityType ? { entityType } : {}),
    })
      .then((res) => {
        if (!active) return;
        setCounts((prev) => ({ ...prev, [otherView]: res.totalCount }));
      })
      .catch(() => {
        // Ignore silent badge count fetch failure
      });
    return () => {
      active = false;
    };
  }, [entityType, reloadIndex, view]);

  function openItem(item: WorkflowInboxItemDto) {
    const params = new URLSearchParams({
      workflowInstanceId: item.workflowInstanceId,
      stepInstanceId: item.stepInstanceId,
    });
    if (item.contractId) params.set("contractId", item.contractId);
    navigate(`/approvals/${item.entityType}/${item.entityId}?${params.toString()}`, {
      state: { inboxItem: item },
    });
  }

  const items = result?.items ?? [];
  const normalizedKeyword = searchKeyword.trim().toLowerCase();
  const visibleItems = normalizedKeyword
    ? items.filter((item) =>
        [
          item.entityCode,
          item.customerName,
          item.stepName,
          item.submittedByFullName,
          entityLabel(item.entityType),
        ]
          .filter(Boolean)
          .some((field) => String(field).toLowerCase().includes(normalizedKeyword)),
      )
    : items;
  const viewLabel = view === "Pending" ? "Chờ tôi phê duyệt" : "Lịch sử đã xét duyệt";

  return (
    <div className="space-y-6 animate-fadeIn">

      {notice && (
        <div className="flex items-center justify-between rounded-lg border border-green-200 bg-green-50 p-3 text-sm text-green-800">
          <span>{notice}</span>
          <button type="button" onClick={() => setNotice("")} aria-label="Đóng thông báo">
            ×
          </button>
        </div>
      )}
      {error && (
        <div role="alert" className="rounded-lg border border-red-200 bg-red-50 p-4 text-sm text-red-700">
          {error}
          <button type="button" onClick={() => setReloadIndex((current) => current + 1)} className="ml-3 font-semibold underline">
            Thử tải lại
          </button>
        </div>
      )}

      <div className="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-slate-200 bg-white p-2 shadow-sm">
        <div className="flex items-center gap-1.5" role="tablist" aria-label="Danh sách hồ sơ phê duyệt">
          {([
            ["Pending", "Chờ phê duyệt"],
            ["History", "Lịch sử đã xét duyệt"],
          ] as const).map(([key, label]) => {
            const isActive = view === key;
            const count = counts[key];
            return (
              <button
                key={key}
                type="button"
                role="tab"
                aria-selected={isActive}
                onClick={() => { setView(key); setPageIndex(1); }}
                className={`inline-flex items-center gap-2 rounded-lg px-4 py-2 text-xs font-semibold transition-colors ${
                  isActive
                    ? "bg-blue-600 text-white shadow-sm"
                    : "text-slate-600 hover:bg-slate-100 hover:text-slate-900"
                }`}
              >
                <span>{label}</span>
                {count !== null && (
                  <span
                    className={`rounded-full px-1.5 py-0.5 text-[10px] font-bold tabular-nums ${
                      isActive
                        ? "bg-white/20 text-white"
                        : key === "Pending" && count > 0
                          ? "bg-amber-100 text-amber-800"
                          : "bg-slate-100 text-slate-600"
                    }`}
                  >
                    {count}
                  </span>
                )}
              </button>
            );
          })}
        </div>
        <button
          type="button"
          disabled={loading}
          onClick={() => setReloadIndex((current) => current + 1)}
          className="inline-flex items-center gap-1.5 rounded-lg border border-slate-200 bg-white px-3.5 py-2 text-xs font-semibold text-slate-700 hover:bg-slate-50 disabled:opacity-50"
        >
          <RefreshCw className={`h-3.5 w-3.5 ${loading ? "animate-spin" : ""}`} />
          <span>Làm mới</span>
        </button>
      </div>

      <section className="rounded-xl border border-slate-200 bg-white p-4 shadow-sm">
        <div className="flex flex-col gap-3 md:flex-row md:items-end">
          <div className="flex-1">
            <label className="mb-1.5 block text-xs font-semibold text-slate-700">
              Tìm kiếm hồ sơ
            </label>
            <div className="relative">
              <Search className="pointer-events-none absolute left-3 top-1/2 h-4 w-4 -translate-y-1/2 text-slate-400" />
              <input
                type="search"
                value={searchKeyword}
                onChange={(event) => setSearchKeyword(event.target.value)}
                placeholder="Tìm theo mã hồ sơ, khách hàng, người gửi..."
                className="w-full rounded-lg border border-slate-200 bg-white py-2 pl-9 pr-3 text-xs text-slate-900 placeholder:text-slate-400 focus:border-blue-500 focus:outline-none focus:ring-2 focus:ring-blue-500/20"
              />
            </div>
          </div>

          <div className="flex flex-wrap items-center gap-2">
            <select
              aria-label="Loại hồ sơ"
              value={entityType}
              onChange={(event) => {
                setEntityType(event.target.value as WorkflowEntityType | "");
                setPageIndex(1);
              }}
              className="h-9 rounded-lg border border-slate-200 bg-white px-3 text-xs font-medium text-slate-700 focus:border-blue-500 focus:outline-none"
            >
              {entityTypeOptions.map((option) => (
                <option key={option.value || "all"} value={option.value}>
                  {option.label}
                </option>
              ))}
            </select>
            <span className="text-xs text-slate-500 tabular-nums whitespace-nowrap">
              {result ? `${normalizedKeyword ? visibleItems.length : result.totalCount} hồ sơ` : " "}
            </span>
          </div>
        </div>
      </section>

      <section className="overflow-hidden rounded-xl border border-slate-200 bg-white shadow-sm">
        <div className="overflow-x-auto">
          <table className="w-full min-w-[780px] border-collapse text-left text-xs">
            <thead className="border-b border-slate-200 bg-slate-50 text-[11px] font-bold uppercase tracking-wider text-slate-500">
              <tr>
                <th className="px-5 py-3">Hồ sơ</th>
                <th className="px-4 py-3">Khách hàng</th>
                <th className="px-4 py-3">{view === "Pending" ? "Bước hiện tại" : "Bước đã xử lý"}</th>
                <th className="px-4 py-3">Người gửi</th>
                <th className="px-5 py-3">{view === "Pending" ? "Ngày gửi" : "Ngày xử lý"}</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-100">
              {loading ? (
                <tr>
                  <td colSpan={5} className="px-5 py-12 text-center text-xs text-slate-500">
                    <div className="inline-flex items-center gap-2">
                      <Loader2 className="h-4 w-4 animate-spin text-blue-600" />
                      <span>Đang tải hồ sơ...</span>
                    </div>
                  </td>
                </tr>
              ) : error ? (
                <tr>
                  <td colSpan={5} className="px-5 py-12 text-center text-xs text-slate-500">
                    Không thể hiển thị danh sách khi chưa tải được dữ liệu.
                  </td>
                </tr>
              ) : visibleItems.length > 0 ? (
                visibleItems.map((item) => (
                  <tr
                    key={item.stepInstanceId}
                    tabIndex={0}
                    role="link"
                    onClick={() => openItem(item)}
                    onKeyDown={(event) => {
                      if (event.key === "Enter" || event.key === " ") {
                        event.preventDefault();
                        openItem(item);
                      }
                    }}
                    className="cursor-pointer transition-colors hover:bg-blue-50/40 focus:bg-blue-50/60 focus:outline-none"
                    aria-label={`Mở ${item.entityCode ?? entityLabel(item.entityType)}`}
                  >
                    <td className="px-5 py-3.5">
                      <p className="font-bold text-blue-700">
                        {item.entityCode ?? `${entityLabel(item.entityType)} · ${item.entityId.slice(0, 8)}`}
                      </p>
                      <p className="mt-0.5 text-[11px] text-slate-500">{entityLabel(item.entityType)}</p>
                      {!item.documentSummaryAvailable && (
                        <p className="mt-1 text-[11px] text-amber-700">Chưa có thông tin tóm tắt hồ sơ</p>
                      )}
                    </td>
                    <td className="px-4 py-3.5 text-slate-700">{item.customerName ?? "—"}</td>
                    <td className="px-4 py-3.5">
                      <p className="font-medium text-slate-800">{item.stepName}</p>
                      <span
                        className={
                          view === "Pending"
                            ? "mt-1 inline-flex items-center gap-1 rounded-full border border-amber-200 bg-amber-50 px-2.5 py-0.5 text-[11px] font-semibold text-amber-800"
                            : item.status === "Approved"
                              ? "mt-1 inline-flex items-center gap-1 rounded-full border border-emerald-200 bg-emerald-50 px-2.5 py-0.5 text-[11px] font-semibold text-emerald-700"
                              : item.status === "Rejected"
                                ? "mt-1 inline-flex items-center gap-1 rounded-full border border-rose-200 bg-rose-50 px-2.5 py-0.5 text-[11px] font-semibold text-rose-700"
                                : "mt-1 inline-flex items-center gap-1 rounded-full border border-amber-200 bg-amber-50 px-2.5 py-0.5 text-[11px] font-semibold text-amber-800"
                        }
                      >
                        {view === "Pending" ? (
                          <AlertCircle className="h-3 w-3" />
                        ) : item.status === "Approved" ? (
                          <CheckCircle2 className="h-3 w-3" />
                        ) : item.status === "Rejected" ? (
                          <Ban className="h-3 w-3" />
                        ) : (
                          <RotateCcw className="h-3 w-3" />
                        )}
                        {view === "Pending"
                          ? "Chờ xử lý"
                          : item.status === "Approved"
                            ? "Đã duyệt"
                            : item.status === "Rejected"
                              ? "Đã từ chối"
                              : "Yêu cầu chỉnh sửa"}
                      </span>
                    </td>
                    <td className="px-4 py-3.5 text-slate-700">
                      {item.submittedByFullName ?? item.submittedByUsername ?? "Không rõ"}
                    </td>
                    <td className="px-5 py-3.5 whitespace-nowrap text-slate-600 tabular-nums">
                      {formatDate(view === "History" ? item.actedAt ?? item.submittedAt : item.submittedAt)}
                    </td>
                  </tr>
                ))
              ) : (
                <tr>
                  <td colSpan={5} className="px-5 py-12 text-center">
                    <Calendar className="mx-auto mb-2 h-8 w-8 text-slate-300" />
                    <p className="text-xs font-semibold text-slate-700">
                      {view === "Pending"
                        ? "Không có hồ sơ đang chờ bạn phê duyệt."
                        : "Chưa có hồ sơ nào trong lịch sử xét duyệt."}
                    </p>
                    <p className="mt-1 text-[11px] text-slate-500">
                      {entityType
                        ? view === "Pending"
                          ? "Không có " + entityLabel(entityType).toLocaleLowerCase("vi") + " đang đến lượt bạn."
                          : "Chưa có " + entityLabel(entityType).toLocaleLowerCase("vi") + " trong lịch sử của bạn."
                        : view === "Pending"
                          ? "Hồ sơ sẽ xuất hiện khi đến lượt tài khoản này phê duyệt."
                          : "Các quyết định bạn đã thực hiện sẽ xuất hiện tại đây."}
                    </p>
                  </td>
                </tr>
              )}
            </tbody>
          </table>
        </div>
        {result && result.totalPages > 1 && (
          <div className="flex items-center justify-between border-t border-slate-100 px-5 py-3 text-xs">
            <span className="text-slate-500 tabular-nums">
              Trang {result.pageIndex} / {result.totalPages} · {result.totalCount} hồ sơ
            </span>
            <div className="flex gap-2">
              <button
                type="button"
                disabled={!result.hasPreviousPage}
                onClick={() => setPageIndex((current) => current - 1)}
                className="rounded-lg border border-slate-200 px-3 py-1.5 font-semibold text-slate-700 hover:bg-slate-50 disabled:opacity-40"
              >
                Trước
              </button>
              <button
                type="button"
                disabled={!result.hasNextPage}
                onClick={() => setPageIndex((current) => current + 1)}
                className="rounded-lg border border-slate-200 px-3 py-1.5 font-semibold text-slate-700 hover:bg-slate-50 disabled:opacity-40"
              >
                Sau
              </button>
            </div>
          </div>
        )}
      </section>
    </div>
  );
}
