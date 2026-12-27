import { useEffect, useMemo, useState, type FormEvent } from "react";
import { ApiError, createUser, getRoles, getUsers, updateUserDepartment, updateUserProfile, updateUserRoles, updateUserStatus } from "../services/api";
import type { DepartmentDto, RoleDto, UserDto } from "../types/identity";

type UserForm = {
  username: string;
  fullName: string;
  email: string;
  phone: string;
  temporaryPassword: string;
  departmentId: string;
  roleCodes: string[];
};

const emptyForm: UserForm = {
  username: "",
  fullName: "",
  email: "",
  phone: "",
  temporaryPassword: "",
  departmentId: "",
  roleCodes: ["STAFF"],
};

function getErrorMessage(error: unknown) {
  return error instanceof ApiError ? error.message : "Đã xảy ra lỗi. Vui lòng thử lại.";
}

export default function UsersPage() {
  const [users, setUsers] = useState<UserDto[]>([]);
  const [roles, setRoles] = useState<RoleDto[]>([]);
  const [search, setSearch] = useState("");
  const [departmentFilter, setDepartmentFilter] = useState("");
  const [statusFilter, setStatusFilter] = useState("all");
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");
  const [editorOpen, setEditorOpen] = useState(false);
  const [editingUser, setEditingUser] = useState<UserDto | null>(null);
  const [form, setForm] = useState<UserForm>(emptyForm);
  const [saving, setSaving] = useState(false);
  const [formError, setFormError] = useState("");
  const [userToLock, setUserToLock] = useState<UserDto | null>(null);
  const [lockReason, setLockReason] = useState("");
  const [locking, setLocking] = useState(false);
  const [lockError, setLockError] = useState("");

  const departments = useMemo(() => {
    const available = new Map<string, DepartmentDto>();
    users.forEach((user) => {
      if (user.department) available.set(user.department.id, user.department);
    });
    return [...available.values()].sort((a, b) => a.name.localeCompare(b.name, "vi"));
  }, [users]);

  async function loadUsers() {
    setLoading(true);
    try {
      const result = await getUsers();
      setUsers(result);
      setError("");
    } catch (requestError) {
      setError(getErrorMessage(requestError));
    } finally {
      setLoading(false);
    }
  }

  useEffect(() => {
    let active = true;
    Promise.all([getUsers(), getRoles()])
      .then(([userResult, roleResult]) => {
        if (!active) return;
        setUsers(userResult);
        setRoles(roleResult);
        setError("");
      })
      .catch((requestError: unknown) => {
        if (active) setError(getErrorMessage(requestError));
      })
      .finally(() => {
        if (active) setLoading(false);
      });
    return () => {
      active = false;
    };
  }, []);

  const filteredUsers = users.filter((user) => {
    const term = search.trim().toLocaleLowerCase("vi");
    const matchesSearch =
      !term ||
      user.fullName.toLocaleLowerCase("vi").includes(term) ||
      user.username.toLocaleLowerCase("vi").includes(term);
    const matchesDepartment =
      !departmentFilter || user.department?.id === departmentFilter;
    const active = user.isActive !== false;
    const matchesStatus =
      statusFilter === "all" ||
      (statusFilter === "active" && active) ||
      (statusFilter === "locked" && !active);
    return matchesSearch && matchesDepartment && matchesStatus;
  });

  function openCreateForm() {
    setEditingUser(null);
    setForm({ ...emptyForm, departmentId: departments[0]?.id ?? "" });
    setFormError("");
    setEditorOpen(true);
  }

  function openEditForm(user: UserDto) {
    setEditingUser(user);
    setForm({
      username: user.username,
      fullName: user.fullName,
      email: user.email,
      phone: user.phone ?? "",
      temporaryPassword: "",
      departmentId: user.department?.id ?? "",
      roleCodes: [...user.roles],
    });
    setFormError("");
    setEditorOpen(true);
  }

  function toggleRole(roleCode: string) {
    setForm((current) => ({
      ...current,
      roleCodes: current.roleCodes.includes(roleCode)
        ? current.roleCodes.filter((code) => code !== roleCode)
        : [...current.roleCodes, roleCode],
    }));
  }

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setFormError("");
    if (!form.departmentId) {
      setFormError("Chưa có phòng ban để chọn. Cần API danh mục phòng ban.");
      return;
    }
    if (form.roleCodes.length === 0) {
      setFormError("Người dùng phải có ít nhất một vai trò.");
      return;
    }

    setSaving(true);
    try {
      if (!editingUser) {
        await createUser({
          username: form.username.trim(),
          fullName: form.fullName.trim(),
          email: form.email.trim(),
          phone: form.phone.trim() || undefined,
          temporaryPassword: form.temporaryPassword || undefined,
          departmentId: form.departmentId,
          roleCodes: form.roleCodes,
        });
      } else {
        if (
          form.fullName.trim() !== editingUser.fullName ||
          form.email.trim() !== editingUser.email ||
          form.phone.trim() !== (editingUser.phone ?? "")
        ) {
          await updateUserProfile(editingUser.id, {
            fullName: form.fullName.trim(),
            email: form.email.trim(),
            phone: form.phone.trim() || undefined,
          });
        }
        if (form.departmentId !== editingUser.department?.id) {
          await updateUserDepartment(editingUser.id, form.departmentId);
        }
        if (
          form.roleCodes.length !== editingUser.roles.length ||
          form.roleCodes.some((code) => !editingUser.roles.includes(code))
        ) {
          await updateUserRoles(editingUser.id, form.roleCodes);
        }
      }
      setEditorOpen(false);
      await loadUsers();
    } catch (requestError) {
      setFormError(getErrorMessage(requestError));
    } finally {
      setSaving(false);
    }
  }

  async function toggleUserStatus(user: UserDto) {
    const isActive = user.isActive !== false;
    if (isActive) {
      setUserToLock(user);
      setLockReason("");
      setLockError("");
      return;
    }
    const action = isActive ? "khóa" : "mở khóa";
    if (!window.confirm(`Bạn có chắc muốn ${action} tài khoản ${user.username}?`)) return;
    try {
      await updateUserStatus(user.id, true);
      await loadUsers();
    } catch (requestError) {
      setError(getErrorMessage(requestError));
    }
  }

  async function confirmLockUser() {
    if (!userToLock) return;
    setLocking(true);
    setLockError("");
    try {
      await updateUserStatus(userToLock.id, false, lockReason.trim() || undefined);
      setUserToLock(null);
      await loadUsers();
    } catch (requestError) {
      setLockError(getErrorMessage(requestError));
    } finally {
      setLocking(false);
    }
  }

  return (
    <div className="space-y-6 animate-fadeIn">
      <header className="flex flex-col gap-4 sm:flex-row sm:items-end sm:justify-between">
        <div>
          <p className="text-xs font-semibold uppercase tracking-[0.04em] text-blue-600">
            Quản trị hệ thống
          </p>
          <h1 className="mt-1 text-2xl font-bold tracking-tight text-slate-900">Người dùng</h1>
          <p className="mt-1 text-sm text-slate-600">
            Tìm kiếm, phân phòng ban, quản lý vai trò và trạng thái tài khoản.
          </p>
        </div>
        <button
          type="button"
          onClick={openCreateForm}
          className="rounded-lg bg-blue-600 px-4 py-2 text-sm font-semibold text-white shadow-sm transition hover:bg-blue-700"
        >
          + Tạo người dùng
        </button>
      </header>

      {error && <div role="alert" className="rounded-lg border border-red-200 bg-red-50 p-3 text-sm text-red-700">{error}</div>}

      <section className="grid gap-3 rounded-xl border border-slate-200 bg-white p-4 shadow-sm md:grid-cols-[minmax(220px,1fr)_220px_180px_auto]">
        <label className="text-xs font-semibold text-slate-600">
          Tìm theo họ tên hoặc tên đăng nhập
          <input
            value={search}
            onChange={(event) => setSearch(event.target.value)}
            placeholder="Nhập tên hoặc username"
            className="mt-1.5 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm font-normal text-slate-900"
          />
        </label>
        <label className="text-xs font-semibold text-slate-600">
          Phòng ban
          <select value={departmentFilter} onChange={(event) => setDepartmentFilter(event.target.value)} className="mt-1.5 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm font-normal text-slate-900">
            <option value="">Tất cả phòng ban</option>
            {departments.map((department) => <option key={department.id} value={department.id}>{department.name}</option>)}
          </select>
          <span className="mt-1 block font-normal text-slate-400">Danh mục lấy từ phòng ban của nhân sự hiện có.</span>
        </label>
        <label className="text-xs font-semibold text-slate-600">
          Trạng thái
          <select value={statusFilter} onChange={(event) => setStatusFilter(event.target.value)} className="mt-1.5 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm font-normal text-slate-900">
            <option value="all">Tất cả</option>
            <option value="active">Đang hoạt động</option>
            <option value="locked">Đã khóa</option>
          </select>
        </label>
        <div className="self-end pb-2 text-xs text-slate-500">
          {filteredUsers.length} / {users.length} tài khoản
        </div>
      </section>

      <section className="overflow-hidden rounded-xl border border-slate-200 bg-white shadow-sm">
        <div className="overflow-x-auto">
          <table className="w-full min-w-[850px] text-left text-sm">
            <thead className="border-b border-slate-200 bg-slate-50 text-xs font-semibold uppercase tracking-[0.03em] text-slate-600">
              <tr>
                <th className="px-5 py-3">Người dùng</th>
                <th className="px-4 py-3">Tên đăng nhập</th>
                <th className="px-4 py-3">Phòng ban</th>
                <th className="px-4 py-3">Vai trò</th>
                <th className="px-4 py-3">Trạng thái</th>
                <th className="px-5 py-3 text-right">Thao tác</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-100">
              {loading ? (
                <tr><td colSpan={6} className="px-5 py-12 text-center text-slate-500">Đang tải người dùng…</td></tr>
              ) : filteredUsers.length ? filteredUsers.map((user) => {
                const active = user.isActive !== false;
                return (
                  <tr key={user.id} className="hover:bg-slate-50">
                    <td className="px-5 py-3.5">
                      <p className="font-semibold text-slate-900">{user.fullName}</p>
                      <p className="text-xs text-slate-500">{user.email}</p>
                    </td>
                    <td className="px-4 py-3.5 font-mono text-slate-700">@{user.username}</td>
                    <td className="px-4 py-3.5 text-slate-600">{user.department?.name ?? "—"}</td>
                    <td className="px-4 py-3.5">
                      <div className="flex flex-wrap gap-1">{user.roles.map((code) => <span key={code} className="rounded-full bg-blue-50 px-2 py-0.5 text-xs font-medium text-blue-800">{roles.find((role) => role.code === code)?.name ?? code}</span>)}</div>
                    </td>
                    <td className="px-4 py-3.5">
                      <span className={`rounded-full px-2.5 py-1 text-xs font-semibold ${active ? "bg-green-50 text-green-700" : "bg-red-50 text-red-700"}`}>
                        {active ? "Đang hoạt động" : "Đã khóa"}
                      </span>
                    </td>
                    <td className="px-5 py-3.5 text-right whitespace-nowrap">
                      <button type="button" onClick={() => openEditForm(user)} className="mr-3 font-semibold text-blue-700 hover:underline">Sửa</button>
                      <button type="button" onClick={() => void toggleUserStatus(user)} className={`font-semibold hover:underline ${active ? "text-red-700" : "text-green-700"}`}>
                        {active ? "Khóa" : "Mở khóa"}
                      </button>
                    </td>
                  </tr>
                );
              }) : (
                <tr><td colSpan={6} className="px-5 py-12 text-center text-slate-500">Không có người dùng phù hợp.</td></tr>
              )}
            </tbody>
          </table>
        </div>
      </section>

      {editorOpen && (
        <div className="fixed inset-0 z-[70] flex items-center justify-center overflow-y-auto bg-slate-950/50 p-4" role="presentation">
          <form onSubmit={handleSubmit} className="my-auto w-full max-w-2xl space-y-4 rounded-2xl bg-white p-6 shadow-2xl" aria-labelledby="user-form-title">
            <div className="flex items-start justify-between">
              <div>
                <h2 id="user-form-title" className="text-xl font-bold text-slate-900">{editingUser ? "Chỉnh sửa người dùng" : "Tạo người dùng"}</h2>
                <p className="mt-1 text-sm text-slate-500">Các trường có dấu * là bắt buộc.</p>
              </div>
              <button type="button" onClick={() => setEditorOpen(false)} aria-label="Đóng" className="text-xl text-slate-500 hover:text-slate-900">×</button>
            </div>
            <div className="grid gap-4 sm:grid-cols-2">
              <label className="text-xs font-semibold text-slate-600">Tên đăng nhập *
                <input required minLength={3} maxLength={50} pattern="[A-Za-z0-9_.]+" disabled={!!editingUser} value={form.username} onChange={(event) => setForm({ ...form, username: event.target.value })} className="mt-1.5 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm disabled:bg-slate-100" />
              </label>
              <label className="text-xs font-semibold text-slate-600">Họ tên *
                <input required maxLength={150} value={form.fullName} onChange={(event) => setForm({ ...form, fullName: event.target.value })} className="mt-1.5 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm" />
              </label>
              <label className="text-xs font-semibold text-slate-600">Email *
                <input required type="email" maxLength={150} value={form.email} onChange={(event) => setForm({ ...form, email: event.target.value })} className="mt-1.5 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm" />
              </label>
              <label className="text-xs font-semibold text-slate-600">Phòng ban *
                <select required value={form.departmentId} onChange={(event) => setForm({ ...form, departmentId: event.target.value })} className="mt-1.5 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm">
                  <option value="">Chọn phòng ban</option>
                  {departments.map((department) => <option key={department.id} value={department.id}>{department.name} ({department.code})</option>)}
                </select>
              </label>
              {!editingUser && <label className="text-xs font-semibold text-slate-600 sm:col-span-2">Mật khẩu tạm
                <input type="password" minLength={6} autoComplete="new-password" value={form.temporaryPassword} onChange={(event) => setForm({ ...form, temporaryPassword: event.target.value })} placeholder="Để trống dùng Password123!" className="mt-1.5 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm" />
              </label>}
            </div>
            <fieldset className="space-y-2">
              <legend className="text-xs font-semibold text-slate-600">Vai trò *</legend>
              <div className="flex flex-wrap gap-3">
                {roles.map((role) => <label key={role.id} className="flex items-center gap-2 rounded-lg border border-slate-200 px-3 py-2 text-sm">
                  <input type="checkbox" checked={form.roleCodes.includes(role.code)} onChange={() => toggleRole(role.code)} />
                  {role.name} <span className="text-xs text-slate-400">{role.code}</span>
                </label>)}
              </div>
            </fieldset>
            {formError && <p role="alert" className="rounded-lg border border-red-200 bg-red-50 p-3 text-sm text-red-700">{formError}</p>}
            <div className="flex justify-end gap-3 border-t border-slate-100 pt-4">
              <button type="button" onClick={() => setEditorOpen(false)} className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700">Hủy</button>
              <button type="submit" disabled={saving} className="rounded-lg bg-blue-800 px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">{saving ? "Đang lưu…" : "Lưu"}</button>
            </div>
          </form>
        </div>
      )}

      {userToLock && (
        <div className="fixed inset-0 z-[80] flex items-center justify-center bg-slate-950/50 p-4" role="presentation">
          <section
            role="alertdialog"
            aria-modal="true"
            aria-labelledby="lock-user-title"
            aria-describedby="lock-user-description"
            className="w-full max-w-md space-y-5 rounded-2xl bg-white p-6 shadow-2xl"
          >
            <div>
              <h2 id="lock-user-title" className="text-lg font-bold text-slate-900">Xác nhận khóa tài khoản</h2>
              <p id="lock-user-description" className="mt-2 text-sm leading-6 text-slate-600">
                Bạn có chắc muốn khóa tài khoản <strong className="text-slate-900">@{userToLock.username}</strong>? Người dùng sẽ không thể đăng nhập cho đến khi được mở khóa.
              </p>
            </div>
            <label className="block text-sm font-medium text-slate-700">
              Lý do khóa <span className="font-normal text-slate-400">(không bắt buộc)</span>
              <textarea
                value={lockReason}
                onChange={(event) => setLockReason(event.target.value)}
                rows={3}
                maxLength={500}
                className="mt-1.5 w-full resize-y rounded-lg border border-slate-300 px-3 py-2 text-sm font-normal focus:border-blue-500 focus:outline-none focus:ring-2 focus:ring-blue-100"
              />
            </label>
            {lockError && <p role="alert" className="rounded-lg border border-red-200 bg-red-50 p-3 text-sm text-red-700">{lockError}</p>}
            <div className="flex justify-end gap-3 border-t border-slate-100 pt-4">
              <button type="button" disabled={locking} onClick={() => setUserToLock(null)} className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700 disabled:opacity-50">Hủy</button>
              <button type="button" disabled={locking} onClick={() => void confirmLockUser()} className="rounded-lg bg-red-600 px-4 py-2 text-sm font-semibold text-white hover:bg-red-700 disabled:opacity-50">{locking ? "Đang khóa…" : "Khóa tài khoản"}</button>
            </div>
          </section>
        </div>
      )}
    </div>
  );
}
