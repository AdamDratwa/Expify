// Months are `yyyy-MM` strings. Comparing two of them as text gives their order.

/** Exactly yyyy-MM with month 01-12, in the year range the API accepts (2000-2099). */
const MONTH = /^20\d{2}-(0[1-9]|1[0-2])$/;

const LABEL = new Intl.DateTimeFormat('en-US', { month: 'long', year: 'numeric' });

export function isValidMonth(value: string | null | undefined): value is string {
  return MONTH.test(value ?? '');
}

/** The month of the browser's local date (never UTC: at 00:30 on 1 January it is already January). */
export function currentMonth(now: Date = new Date()): string {
  return toMonth(now.getFullYear(), now.getMonth() + 1);
}

export function previousMonth(month: string): string {
  return addMonths(month, -1);
}

export function nextMonth(month: string): string {
  return addMonths(month, 1);
}

/** "December 2026". */
export function monthLabel(month: string): string {
  const [year, monthNumber] = parts(month);
  return LABEL.format(new Date(year, monthNumber - 1, 1));
}

function addMonths(month: string, delta: number): string {
  const [year, monthNumber] = parts(month);
  const index = year * 12 + (monthNumber - 1) + delta;
  return toMonth(Math.floor(index / 12), (index % 12) + 1);
}

function parts(month: string): [number, number] {
  return [Number(month.slice(0, 4)), Number(month.slice(5, 7))];
}

function toMonth(year: number, monthNumber: number): string {
  return `${String(year).padStart(4, '0')}-${String(monthNumber).padStart(2, '0')}`;
}
