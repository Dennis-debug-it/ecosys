import type { IsoDate } from "../api/types";

const moneyFormats = new Map<number, Intl.NumberFormat>();

/** Amounts as accountants read them: thousands separators, fixed decimals, negatives in brackets. */
export function money(value: number | null | undefined, decimals = 2): string {
  if (value === null || value === undefined) return "";
  let format = moneyFormats.get(decimals);
  if (!format) {
    format = new Intl.NumberFormat("en-KE", { minimumFractionDigits: decimals, maximumFractionDigits: decimals });
    moneyFormats.set(decimals, format);
  }
  const text = format.format(Math.abs(value));
  return value < 0 ? `(${text})` : text;
}

/** A blank for zero, as on printed ledgers. */
export function moneyOrBlank(value: number | null | undefined, decimals = 2): string {
  return value ? money(value, decimals) : "";
}

const dateFormat = new Intl.DateTimeFormat("en-GB", { day: "2-digit", month: "short", year: "numeric", timeZone: "UTC" });

export function date(value: IsoDate | null | undefined): string {
  if (!value) return "";
  return dateFormat.format(new Date(`${value.slice(0, 10)}T00:00:00Z`));
}

export function dateTime(value: string | null | undefined): string {
  if (!value) return "";
  return new Intl.DateTimeFormat("en-GB", { dateStyle: "medium", timeStyle: "short" }).format(new Date(value));
}

/** Today in East Africa Time, as yyyy-mm-dd. */
export function today(): IsoDate {
  return new Intl.DateTimeFormat("en-CA", { timeZone: "Africa/Nairobi" }).format(new Date());
}

export function startOfYear(value: IsoDate): IsoDate {
  return `${value.slice(0, 4)}-01-01`;
}

/** Parses user input such as "1,250.50"; returns NaN for anything else. */
export function parseAmount(text: string): number {
  const cleaned = text.replace(/,/g, "").trim();
  if (cleaned === "") return 0;
  return /^-?\d+(\.\d+)?$/.test(cleaned) ? Number(cleaned) : Number.NaN;
}

/** Sums amounts in minor units, so 0.1 + 0.2 shows as 0.30, not 0.30000000000000004. */
export function sum(values: number[], decimals = 2): number {
  const factor = 10 ** decimals;
  return values.reduce((total, v) => total + Math.round(v * factor), 0) / factor;
}

export function humanize(value: string): string {
  return value.replace(/([a-z])([A-Z0-9])/g, "$1 $2").replace(/^./, (c) => c.toUpperCase());
}
