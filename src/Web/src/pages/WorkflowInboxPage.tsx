import { useEffect, useState } from "react";
import { useLocation, useNavigate } from "react-router-dom";
import { Search } from "lucide-react";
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

const pageSize = 20;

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

      <div className="flex flex-wrap items-center justify-between gap-2 rounded-xl border border-slate-200 bg-white p-2 shadow-sm">
        <div className="flex flex-wrap gap-2" role="tablist" aria-label="Danh sách hồ sơ phê duyệt">
          {([
            ["Pending", "Chờ phê duyệt"],
            ["History", "Lịch sử đã xét duyệt"],
          ] as const).map(([key, label]) => (
            <button
              key={key}
              type="button"
              role="tab"
              aria-selected={view === key}
              onClick={() => { setView(key); setPageIndex(1); }}
              className={view === key ? "rounded-lg bg-blue-900 px-4 py-2 text-sm font-semibold text-white shadow-sm" : "rounded-lg px-4 py-2 text-sm font-semibold text-slate-600 hover:bg-slate-100"}
            >{label}</button>
          ))}
        </div>
        <button
          type="button"
          onClick={() => setReloadIndex((current) => current + 1)}
          className="rounded-lg border border-slate-300 bg-white px-4 py-2 text-sm font-semibold text-slate-700 hover:bg-slate-50"
        >
          Làm mới
        </button>
      </div>

      <section className="flex flex-col gap-3 rounded-xl border border-slate-200 bg-white p-4 shadow-sm sm:flex-row sm:items-end">
        <label className="flex-1 text-xs font-semibold text-slate-600">
          Tìm kiếm hồ sơ
          <div className="relative mt-1.5">
            <Search className="pointer-events-none absolute left-3 top-1/2 h-4 w-4 -translate-y-1/2 text-slate-400" />
            <input
              type="search"
              value={searchKeyword}
              onChange={(event) => setSearchKeyword(event.target.value)}
              placeholder="Tìm theo mã hồ sơ, khách hàng, người gửi..."
              className="w-full rounded-lg border border-slate-300 py-2 pl-9 pr-3 text-sm font-normal text-slate-900 placeholder:text-slate-400 focus:border-blue-600 focus:outline-none focus:ring-2 focus:ring-blue-600/20"
            />
          </div>
        </label>
        <label className="w-full text-xs font-semibold text-slate-600 sm:w-52">
          Loại hồ sơ
          <select
            value={entityType}
            onChange={(event) => {
              setEntityType(event.target.value as WorkflowEntityType | "");
              setPageIndex(1);
            }}
            className="mt-1.5 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm font-normal text-slate-900"
          >
            {entityTypeOptions.map((option) => (
              <option key={option.value || "all"} value={option.value}>
                {option.label}
              </option>
            ))}
          </select>
        </label>
        <div className="pb-2 text-xs text-slate-500 sm:whitespace-nowrap">
          {result ? String(normalizedKeyword ? visibleItems.length : result.totalCount) + " hồ sơ" : " "}
        </div>
      </section>

      <section className="overflow-hidden rounded-xl border border-slate-200 bg-white shadow-sm">
        <div className="overflow-x-auto">
          <table className="w-full min-w-[850px] text-left text-sm">
            <thead className="bg-blue-900 text-xs uppercase tracking-wide text-white">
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
                  <td colSpan={5} className="px-5 py-12 text-center text-slate-500">
                    Đang tải hồ sơ…
                  </td>
                </tr>
              ) : error ? (
                <tr>
                  <td colSpan={5} className="px-5 py-12 text-center text-slate-500">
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
                    className="cursor-pointer hover:bg-blue-50 focus:bg-blue-50 focus:outline-none"
                    aria-label={`Mở ${item.entityCode ?? entityLabel(item.entityType)}`}
                  >
                    <td className="px-5 py-4">
                      <p className="font-semibold text-blue-800">
                        {item.entityCode ?? `${entityLabel(item.entityType)} · ${item.entityId.slice(0, 8)}`}
                      </p>
                      <p className="mt-0.5 text-xs text-slate-500">{entityLabel(item.entityType)}</p>
                      {!item.documentSummaryAvailable && (
                        <p className="mt-1 text-xs text-amber-700">Chưa có thông tin tóm tắt hồ sơ</p>
                      )}
                    </td>
                    <td className="px-4 py-4 text-slate-700">{item.customerName ?? "Chưa có thông tin khách hàng"}</td>
                    <td className="px-4 py-4">
                      <p className="font-medium text-slate-800">{item.stepName}</p>
                      <span className={view === "Pending" ? "mt-1 inline-flex rounded-full bg-amber-50 px-2 py-0.5 text-xs font-semibold text-amber-800" : item.status === "Approved" ? "mt-1 inline-flex rounded-full bg-green-50 px-2 py-0.5 text-xs font-semibold text-green-800" : item.status === "Rejected" ? "mt-1 inline-flex rounded-full bg-red-50 px-2 py-0.5 text-xs font-semibold text-red-800" : "mt-1 inline-flex rounded-full bg-orange-50 px-2 py-0.5 text-xs font-semibold text-orange-800"}>
                        {view === "Pending" ? "Chờ xử lý" : item.status === "Approved" ? "Đã duyệt" : item.status === "Rejected" ? "Đã từ chối" : "Yêu cầu chỉnh sửa"}
                      </span>
                    </td>
                    <td className="px-4 py-4 text-slate-700">
                      {item.submittedByFullName ?? item.submittedByUsername ?? "Không rõ"}
                    </td>
                    <td className="px-5 py-4 whitespace-nowrap text-slate-600">{formatDate(view === "History" ? item.actedAt ?? item.submittedAt : item.submittedAt)}</td>
                  </tr>
                ))
              ) : (
                <tr>
                  <td colSpan={5} className="px-5 py-14 text-center">
                    <p className="font-semibold text-slate-800">{view === "Pending" ? "Không có hồ sơ đang chờ bạn phê duyệt" : "Chưa có hồ sơ nào trong lịch sử xét duyệt"}</p>
                    <p className="mt-1 text-sm text-slate-500">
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
          <div className="flex items-center justify-between border-t border-slate-100 px-5 py-3 text-sm">
            <span className="text-slate-500">
              Trang {result.pageIndex} / {result.totalPages} · {result.totalCount} hồ sơ
            </span>
            <div className="flex gap-2">
              <button
                type="button"
                disabled={!result.hasPreviousPage}
                onClick={() => setPageIndex((current) => current - 1)}
                className="rounded-lg border border-slate-300 px-3 py-1.5 font-medium disabled:opacity-40"
              >
                Trước
              </button>
              <button
                type="button"
                disabled={!result.hasNextPage}
                onClick={() => setPageIndex((current) => current + 1)}
                className="rounded-lg border border-slate-300 px-3 py-1.5 font-medium disabled:opacity-40"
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
