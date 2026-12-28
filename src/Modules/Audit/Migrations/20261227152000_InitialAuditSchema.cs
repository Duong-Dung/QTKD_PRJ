using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Qtkd.Modules.Audit.Persistence;

#nullable disable

namespace Qtkd.Modules.Audit.Migrations;

[DbContext(typeof(AuditDbContext))]
[Migration("20261227152000_InitialAuditSchema")]
public partial class InitialAuditSchema : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            CREATE SCHEMA IF NOT EXISTS audit;

            CREATE TABLE IF NOT EXISTS audit.audit_logs (
                id uuid PRIMARY KEY,
                entity_type character varying(100) NOT NULL,
                entity_id character varying(100) NOT NULL,
                action character varying(50) NOT NULL,
                actor character varying(150) NOT NULL,
                timestamp timestamp with time zone NOT NULL,
                before_json jsonb NULL,
                after_json jsonb NULL,
                note character varying(1000) NULL,
                correlation_id character varying(100) NULL,
                created_at timestamp with time zone NOT NULL,
                updated_at timestamp with time zone NULL
            );

            CREATE INDEX IF NOT EXISTS ix_audit_logs_entity_type_entity_id
                ON audit.audit_logs (entity_type, entity_id);

            CREATE INDEX IF NOT EXISTS ix_audit_logs_timestamp
                ON audit.audit_logs (timestamp);

            CREATE INDEX IF NOT EXISTS ix_audit_logs_entity_type_entity_id_timestamp
                ON audit.audit_logs (entity_type, entity_id, timestamp);

            CREATE OR REPLACE FUNCTION audit.prevent_audit_logs_mutation()
            RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                RAISE EXCEPTION 'audit.audit_logs is append-only; % is not permitted.', TG_OP;
            END;
            $$;

            DO $$
            BEGIN
                IF NOT EXISTS (
                    SELECT 1
                    FROM pg_trigger
                    WHERE tgname = 'trg_audit_logs_immutable'
                ) THEN
                    CREATE TRIGGER trg_audit_logs_immutable
                    BEFORE UPDATE OR DELETE ON audit.audit_logs
                    FOR EACH ROW
                    EXECUTE FUNCTION audit.prevent_audit_logs_mutation();
                END IF;
            END $$;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            DROP TRIGGER IF EXISTS trg_audit_logs_immutable ON audit.audit_logs;
            DROP FUNCTION IF EXISTS audit.prevent_audit_logs_mutation();
            DROP TABLE IF EXISTS audit.audit_logs;
            """);
    }
}
