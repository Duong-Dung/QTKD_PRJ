import type {
  ApiProblem,
  CustomerDto,
  LoginResponse,
  PagedResult,
  RoleDto,
  UserDto,
} from "../types/identity";
import type {
  ReviewAddendumDto,
  ReviewContractDto,
  WorkflowAttachmentDto,
  WorkflowDecisionResultDto,
  WorkflowDefinitionDto,
  WorkflowEntityType,
  WorkflowHistoryItemDto,
  WorkflowInboxResponse,
  WorkflowTimelineDto,
} from "../types/workflow";

const API_BASE_URL = (
  import.meta.env.VITE_API_BASE_URL ?? "http://localhost:5210"
).replace(/\/$/, "");
const REFRESH_TOKEN_KEY = "qtkd.refreshToken";

let accessToken: string | null = null;
let refreshInFlight: Promise<LoginResponse | null> | null = null;
let onSessionExpired: (() => void) | null = null;
let onTokensRefreshed: ((response: LoginResponse) => void) | null = null;

export class ApiError extends Error {
  constructor(
    message: string,
    public readonly status: number,
    public readonly missingConditions: string[] = [],
    public readonly errors?: Record<string, string[]>,
  ) {
    super(message);
    this.name = "ApiError";
  }
}

export function setApiSessionHandlers(handlers: {
  onExpired: () => void;
  onRefreshed: (response: LoginResponse) => void;
}) {
  onSessionExpired = handlers.onExpired;
  onTokensRefreshed = handlers.onRefreshed;
}

export function getStoredRefreshToken() {
  return sessionStorage.getItem(REFRESH_TOKEN_KEY);
}

export function saveSession(response: LoginResponse) {
  accessToken = response.accessToken;
  sessionStorage.setItem(REFRESH_TOKEN_KEY, response.refreshToken);
}

export function clearSession() {
  accessToken = null;
  sessionStorage.removeItem(REFRESH_TOKEN_KEY);
}

async function readError(response: Response) {
  let problem: ApiProblem = {};
  try {
    problem = (await response.json()) as ApiProblem;
  } catch {
    // Non-JSON error responses still receive a useful status-based message.
  }

  const validationMessage = problem.errors
    ? Object.values(problem.errors).flat().join(" ")
    : "";
  const message =
    problem.detail ||
    validationMessage ||
    problem.title ||
    `Yêu cầu không thành công (${response.status}).`;

  const missingConditions = Array.isArray(problem.missingConditions)
    ? problem.missingConditions.filter((item): item is string => typeof item === "string" && item.trim().length > 0)
    : [];

  return new ApiError(message, response.status, missingConditions, problem.errors);
}

async function requestRefresh() {
  const refreshToken = getStoredRefreshToken();
  if (!refreshToken) return null;

  if (!refreshInFlight) {
    refreshInFlight = (async () => {
      let response: Response;
      try {
        response = await fetch(`${API_BASE_URL}/api/v1/identity/refresh-token`, {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ refreshToken }),
        });
      } catch {
        throw new ApiError(
          "Không thể kết nối máy chủ. Vui lòng kiểm tra kết nối mạng.",
          0,
        );
      }

      if (!response.ok) {
        if (response.status === 401 || response.status === 403) {
          clearSession();
          return null;
        }
        throw await readError(response);
      }

      const refreshed = (await response.json()) as LoginResponse;
      saveSession(refreshed);
      onTokensRefreshed?.(refreshed);
      return refreshed;
    })().finally(() => {
      refreshInFlight = null;
    });
  }

  return refreshInFlight;
}

export async function apiRequest<T>(
  path: string,
  init: RequestInit = {},
  retryAfterRefresh = true,
): Promise<T> {
  const headers = new Headers(init.headers);
  headers.set("Accept", "application/json");
  if (init.body && !headers.has("Content-Type")) {
    if (!(init.body instanceof FormData)) {
      headers.set("Content-Type", "application/json");
    }
  }
  if (accessToken) headers.set("Authorization", `Bearer ${accessToken}`);

  let response: Response;
  try {
    response = await fetch(`${API_BASE_URL}${path}`, { ...init, headers });
  } catch {
    throw new ApiError(
      "Không thể kết nối máy chủ. Vui lòng kiểm tra máy chủ API và kết nối mạng.",
      0,
    );
  }

  if (response.status === 401 && retryAfterRefresh) {
    try {
      const refreshed = await requestRefresh();
      if (refreshed) return apiRequest<T>(path, init, false);
      clearSession();
      onSessionExpired?.();
    } catch (error) {
      if (error instanceof ApiError && error.status === 0) throw error;
      if (error instanceof ApiError && error.status !== 401 && error.status !== 403) {
        throw error;
      }
      clearSession();
      onSessionExpired?.();
      throw error;
    }
  }

  if (!response.ok) throw await readError(response);
  if (response.status === 204) return undefined as T;
  return (await response.json()) as T;
}

export async function apiDownloadBlob(
  path: string,
  retryAfterRefresh = true,
): Promise<Blob> {
  const headers = new Headers();
  if (accessToken) headers.set("Authorization", `Bearer ${accessToken}`);

  let response: Response;
  try {
    response = await fetch(`${API_BASE_URL}${path}`, { method: "GET", headers });
  } catch {
    throw new ApiError(
      "Không thể kết nối máy chủ. Vui lòng kiểm tra máy chủ API và kết nối mạng.",
      0,
    );
  }

  if (response.status === 401 && retryAfterRefresh) {
    const refreshed = await requestRefresh();
    if (refreshed) return apiDownloadBlob(path, false);
    clearSession();
    onSessionExpired?.();
  }

  if (!response.ok) throw await readError(response);
  return await response.blob();
}

export async function login(username: string, password: string) {
  const response = await apiRequest<LoginResponse>(
    "/api/v1/identity/login",
    {
      method: "POST",
      body: JSON.stringify({ username, password }),
    },
    false,
  );
  saveSession(response);
  return response;
}

export function refreshSession() {
  return requestRefresh();
}

export function getCurrentUser() {
  return apiRequest<UserDto>("/api/v1/identity/me");
}

export function getUsers() {
  return apiRequest<UserDto[]>("/api/v1/identity/users");
}

export function getRoles() {
  return apiRequest<RoleDto[]>("/api/v1/identity/roles");
}

export function createUser(input: {
  username: string;
  fullName: string;
  email: string;
  phone?: string;
  temporaryPassword?: string;
  departmentId: string;
  roleCodes: string[];
}) {
  return apiRequest<UserDto>("/api/v1/identity/users", {
    method: "POST",
    body: JSON.stringify(input),
  });
}

export function updateUserProfile(
  id: string,
  input: { fullName: string; email: string; phone?: string },
) {
  return apiRequest<UserDto>(`/api/v1/identity/users/${id}`, {
    method: "PUT",
    body: JSON.stringify(input),
  });
}

export function updateUserDepartment(id: string, departmentId: string) {
  return apiRequest<UserDto>(`/api/v1/identity/users/${id}/department`, {
    method: "PUT",
    body: JSON.stringify({ departmentId }),
  });
}

export function updateUserRoles(id: string, roleCodes: string[]) {
  return apiRequest<UserDto>(`/api/v1/identity/users/${id}/roles`, {
    method: "PUT",
    body: JSON.stringify({ roleCodes }),
  });
}

export function updateUserStatus(id: string, isActive: boolean, reason?: string) {
  return apiRequest<UserDto>(`/api/v1/identity/users/${id}/status`, {
    method: "PUT",
    body: JSON.stringify({ isActive, reason }),
  });
}

export function getWorkflowDefinitions() {
  return apiRequest<WorkflowDefinitionDto[]>("/api/v1/workflow/definitions");
}

export function saveWorkflowDefinition(
  definition: WorkflowDefinitionDto,
  isNew: boolean,
) {
  const path = isNew
    ? "/api/v1/workflow/definitions"
    : `/api/v1/workflow/definitions/${definition.id}`;
  return apiRequest<WorkflowDefinitionDto>(path, {
    method: isNew ? "POST" : "PUT",
    body: JSON.stringify(definition),
  });
}

export function getWorkflowAssigneeCount(query: {
  assigneeType: "User" | "RoleInDepartment";
  userId?: string;
  roleId?: string;
  departmentId?: string;
}) {
  const params = new URLSearchParams({ assigneeType: query.assigneeType });
  if (query.userId) params.set("userId", query.userId);
  if (query.roleId) params.set("roleId", query.roleId);
  if (query.departmentId) params.set("departmentId", query.departmentId);
  return apiRequest<number | { count: number }>(
    `/api/v1/workflow/count-assignees?${params.toString()}`,
  );
}

export function getWorkflowInbox(query: {
  pageIndex: number;
  pageSize: number;
  view: "Pending" | "History";
  entityType?: WorkflowEntityType;
}) {
  const params = new URLSearchParams({
    pageIndex: String(query.pageIndex),
    pageSize: String(query.pageSize),
    view: query.view,
  });
  if (query.entityType) params.set("entityType", query.entityType);
  return apiRequest<WorkflowInboxResponse>(
    `/api/v1/workflow/inbox?${params.toString()}`,
  );
}

export function getWorkflowTimeline(
  entityType: WorkflowEntityType,
  entityId: string,
) {
  return apiRequest<WorkflowTimelineDto>(
    `/api/v1/workflow/${entityType}/${entityId}/timeline`,
  );
}

export function getWorkflowHistory(
  entityType: WorkflowEntityType,
  entityId: string,
) {
  return apiRequest<WorkflowHistoryItemDto[]>(
    `/api/v1/workflow/${entityType}/${entityId}/history`,
  );
}

export function getReviewContract(id: string) {
  return apiRequest<ReviewContractDto>(`/api/v1/contracts/${id}`);
}

export function getReviewAddendum(contractId: string, addendumId: string) {
  return apiRequest<ReviewAddendumDto>(
    `/api/v1/contracts/${contractId}/addenda/${addendumId}`,
  );
}

export function getWorkflowAttachments(
  contractId: string,
  addendumId?: string,
) {
  const path = addendumId
    ? `/api/v1/contracts/${contractId}/addenda/${addendumId}/attachments`
    : `/api/v1/contracts/${contractId}/attachments`;
  return apiRequest<WorkflowAttachmentDto[]>(path);
}

export async function downloadWorkflowAttachment(contractId: string, attachmentId: string, addendumId?: string) {
  const path = addendumId
    ? `/api/v1/contracts/${contractId}/addenda/${addendumId}/attachments/${attachmentId}`
    : `/api/v1/contracts/${contractId}/attachments/${attachmentId}`;
  const send = () => fetch(`${API_BASE_URL}${path}`, {
    headers: accessToken ? { Authorization: `Bearer ${accessToken}` } : {},
  });
  let response = await send();
  if (response.status === 401) {
    const refreshed = await requestRefresh();
    if (refreshed) response = await send();
    else { clearSession(); onSessionExpired?.(); }
  }
  if (!response.ok) throw await readError(response);
  return response.blob();
}

export function submitWorkflowDecision(
  workflowInstanceId: string,
  stepInstanceId: string,
  action: "approve" | "reject" | "request-revision",
  comment?: string,
) {
  return apiRequest<WorkflowDecisionResultDto>(
    `/api/v1/workflow/${workflowInstanceId}/${action}`,
    {
      method: "POST",
      body: JSON.stringify({
        stepInstanceId,
        ...(comment === undefined ? {} : { comment }),
      }),
    },
  );
}

export function getCustomers(searchTerm: string, pageIndex: number) {
  const query = new URLSearchParams({
    pageIndex: String(pageIndex),
    pageSize: "8",
  });
  if (searchTerm.trim()) query.set("searchTerm", searchTerm.trim());
  return apiRequest<PagedResult<CustomerDto>>(
    `/api/v1/customers?${query.toString()}`,
  );
}
