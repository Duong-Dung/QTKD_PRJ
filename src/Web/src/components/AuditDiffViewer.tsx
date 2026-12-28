import React, { useMemo, useState } from 'react';

interface AuditDiffViewerProps {
  beforeJson?: string | null;
  afterJson?: string | null;
}

const SKIP_KEYS = new Set(['RowVersion', 'xmin', 'UpdatedAt', 'CreatedAt']);

function parseSnapshot(raw?: string | null): Record<string, unknown> | null {
  if (!raw || !raw.trim()) return null;
  try {
    const parsed = JSON.parse(raw);
    if (parsed && typeof parsed === 'object' && !Array.isArray(parsed)) {
      return parsed as Record<string, unknown>;
    }
    return null;
  } catch {
    return null;
  }
}

function formatValue(val: unknown): string {
  if (val === undefined || val === null) return '—';
  if (typeof val === 'boolean') return val ? 'Có' : 'Không';
  if (typeof val === 'object') return JSON.stringify(val);
  return String(val);
}

export const AuditDiffViewer: React.FC<AuditDiffViewerProps> = ({
  beforeJson,
  afterJson,
}) => {
  const [showUnchanged, setShowUnchanged] = useState(false);

  const rows = useMemo(() => {
    const before = parseSnapshot(beforeJson);
    const after = parseSnapshot(afterJson);
    const keySet = new Set<string>([
      ...Object.keys(before ?? {}),
      ...Object.keys(after ?? {}),
    ]);
    return Array.from(keySet)
      .filter((key) => !SKIP_KEYS.has(key))
      .sort((a, b) => a.localeCompare(b))
      .map((key) => {
        const bVal = before ? before[key] : undefined;
        const aVal = after ? after[key] : undefined;
        const beforeText = formatValue(bVal);
        const afterText = formatValue(aVal);
        const changed = beforeText !== afterText;
        return { key, beforeText, afterText, changed };
      });
  }, [beforeJson, afterJson]);

  const changedRows = rows.filter((r) => r.changed);
  const displayRows = showUnchanged ? rows : changedRows.length > 0 ? changedRows : rows;

  if (!beforeJson && !afterJson) {
    return (
      <p className="text-xs text-slate-500 italic">
        Không có dữ liệu snapshot trước/sau cho bản ghi này.
      </p>
    );
  }

  return (
    <div className="space-y-2">
      {rows.length > changedRows.length && changedRows.length > 0 && (
        <div className="flex items-center justify-between text-[11px] text-slate-500">
          <span>
            Đang hiển thị <strong>{displayRows.length}</strong>/{rows.length} trường
            {!showUnchanged ? ' (chỉ trường thay đổi)' : ''}
          </span>
          <button
            type="button"
            onClick={() => setShowUnchanged((prev) => !prev)}
            className="font-semibold text-blue-600 hover:underline"
          >
            {showUnchanged ? 'Chỉ hiện trường thay đổi' : 'Hiện tất cả trường'}
          </button>
        </div>
      )}

      <div className="overflow-x-auto rounded-lg border border-slate-200 bg-white">
        <table className="w-full min-w-[520px] border-collapse text-left text-xs">
          <thead className="border-b border-slate-200 bg-slate-50 text-[11px] font-bold uppercase tracking-wider text-slate-500">
            <tr>
              <th className="px-3 py-2 w-44">Trường dữ liệu</th>
              {beforeJson && <th className="px-3 py-2">Trước</th>}
              {afterJson && <th className="px-3 py-2">Sau</th>}
            </tr>
          </thead>
          <tbody className="divide-y divide-slate-100">
            {displayRows.map((row) => (
              <tr
                key={row.key}
                className={row.changed && beforeJson && afterJson ? 'bg-amber-50/40' : ''}
              >
                <td className="px-3 py-2 font-mono text-[11px] font-semibold text-slate-700">
                  {row.key}
                </td>
                {beforeJson && (
                  <td
                    className={`px-3 py-2 break-all text-[11px] ${
                      row.changed ? 'text-rose-700' : 'text-slate-600'
                    }`}
                  >
                    {row.beforeText}
                  </td>
                )}
                {afterJson && (
                  <td
                    className={`px-3 py-2 break-all text-[11px] ${
                      row.changed ? 'text-emerald-700 font-medium' : 'text-slate-600'
                    }`}
                  >
                    {row.afterText}
                  </td>
                )}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </div>
  );
};
