import { useEffect, useMemo, useState, type FormEvent } from "react";
import {
  ApiError,
  getRoles,
  getUsers,
  getWorkflowAssigneeCount,
  getWorkflowDefinitions,
  saveWorkflowDefinition,
} from "../services/api";
import type { RoleDto, UserDto } from "../types/identity";
import type {
  WorkflowDefinitionDto,
  WorkflowEntityType,
  WorkflowStepDefinitionDto,
} from "../types/workflow";

const entityTypes: { value: WorkflowEntityType; label: string }[] = [
  { value: "Contract", label: "Hợp đồng" },
  { value: "Addendum", label: "Phụ lục hợp đồng" },
  { value: "PriceList", label: "Biểu giá" },
  { value: "PaymentStatement", label: "Bảng thanh toán" },
];

const newDefinition = (): WorkflowDefinitionDto => ({
  code: "",
  entityType: "Contract",
  name: "",
  version: 1,
  isActive: false,
  steps: [],
});

const newStep = (stepOrder: number): WorkflowStepDefinitionDto => ({
  stepOrder,
  name: "",
  assigneeType: "RoleInDepartment",
  assigneeUserId: null,
  assigneeRoleId: null,
  assigneeDepartmentId: null,
  onReject: "RevisionRequested",
});

function messageOf(error: unknown) {
  return error instanceof ApiError ? error.message : "Đã xảy ra lỗi khi kết nối API.";
}

function countValue(value: number | { count: number }) {
  return typeof value === "number" ? value : value.count;
}

export default function WorkflowConfigurationPage() {
  const [definitions, setDefinitions] = useState<WorkflowDefinitionDto[]>([]);
  const [users, setUsers] = useState<UserDto[]>([]);
  const [roles, setRoles] = useState<RoleDto[]>([]);
  const [selectedEntityType, setSelectedEntityType] = useState<WorkflowEntityType | "all">("all");
  const [selectedDefinition, setSelectedDefinition] = useState<WorkflowDefinitionDto | null>(null);
  const [draft, setDraft] = useState<WorkflowDefinitionDto>(newDefinition);
  const [counts, setCounts] = useState<Array<number | null>>([]);
  const [countErrors, setCountErrors] = useState<Record<number, string>>({});
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [pageError, setPageError] = useState("");
  const [formError, setFormError] = useState("");
  const [editing, setEditing] = useState(false);

  const departments = useMemo(() => {
    const found = new Map<string, NonNullable<UserDto["department"]>>();
    for (const user of users) {
      if (user.department) found.set(user.department.id, user.department);
    }
    return [...found.values()].sort((a, b) => a.name.localeCompare(b.name, "vi"));
  }, [users]);

  const filteredDefinitions = definitions.filter(
    (definition) =>
      selectedEntityType === "all" || definition.entityType === selectedEntityType,
  );

  useEffect(() => {
    let active = true;
    getWorkflowDefinitions()
      .then((result) => {
        if (active) {
          setDefinitions(result);
          setPageError("");
        }
      })
      .catch((error: unknown) => {
        if (active) setPageError(messageOf(error));
      })
      .finally(() => {
        if (active) setLoading(false);
      });
    Promise.all([getUsers(), getRoles()])
      .then(([userResult, roleResult]) => {
        if (active) {
          setUsers(userResult);
          setRoles(roleResult);
        }
      })
      .catch((error: unknown) => {
        if (active) setPageError((current) => current || messageOf(error));
      });
    return () => {
      active = false;
    };
  }, []);

  useEffect(() => {
    let active = true;
    const timers: ReturnType<typeof setTimeout>[] = [];
    setCounts(draft.steps.map(() => null));
    setCountErrors({});

    draft.steps.forEach((step, index) => {
      const request =
        step.assigneeType === "User"
          ? step.assigneeUserId
            ? { assigneeType: "User" as const, userId: step.assigneeUserId }
            : null
          : step.assigneeRoleId && step.assigneeDepartmentId
            ? {
                assigneeType: "RoleInDepartment" as const,
                roleId: step.assigneeRoleId,
                departmentId: step.assigneeDepartmentId,
              }
            : null;
      if (!request) return;

      const timer = setTimeout(() => {
        getWorkflowAssigneeCount(request)
          .then((result) => {
            if (active) {
              setCounts((current) => {
                const next = [...current];
                next[index] = countValue(result);
                return next;
              });
            }
          })
          .catch((error: unknown) => {
            if (active) setCountErrors((current) => ({ ...current, [index]: messageOf(error) }));
          });
      }, 250);
      timers.push(timer);
    });

    return () => {
      active = false;
      timers.forEach(clearTimeout);
    };
  }, [draft.steps]);

  function startCreate() {
    setSelectedDefinition(null);
    setDraft(newDefinition());
    setFormError("");
    setEditing(true);
  }

  function startEdit(definition: WorkflowDefinitionDto) {
    setSelectedDefinition(definition);
    setDraft({
      ...definition,
      steps: definition.steps
        .slice()
        .sort((a, b) => a.stepOrder - b.stepOrder)
        .map((step) => ({ ...step })),
    });
    setFormError("");
    setEditing(true);
  }

  function updateStep(index: number, patch: Partial<WorkflowStepDefinitionDto>) {
    setDraft((current) => ({
      ...current,
      steps: current.steps.map((step, stepIndex) =>
        stepIndex === index
          ? { ...step, ...patch, stepOrder: stepIndex + 1 }
          : step,
      ),
    }));
  }

  function moveStep(index: number, offset: -1 | 1) {
    const target = index + offset;
    if (target < 0 || target >= draft.steps.length) return;
    setDraft((current) => {
      const steps = [...current.steps];
      [steps[index], steps[target]] = [steps[target], steps[index]];
      return { ...current, steps: steps.map((step, order) => ({ ...step, stepOrder: order + 1 })) };
    });
  }

  function addStep() {
    setDraft((current) => ({
      ...current,
      steps: [...current.steps, newStep(current.steps.length + 1)],
    }));
  }

  function removeStep(index: number) {
    setDraft((current) => ({
      ...current,
      steps: current.steps
        .filter((_, stepIndex) => stepIndex !== index)
        .map((step, order) => ({ ...step, stepOrder: order + 1 })),
    }));
  }

  async function handleSave(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setFormError("");
    if (draft.steps.length === 0) {
      setFormError("Quy trình phải có ít nhất một bước.");
      return;
    }
    const invalidStep = draft.steps.find((step) => {
      if (!step.name.trim()) return true;
      return step.assigneeType === "User"
        ? !step.assigneeUserId
        : !step.assigneeRoleId || !step.assigneeDepartmentId;
    });
    if (invalidStep) {
      setFormError("Vui lòng nhập tên và cấu hình người xử lý cho tất cả các bước.");
      return;
    }
    const hasNoAssignees = draft.steps.some((step, index) => counts[index] === 0);
    if (hasNoAssignees) {
      setFormError("Không thể lưu quy trình vì có bước chưa có người xử lý phù hợp.");
      return;
    }

    setSaving(true);
    try {
      const saved = await saveWorkflowDefinition(
        {
          ...draft,
          id: selectedDefinition?.id,
          steps: draft.steps.map((step, index) => ({
            ...step,
            stepOrder: index + 1,
            name: step.name.trim(),
          })),
        },
        !selectedDefinition,
      );
      setDefinitions((current) =>
        selectedDefinition
          ? current.map((item) => (item.id === selectedDefinition.id ? saved : item))
          : [...current, saved],
      );
      setSelectedDefinition(saved);
      setDraft(saved);
      setEditing(false);
    } catch (error) {
      setFormError(messageOf(error));
    } finally {
      setSaving(false);
    }
  }

  const showEditor = editing;

  return (
    <div className="space-y-6 animate-fadeIn">
      <header className="flex flex-col gap-4 sm:flex-row sm:items-end sm:justify-between">
        <div>
          <p className="text-xs font-semibold uppercase tracking-wider text-blue-700">Quản trị hệ thống</p>
          <h1 className="mt-1 text-2xl font-extrabold text-slate-900">Cấu hình quy trình</h1>
          <p className="mt-1 text-sm text-slate-600">Thiết lập các bước duyệt và người xử lý theo loại hồ sơ.</p>
        </div>
        <button type="button" onClick={startCreate} className="rounded-lg bg-blue-800 px-4 py-2.5 text-sm font-semibold text-white hover:bg-blue-900">+ Tạo quy trình</button>
      </header>

      {pageError && <div role="alert" className="rounded-lg border border-red-200 bg-red-50 p-3 text-sm text-red-700">{pageError}</div>}

      <section className="grid gap-5 lg:grid-cols-[minmax(300px,0.8fr)_minmax(500px,1.2fr)]">
        <div className="overflow-hidden rounded-xl border border-slate-200 bg-white shadow-sm">
          <div className="flex items-center justify-between gap-3 border-b border-slate-100 p-4">
            <h2 className="font-bold text-slate-900">Danh sách quy trình</h2>
            <select aria-label="Lọc theo loại hồ sơ" value={selectedEntityType} onChange={(event) => setSelectedEntityType(event.target.value as WorkflowEntityType | "all")} className="rounded-lg border border-slate-300 px-2 py-1.5 text-xs">
              <option value="all">Tất cả loại hồ sơ</option>
              {entityTypes.map((entity) => <option key={entity.value} value={entity.value}>{entity.label}</option>)}
            </select>
          </div>
          <div className="divide-y divide-slate-100">
            {loading ? <p className="p-8 text-center text-sm text-slate-500">Đang tải quy trình…</p> : filteredDefinitions.length ? filteredDefinitions.map((definition) => (
              <button key={definition.id ?? definition.code} type="button" onClick={() => startEdit(definition)} className={`w-full p-4 text-left hover:bg-blue-50 ${selectedDefinition?.id === definition.id ? "bg-blue-50" : ""}`}>
                <div className="flex items-start justify-between gap-2">
                  <div>
                    <p className="font-semibold text-slate-900">{definition.name}</p>
                    <p className="mt-1 text-xs text-slate-500">{entityTypes.find((type) => type.value === definition.entityType)?.label} · {definition.code} · v{definition.version}</p>
                  </div>
                  <span className={`shrink-0 rounded-full px-2 py-1 text-[11px] font-semibold ${definition.isActive ? "bg-green-50 text-green-700" : "bg-slate-100 text-slate-600"}`}>
                    {definition.isActive ? "Đang áp dụng" : "Không áp dụng"}
                  </span>
                </div>
              </button>
            )) : <p className="p-8 text-center text-sm text-slate-500">Chưa có quy trình phù hợp.</p>}
          </div>
        </div>

        {showEditor ? (
          <form onSubmit={handleSave} className="space-y-5 rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
            <div className="flex items-start justify-between gap-3">
              <div>
                <h2 className="text-lg font-bold text-slate-900">{selectedDefinition ? "Chỉnh sửa quy trình" : "Tạo quy trình"}</h2>
                <p className="mt-1 text-xs text-slate-500">Một quy trình được áp dụng cho mỗi loại hồ sơ.</p>
              </div>
              <button type="button" onClick={() => { setEditing(false); setSelectedDefinition(null); }} className="text-sm font-semibold text-slate-500 hover:text-slate-900">Đóng</button>
            </div>

            <div className="grid gap-3 sm:grid-cols-2">
              <label className="text-xs font-semibold text-slate-600">Tên quy trình *
                <input required maxLength={150} value={draft.name} onChange={(event) => setDraft({ ...draft, name: event.target.value })} className="mt-1.5 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm" />
              </label>
              <label className="text-xs font-semibold text-slate-600">Mã quy trình *
                <input required maxLength={100} disabled={!!selectedDefinition} value={draft.code} onChange={(event) => setDraft({ ...draft, code: event.target.value })} className="mt-1.5 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm disabled:bg-slate-100" />
              </label>
              <label className="text-xs font-semibold text-slate-600">Loại hồ sơ *
                <select disabled={!!selectedDefinition} value={draft.entityType} onChange={(event) => setDraft({ ...draft, entityType: event.target.value as WorkflowEntityType })} className="mt-1.5 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm disabled:bg-slate-100">
                  {entityTypes.map((entity) => <option key={entity.value} value={entity.value}>{entity.label}</option>)}
                </select>
              </label>
              <label className="flex items-center gap-2 self-end pb-2 text-sm font-medium text-slate-700">
                <input type="checkbox" checked={draft.isActive} onChange={(event) => setDraft({ ...draft, isActive: event.target.checked })} />
                Đang áp dụng
              </label>
            </div>

            {draft.isActive && definitions.some((item) => item.isActive && item.entityType === draft.entityType && item.id !== selectedDefinition?.id) && (
              <p role="alert" className="rounded-lg border border-amber-300 bg-amber-50 p-3 text-sm text-amber-800">Đã có quy trình khác đang áp dụng cho loại hồ sơ này. Hãy tắt quy trình hiện tại trước khi lưu.</p>
            )}

            <div className="space-y-3">
              <div className="flex items-center justify-between">
                <h3 className="font-bold text-slate-900">Các bước xử lý ({draft.steps.length})</h3>
                <button type="button" onClick={addStep} className="rounded-lg border border-blue-200 px-3 py-1.5 text-xs font-semibold text-blue-800 hover:bg-blue-50">+ Thêm bước</button>
              </div>
              {draft.steps.map((step, index) => (
                <fieldset key={step.id ?? index} className="space-y-3 rounded-xl border border-slate-200 p-4">
                  <div className="flex items-center justify-between">
                    <legend className="text-sm font-bold text-slate-800">Bước {index + 1}</legend>
                    <div className="flex items-center gap-3 text-xs">
                      <button type="button" disabled={index === 0} onClick={() => moveStep(index, -1)} className="font-semibold text-blue-700 disabled:text-slate-300">Lên</button>
                      <button type="button" disabled={index === draft.steps.length - 1} onClick={() => moveStep(index, 1)} className="font-semibold text-blue-700 disabled:text-slate-300">Xuống</button>
                      <button type="button" onClick={() => removeStep(index)} className="font-semibold text-red-700">Xóa</button>
                    </div>
                  </div>
                  <label className="block text-xs font-semibold text-slate-600">Tên bước *
                    <input required maxLength={150} value={step.name} onChange={(event) => updateStep(index, { name: event.target.value })} className="mt-1.5 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm" />
                  </label>
                  <div className="grid gap-3 sm:grid-cols-2">
                    <label className="text-xs font-semibold text-slate-600">Cách chọn người xử lý
                      <select value={step.assigneeType} onChange={(event) => updateStep(index, {
                        assigneeType: event.target.value as WorkflowStepDefinitionDto["assigneeType"],
                        assigneeUserId: null,
                        assigneeRoleId: null,
                        assigneeDepartmentId: null,
                      })} className="mt-1.5 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm">
                        <option value="RoleInDepartment">Vai trò + phòng ban</option>
                        <option value="User">Người cụ thể</option>
                      </select>
                    </label>
                    {step.assigneeType === "User" ? (
                      <label className="text-xs font-semibold text-slate-600">Người xử lý *
                        <select required value={step.assigneeUserId ?? ""} onChange={(event) => updateStep(index, { assigneeUserId: event.target.value || null })} className="mt-1.5 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm">
                          <option value="">Chọn người dùng</option>
                          {users.filter((user) => user.isActive !== false).map((user) => <option key={user.id} value={user.id}>{user.fullName} (@{user.username})</option>)}
                        </select>
                      </label>
                    ) : (
                      <>
                        <label className="text-xs font-semibold text-slate-600">Vai trò *
                          <select required value={step.assigneeRoleId ?? ""} onChange={(event) => updateStep(index, { assigneeRoleId: event.target.value || null })} className="mt-1.5 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm">
                            <option value="">Chọn vai trò</option>
                            {roles.map((role) => <option key={role.id} value={role.id}>{role.name} ({role.code})</option>)}
                          </select>
                        </label>
                        <label className="text-xs font-semibold text-slate-600">Phòng ban *
                          <select required value={step.assigneeDepartmentId ?? ""} onChange={(event) => updateStep(index, { assigneeDepartmentId: event.target.value || null })} className="mt-1.5 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm">
                            <option value="">Chọn phòng ban</option>
                            {departments.map((department) => <option key={department.id} value={department.id}>{department.name}</option>)}
                          </select>
                        </label>
                      </>
                    )}
                    <label className="text-xs font-semibold text-slate-600">Khi từ chối
                      <select value={step.onReject} onChange={(event) => updateStep(index, { onReject: event.target.value as WorkflowStepDefinitionDto["onReject"] })} className="mt-1.5 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm">
                        <option value="RevisionRequested">Yêu cầu chỉnh sửa</option>
                        <option value="Rejected">Từ chối</option>
                      </select>
                    </label>
                  </div>
                  {counts[index] !== null && counts[index] !== undefined ? (
                    <p className={`text-sm font-medium ${counts[index] === 0 ? "text-red-700" : "text-green-700"}`}>
                      {counts[index] === 0 ? "⚠ Hiện có 0 người phù hợp. Không thể lưu quy trình." : `✓ Hiện có ${counts[index]} người phù hợp`}
                    </p>
                  ) : countErrors[index] ? (
                    <p role="alert" className="text-sm text-red-700">Không thể kiểm tra người phù hợp: {countErrors[index]}</p>
                  ) : (step.assigneeType === "User" ? step.assigneeUserId : step.assigneeRoleId && step.assigneeDepartmentId) ? (
                    <p className="text-xs text-slate-500">Đang kiểm tra số người phù hợp…</p>
                  ) : null}
                </fieldset>
              ))}
              {draft.steps.length === 0 && <p className="rounded-lg border border-dashed border-slate-300 p-6 text-center text-sm text-slate-500">Chưa có bước nào. Thêm ít nhất một bước để cấu hình quy trình.</p>}
            </div>

            {formError && <p role="alert" className="rounded-lg border border-red-200 bg-red-50 p-3 text-sm text-red-700">{formError}</p>}
            <div className="flex justify-end gap-3 border-t border-slate-100 pt-4">
              <button type="button" onClick={() => { setEditing(false); setSelectedDefinition(null); }} className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700">Hủy</button>
              <button type="submit" disabled={saving || (draft.isActive && definitions.some((item) => item.isActive && item.entityType === draft.entityType && item.id !== selectedDefinition?.id))} className="rounded-lg bg-blue-800 px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">{saving ? "Đang lưu…" : "Lưu quy trình"}</button>
            </div>
          </form>
        ) : (
          <div className="flex min-h-64 items-center justify-center rounded-xl border border-dashed border-slate-300 bg-white p-8 text-center text-sm text-slate-500">
            Chọn quy trình để chỉnh sửa hoặc tạo quy trình mới.
          </div>
        )}
      </section>
    </div>
  );
}
