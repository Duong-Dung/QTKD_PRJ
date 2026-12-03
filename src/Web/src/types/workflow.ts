export type WorkflowEntityType =
  | "Contract"
  | "Addendum"
  | "PriceList"
  | "PaymentStatement";

export type WorkflowAssigneeType = "User" | "RoleInDepartment";

export interface WorkflowStepDefinitionDto {
  id?: string;
  stepOrder: number;
  name: string;
  assigneeType: WorkflowAssigneeType;
  assigneeUserId?: string | null;
  assigneeRoleId?: string | null;
  assigneeDepartmentId?: string | null;
  onReject: "Rejected" | "RevisionRequested";
}

export interface WorkflowDefinitionDto {
  id?: string;
  code: string;
  entityType: WorkflowEntityType;
  name: string;
  version: number;
  isActive: boolean;
  steps: WorkflowStepDefinitionDto[];
}
