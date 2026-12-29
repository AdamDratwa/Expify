// Money on the client is integer grosz, so sums are exact (0.1 + 0.2 is not 0.3 in floating point).

const AMOUNT = /^([+-])?(\d{1,9})(?:[.,](\d{1,2}))?$/;

/** Parses "12,30", "12.30" or "-1.5" into grosz, or returns null for anything else. */
export function parseGrosz(text: string | null | undefined): number | null {
  const match = AMOUNT.exec((text ?? '').trim());
  if (!match) {
    return null;
  }
  const grosz = Number(match[2]) * 100 + Number((match[3] ?? '').padEnd(2, '0'));
  return match[1] === '-' ? -grosz : grosz;
}

/** Grosz as a JSON-ready amount with at most 2 decimals. */
export function groszToAmount(grosz: number): number {
  return Number((grosz / 100).toFixed(2));
}

/** An API amount as text for an amount input, or '' when missing. */
export function amountToText(amount: number | null | undefined): string {
  return amount == null || !Number.isFinite(amount)
    ? ''
    : (Math.round(amount * 100) / 100).toFixed(2);
}

export function formatGrosz(grosz: number): string {
  return `${(grosz / 100).toFixed(2)} PLN`;
}

export function formatAmount(amount: number): string {
  return formatGrosz(Math.round(amount * 100));
}
