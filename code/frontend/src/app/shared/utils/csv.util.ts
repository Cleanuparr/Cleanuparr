const FORMULA_START = /^[=+\-@\t\r]/;

export function buildCsv(header: readonly string[], rows: readonly (readonly unknown[])[]): string {
  const escapedHeader = header.map((value) => escapeField(value, false));
  const escapedRows = rows.map((row) => row.map((value) => escapeField(value, true)));
  return [escapedHeader, ...escapedRows].map((row) => row.join(',')).join('\n');
}

function escapeField(value: unknown, guardFormula: boolean): string {
  if (value === null || value === undefined) {
    return '""';
  }
  let text = String(value);
  // Spreadsheets evaluate a leading formula marker as a formula even inside quotes.
  if (guardFormula && typeof value === 'string' && FORMULA_START.test(text)) {
    text = `'${text}`;
  }
  return `"${text.replace(/"/g, '""')}"`;
}
