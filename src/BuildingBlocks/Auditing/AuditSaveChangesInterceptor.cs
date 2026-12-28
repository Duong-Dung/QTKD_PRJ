using System.Data;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;

namespace Qtkd.BuildingBlocks.Auditing;

/// <summary>
/// Tự động ghi snapshot JSON bất biến (BeforeJson / AfterJson) vào bảng <c>audit.audit_logs</c>
/// trong cùng connection và transaction của lần SaveChanges (TASK-110).
/// </summary>
public sealed class AuditSaveChangesInterceptor(IHttpContextAccessor? httpContextAccessor = null)
    : SaveChangesInterceptor
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false
    };

    private static readonly HashSet<string> AuditedEntityNames = new(StringComparer.Ordinal)
    {
        "Contract",
        "ContractAddendum",
        "ContractAttachment",
        "PriceList",
        "PriceItem",
        "PaymentStatement",
        "PaymentLine",
        "EsignSession"
    };

    private static readonly HashSet<string> IgnoredPropertyNames = new(StringComparer.Ordinal)
    {
        "RowVersion",
        "xmin"
    };

    private readonly ConditionalWeakTable<DbContext, List<PendingAuditEntry>> _pending = new();

    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData,
        InterceptionResult<int> result)
    {
        CapturePendingEntries(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        CapturePendingEntries(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        var entries = TakePendingEntries(eventData.Context);
        if (entries is { Count: > 0 } && eventData.Context is { } db && IsSupportedRelationalProvider(db))
        {
            WriteEntriesSync(db, entries);
        }

        return base.SavedChanges(eventData, result);
    }

    public override async ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData,
        int result,
        CancellationToken cancellationToken = default)
    {
        var entries = TakePendingEntries(eventData.Context);
        if (entries is { Count: > 0 } && eventData.Context is { } db && IsSupportedRelationalProvider(db))
        {
            await WriteEntriesAsync(db, entries, cancellationToken);
        }

        return await base.SavedChangesAsync(eventData, result, cancellationToken);
    }

    private static bool IsSupportedRelationalProvider(DbContext db) =>
        db.Database.IsRelational()
        && db.Database.ProviderName is { Length: > 0 } provider
        && !provider.Contains("InMemory", StringComparison.OrdinalIgnoreCase);

    public override void SaveChangesFailed(DbContextErrorEventData eventData)
    {
        TakePendingEntries(eventData.Context);
        base.SaveChangesFailed(eventData);
    }

    public override Task SaveChangesFailedAsync(
        DbContextErrorEventData eventData,
        CancellationToken cancellationToken = default)
    {
        TakePendingEntries(eventData.Context);
        return base.SaveChangesFailedAsync(eventData, cancellationToken);
    }

    private void CapturePendingEntries(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        var buffer = BuildPendingEntries(context);
        _pending.Remove(context);
        if (buffer.Count > 0)
        {
            _pending.Add(context, buffer);
        }
    }

    internal List<PendingAuditEntry> BuildPendingEntries(DbContext context)
    {
        var (actor, correlationId) = ResolveRequestContext();
        var now = DateTimeOffset.UtcNow;
        var buffer = new List<PendingAuditEntry>();

        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
            {
                continue;
            }

            var entityTypeName = entry.Metadata.ClrType.Name;
            if (!AuditedEntityNames.Contains(entityTypeName))
            {
                continue;
            }

            var entityId = ExtractPrimaryKey(entry);
            string? beforeJson = null;
            string? afterJson = null;
            string action;

            if (entry.State == EntityState.Added)
            {
                action = "Create";
                afterJson = SerializeValues(entry, useOriginal: false);
            }
            else if (entry.State == EntityState.Deleted)
            {
                action = "Delete";
                beforeJson = SerializeValues(entry, useOriginal: true);
            }
            else
            {
                var hasMeaningfulChange = entry.Properties.Any(p =>
                    p.IsModified
                    && !IgnoredPropertyNames.Contains(p.Metadata.Name)
                    && !Equals(p.OriginalValue, p.CurrentValue));

                if (!hasMeaningfulChange)
                {
                    continue;
                }

                action = ResolveUpdateAction(entry);
                beforeJson = SerializeValues(entry, useOriginal: true);
                afterJson = SerializeValues(entry, useOriginal: false);
            }

            buffer.Add(new PendingAuditEntry(
                EntityType: entityTypeName,
                EntityId: entityId,
                Action: action,
                Actor: actor,
                Timestamp: now,
                BeforeJson: beforeJson,
                AfterJson: afterJson,
                CorrelationId: correlationId));
        }

        return buffer;
    }

    private List<PendingAuditEntry>? TakePendingEntries(DbContext? context)
    {
        if (context is null)
        {
            return null;
        }

        if (_pending.TryGetValue(context, out var entries))
        {
            _pending.Remove(context);
            return entries;
        }

        return null;
    }

    private static string ResolveUpdateAction(EntityEntry entry)
    {
        var statusProp = entry.Properties.FirstOrDefault(p =>
            string.Equals(p.Metadata.Name, "Status", StringComparison.Ordinal));
        if (statusProp is null || !statusProp.IsModified || Equals(statusProp.OriginalValue, statusProp.CurrentValue))
        {
            return "Update";
        }

        var nextStatus = statusProp.CurrentValue?.ToString();
        return nextStatus switch
        {
            "Approved" => "Approve",
            "Rejected" => "Reject",
            _ => "Transition"
        };
    }

    private static string ExtractPrimaryKey(EntityEntry entry)
    {
        var pk = entry.Metadata.FindPrimaryKey();
        if (pk is null || pk.Properties.Count == 0)
        {
            return string.Empty;
        }

        var values = pk.Properties.Select(p => entry.Property(p.Name).CurrentValue?.ToString() ?? string.Empty);
        return string.Join("|", values);
    }

    private static string SerializeValues(EntityEntry entry, bool useOriginal)
    {
        var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var prop in entry.Properties)
        {
            var name = prop.Metadata.Name;
            if (IgnoredPropertyNames.Contains(name))
            {
                continue;
            }

            var value = useOriginal ? prop.OriginalValue : prop.CurrentValue;
            if (value is not null && value.GetType().IsEnum)
            {
                value = value.ToString();
            }

            dict[name] = value;
        }

        return JsonSerializer.Serialize(dict, JsonOptions);
    }

    private (string Actor, string? CorrelationId) ResolveRequestContext()
    {
        var httpContext = httpContextAccessor?.HttpContext;
        if (httpContext is null)
        {
            return ("system", null);
        }

        var user = httpContext.User;
        var actor = user?.FindFirstValue(ClaimTypes.Name)
                    ?? user?.FindFirstValue("full_name")
                    ?? user?.FindFirstValue("username")
                    ?? user?.FindFirstValue(ClaimTypes.NameIdentifier)
                    ?? user?.FindFirstValue("sub")
                    ?? "system";

        var correlationId = httpContext.Request.Headers["X-Correlation-Id"].FirstOrDefault()
                            ?? httpContext.TraceIdentifier;

        return (actor.Length > 150 ? actor[..150] : actor,
                correlationId is { Length: > 100 } ? correlationId[..100] : correlationId);
    }

    private static async Task WriteEntriesAsync(
        DbContext db,
        IReadOnlyList<PendingAuditEntry> entries,
        CancellationToken ct)
    {
        var connection = db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose)
        {
            await connection.OpenAsync(ct);
        }

        try
        {
            var currentTx = db.Database.CurrentTransaction?.GetDbTransaction();
            foreach (var item in entries)
            {
                await using var cmd = connection.CreateCommand();
                cmd.Transaction = currentTx;
                PopulateInsertCommand(cmd, item);
                await cmd.ExecuteNonQueryAsync(ct);
            }
        }
        finally
        {
            if (shouldClose && connection.State == ConnectionState.Open)
            {
                await connection.CloseAsync();
            }
        }
    }

    private static void WriteEntriesSync(DbContext db, IReadOnlyList<PendingAuditEntry> entries)
    {
        var connection = db.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose)
        {
            connection.Open();
        }

        try
        {
            var currentTx = db.Database.CurrentTransaction?.GetDbTransaction();
            foreach (var item in entries)
            {
                using var cmd = connection.CreateCommand();
                cmd.Transaction = currentTx;
                PopulateInsertCommand(cmd, item);
                cmd.ExecuteNonQuery();
            }
        }
        finally
        {
            if (shouldClose && connection.State == ConnectionState.Open)
            {
                connection.Close();
            }
        }
    }

    private static void PopulateInsertCommand(System.Data.Common.DbCommand cmd, PendingAuditEntry item)
    {
        cmd.CommandText = """
            INSERT INTO audit.audit_logs (
                id, entity_type, entity_id, action, actor,
                timestamp, before_json, after_json, note, correlation_id,
                created_at, updated_at
            )
            VALUES (
                @id, @entityType, @entityId, @action, @actor,
                @timestamp, @beforeJson, @afterJson, @note, @correlationId,
                @createdAt, @updatedAt
            );
            """;

        AddParameter(cmd, "id", Guid.CreateVersion7());
        AddParameter(cmd, "entityType", item.EntityType);
        AddParameter(cmd, "entityId", item.EntityId);
        AddParameter(cmd, "action", item.Action);
        AddParameter(cmd, "actor", item.Actor);
        AddParameter(cmd, "timestamp", item.Timestamp.ToUniversalTime());

        if (cmd is NpgsqlCommand)
        {
            cmd.Parameters.Add(new NpgsqlParameter("beforeJson", NpgsqlDbType.Jsonb)
            {
                Value = (object?)item.BeforeJson ?? DBNull.Value
            });
            cmd.Parameters.Add(new NpgsqlParameter("afterJson", NpgsqlDbType.Jsonb)
            {
                Value = (object?)item.AfterJson ?? DBNull.Value
            });
        }
        else
        {
            AddParameter(cmd, "beforeJson", (object?)item.BeforeJson ?? DBNull.Value);
            AddParameter(cmd, "afterJson", (object?)item.AfterJson ?? DBNull.Value);
        }

        AddParameter(cmd, "note", DBNull.Value);
        AddParameter(cmd, "correlationId", (object?)item.CorrelationId ?? DBNull.Value);
        AddParameter(cmd, "createdAt", item.Timestamp.ToUniversalTime());
        AddParameter(cmd, "updatedAt", DBNull.Value);
    }

    private static void AddParameter(System.Data.Common.DbCommand cmd, string name, object value)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.Value = value;
        cmd.Parameters.Add(p);
    }

    internal sealed record PendingAuditEntry(
        string EntityType,
        string EntityId,
        string Action,
        string Actor,
        DateTimeOffset Timestamp,
        string? BeforeJson,
        string? AfterJson,
        string? CorrelationId);
}
