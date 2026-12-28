using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Persistence;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Customers.Entities;
using Qtkd.Modules.Customers.Persistence;
using Qtkd.Modules.Identity.Entities;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Pricing.Entities;
using Qtkd.Modules.Pricing.Persistence;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;
using Qtkd.Modules.Production.Entities;
using Qtkd.Modules.Production.Persistence;

namespace Qtkd.Api.Persistence;

/// <summary>
/// DbContext thống nhất Sprint 1 (TASK-13): Khớp 17 bảng ERD (18 bảng trên PostgreSQL bao gồm __ef_migrations_history).
/// Bao gồm 4 nhóm: Tài khoản (7), Khách hàng (1), Hợp đồng (3), Workflow (6) trên schema public.
/// </summary>
public class QtkdDbContext : ModuleDbContext
{
    public QtkdDbContext(DbContextOptions<QtkdDbContext> options) : base(options)
    {
    }

    public DbSet<Department> Departments => Set<Department>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<User> Users => Set<User>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Contract> Contracts => Set<Contract>();
    public DbSet<ContractAttachment> ContractAttachments => Set<ContractAttachment>();
    public DbSet<AttachmentAnnotation> AttachmentAnnotations => Set<AttachmentAnnotation>();
    public DbSet<ContractAddendum> ContractAddenda => Set<ContractAddendum>();
    public DbSet<ContractAddendumPriceItem> ContractAddendumPriceItems => Set<ContractAddendumPriceItem>();
    public DbSet<WorkflowDefinition> WorkflowDefinitions => Set<WorkflowDefinition>();
    public DbSet<WorkflowStepDefinition> WorkflowStepDefinitions => Set<WorkflowStepDefinition>();
    public DbSet<WorkflowInstance> WorkflowInstances => Set<WorkflowInstance>();
    public DbSet<WorkflowStepInstance> WorkflowStepInstances => Set<WorkflowStepInstance>();
    public DbSet<WorkflowHistory> WorkflowHistory => Set<WorkflowHistory>();
    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();
    public DbSet<ServiceCategory> ServiceCategories => Set<ServiceCategory>();
    public DbSet<UnitOfMeasure> UnitsOfMeasure => Set<UnitOfMeasure>();
    public DbSet<ServiceCatalogItem> ServiceCatalogItems => Set<ServiceCatalogItem>();
    public DbSet<PriceList> PriceLists => Set<PriceList>();
    public DbSet<PriceItem> PriceItems => Set<PriceItem>();
    public DbSet<ProductionRecord> ProductionRecords => Set<ProductionRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.HasDefaultSchema("public");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(IdentityDbContext).Assembly);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CustomersDbContext).Assembly);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ContractsDbContext).Assembly);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(WorkflowDbContext).Assembly);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(PricingDbContext).Assembly);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ProductionDbContext).Assembly);

        ConfigureCrossModuleRelationships(modelBuilder);
    }

    private static void ConfigureCrossModuleRelationships(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ProductionRecord>().HasOne<Contract>().WithMany()
            .HasForeignKey(x => x.ContractId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ProductionRecord>().HasOne<ServiceCatalogItem>().WithMany()
            .HasForeignKey(x => x.ServiceCatalogItemId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<ProductionRecord>().HasOne<UnitOfMeasure>().WithMany()
            .HasForeignKey(x => x.UnitOfMeasureId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Contract>()
            .HasOne<Customer>()
            .WithMany()
            .HasForeignKey(x => x.CustomerId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_contracts_customers_customer_id");

        modelBuilder.Entity<Contract>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.OwnerUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_contracts_users_owner_user_id");

        modelBuilder.Entity<Contract>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.PaymentOwnerUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_contracts_users_payment_owner_user_id");

        modelBuilder.Entity<ContractAddendum>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.OwnerUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_contract_addenda_users_owner_user_id");

        modelBuilder.Entity<WorkflowStepDefinition>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.AssigneeUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_workflow_step_definitions_users_assignee_user_id");

        modelBuilder.Entity<WorkflowStepDefinition>()
            .HasOne<Role>()
            .WithMany()
            .HasForeignKey(x => x.AssigneeRoleId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_workflow_step_definitions_roles_assignee_role_id");

        modelBuilder.Entity<WorkflowStepDefinition>()
            .HasOne<Department>()
            .WithMany()
            .HasForeignKey(x => x.AssigneeDepartmentId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_workflow_step_definitions_departments_assignee_department_id");

        modelBuilder.Entity<WorkflowInstance>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.StartedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_workflow_instances_users_started_by_user_id");

        modelBuilder.Entity<WorkflowStepInstance>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.AssigneeUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_workflow_step_instances_users_assignee_user_id");

        modelBuilder.Entity<WorkflowStepInstance>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.ActedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_workflow_step_instances_users_acted_by_user_id");

        modelBuilder.Entity<WorkflowHistory>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.ActorUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_workflow_history_users_actor_user_id");

        modelBuilder.Entity<IdempotencyRecord>()
            .HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.UserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_idempotency_records_users_user_id");

        modelBuilder.Entity<PriceList>()
            .HasOne<Customer>()
            .WithMany()
            .HasForeignKey(x => x.CustomerId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_price_lists_customers_customer_id");

        modelBuilder.Entity<PriceList>()
            .HasOne<Contract>()
            .WithMany()
            .HasForeignKey(x => x.ContractId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_price_lists_contracts_contract_id");
    }
}
