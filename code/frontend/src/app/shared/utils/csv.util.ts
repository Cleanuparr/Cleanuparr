export function buildCsv(header: readonly string[], rows: readonly (readonly unknown[])[]): string {
  return [header, ...rows].map((row) => row.map(escapeField).join(',')).join('\n');
}

function escapeField(value: unknown): string {
  if (value === null || value === undefined) {
    return '""';
  }
  return `"${String(value).replace(/"/g, '""')}"`;
}
