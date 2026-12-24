// A row's text: what it's shown by, its key and its page's path, and a field's value as text (numbers, money and
// dates in the locale, customize.tsx's or the browser's).
import { customize, fieldNamed } from "./config.ts";
import type { Field, Row, Table } from "./types.ts";

const numbers = new Map<string, Intl.NumberFormat>();
const formatter = (key: string, make: () => Intl.NumberFormat) => {
  let format = numbers.get(key);
  if (!format) numbers.set(key, (format = make()));
  return format;
};

const locale = () => customize().locale;

/** A number, or one the API has as text (its field is exact): every digit is shown, which JavaScript's numbers would
 * round. */
export type Numeric = number | string;

// Intl formats a number's text exactly (its types know that as `${number}`)
const text = (value: Numeric) => value as number;

// the decimal places a value has (0.0001: 4; 1e-7: 7)
function places(value: Numeric): number {
  const [, fraction = "", exponent = "0"] = /^[-+]?\d*\.?(\d*?)0*(?:e([-+]?\d+))?$/i.exec(String(value)) ?? [];
  return Math.min(Math.max(fraction.length - Number(exponent), 0), 100);
}

export function formatInteger(value: Numeric, grouped = true): string {
  return grouped ? formatter("integer", () => new Intl.NumberFormat(locale(), { maximumFractionDigits: 0 })).format(text(value)) : String(value);
}

/** A number with the decimal places it has (as many as its column keeps). A double's noise after its 15 digits isn't
 * shown: 0.1 + 0.2 is 0.3. */
export function formatDecimal(value: Numeric, scale?: number): string {
  const most = scale ?? places(typeof value === "number" ? Number(value.toPrecision(15)) : value);
  return formatter(`decimal:${most}`, () =>
    new Intl.NumberFormat(locale(), { minimumFractionDigits: 0, maximumFractionDigits: most })).format(text(value));
}

/** An amount, with its currency's decimal places and more where it has them: a fee of 0.0049 is $0.0049, not $0.00. */
export function formatMoney(value: Numeric): string {
  const currency = customize().currency ?? "USD";
  const usual = formatter(`money:${currency}`, () => new Intl.NumberFormat(locale(), { style: "currency", currency }));
  const most = places(value);
  if (most <= (usual.resolvedOptions().maximumFractionDigits ?? 2)) return usual.format(text(value));
  return formatter(`money:${currency}:${most}`, () => new Intl.NumberFormat(locale(), { style: "currency", currency, maximumFractionDigits: most })).format(text(value));
}

/** Whether a value is a number, or the text of one (an exact field's). */
export const isNumber = (field: Field, value: unknown): value is Numeric =>
  typeof value === "number" || (field.exact === true && typeof value === "string" && /^-?\d+(\.\d+)?$/.test(value));

/** A compact count: 1.2K. */
export function formatCount(value: number): string {
  return value < 10000 ? formatInteger(value) : formatter("compact", () => new Intl.NumberFormat(locale(), { notation: "compact" })).format(value);
}

/** A date or time from the API (ISO 8601), as a Date; undefined where it isn't one. One without a time zone is the
 * browser's time, or for a UTC field (utc), UTC. */
export function parseDate(value: unknown, utc = false): Date | undefined {
  if (typeof value !== "string" || !value) return undefined;
  const text = /^\d{4}-\d{2}-\d{2}$/.test(value) ? value + "T00:00:00" : value;
  const date = new Date(utc && !/(Z|[+-]\d{2}:?\d{2})$/i.test(text) ? text + "Z" : text);
  return Number.isNaN(date.getTime()) ? undefined : date;
}

export function formatDate(date: Date, withTime: boolean): string {
  return date.toLocaleString(locale(), withTime
    ? { year: "numeric", month: "short", day: "numeric", hour: "numeric", minute: "2-digit" }
    : { year: "numeric", month: "short", day: "numeric" });
}

const relative = () => new Intl.RelativeTimeFormat(locale(), { numeric: "auto" });

/** How long ago (or from now): 3 days ago, in 2 hours. */
export function formatRelative(date: Date, now = new Date()): string {
  const seconds = (date.getTime() - now.getTime()) / 1000;
  const units: [Intl.RelativeTimeFormatUnit, number][] = [["year", 31536000], ["month", 2592000], ["week", 604800], ["day", 86400], ["hour", 3600], ["minute", 60]];
  for (const [unit, size] of units)
    if (Math.abs(seconds) >= size) return relative().format(Math.round(seconds / size), unit);
  return relative().format(Math.round(seconds), "second");
}

/** A field's value as text: "" for nothing. */
export function formatValue(field: Field, value: unknown): string {
  if (value === null || value === undefined || value === "") return "";
  if (Array.isArray(value)) return value.map((item) => (item === null || item === undefined ? "∅" : String(item))).join(", ");
  switch (field.kind) {
    case "integer":
      return isNumber(field, value) ? formatInteger(value, !field.mono) : String(value);
    case "decimal":
      return isNumber(field, value) ? formatDecimal(value, field.scale) : String(value);
    case "money":
      return isNumber(field, value) ? formatMoney(value) : String(value);
    case "boolean":
      return value ? "Yes" : "No";
    case "date":
    case "datetime": {
      const date = parseDate(value);
      return date ? formatDate(date, field.kind === "datetime") : String(value);
    }
    case "binary": {
      if (typeof value !== "string" || field.key) return String(value);
      const bytes = Math.floor((value.replace(/=+$/, "").length * 3) / 4); // base64: four characters for three
      return `${formatInteger(bytes)} byte${bytes === 1 ? "" : "s"}`;
    }
    case "set":
      return String(value).split(",").join(", ");
    default:
      return String(value);
  }
}

/** A label in a sentence: in lower case, but for what's an acronym (Category ID: category ID). */
export const lower = (label: string) => label.split(" ").map((word) => (/^[A-Z0-9]{2,}$/.test(word) ? word : word.toLowerCase())).join(" ");

// ---- rows ----

/** The fields of a row's key, and their values (what get, update and delete take). */
export function keyOf(table: Table, row: Row): Row {
  return Object.fromEntries(table.key.map((name) => [name, row[name]]));
}

/** The key as text: BD-01, or 1001 · 2. */
export function keyText(table: Table, row: Row): string {
  return table.key.map((name) => String(row[name] ?? "")).join(" · ");
}

/** Compare the parts themselves. A text key can contain the separator used to display composite keys. */
export function sameRow(table: Table, left: Row, right: Row): boolean {
  return table.key.every((name) => String(left[name]) === String(right[name]));
}

/** What a row is shown by: its display fields (Pelican; Adam Barr), or its key (#1001 for a number). */
export function rowLabel(table: Table, row: Row): string {
  const shown = table.display.map((name) => row[name]).filter((value) => value !== null && value !== undefined && value !== "").join(" ");
  if (shown) return shown;
  const field = table.key.length === 1 ? fieldNamed(table, table.key[0]) : undefined;
  if (field && isNumber(field, row[field.name])) return "#" + String(row[field.name]);
  return keyText(table, row) || table.singular;
}

/** A row's title on its page: what it's shown by, or the table's singular and its key (Order #1001). */
export function rowTitle(table: Table, row: Row): string {
  return table.display.length && table.display.some((name) => row[name] !== null && row[name] !== undefined && row[name] !== "")
    ? rowLabel(table, row)
    : `${table.singular} ${rowLabel(table, row)}`;
}

/** A row's page: /products/BD-01, /line-items/1001/2. A key that's a word the addresses have (new) is behind by-key:
 * /categories/by-key/new. */
export function rowPath(table: Table, row: Row): string {
  const word = table.key.length === 1 && ["new", "by-key"].includes(String(row[table.key[0]]));
  return "/" + table.name + (word ? "/by-key" : "") + table.key.map((name) => "/" + encodeURIComponent(String(row[name] ?? ""))).join("");
}

/** A field's value from its text (an address's, a form's), as the API has it: a number as a number, or as text where
 * the field is exact. */
export function fromText(field: Field | undefined, text: string): unknown {
  if (field?.kind === "boolean" && (text === "true" || text === "false")) return text === "true";
  if (!field || !isNumeric(field) || field.exact || text.trim() === "") return text;
  const number = Number(text);
  return Number.isNaN(number) ? text : number;
}

/** A row's key from its page's parameters, as the key's types have it. */
export function keyFromParams(table: Table, params: Record<string, string>): Row {
  return Object.fromEntries(table.key.map((name) => [name, fromText(fieldNamed(table, name), params[name] ?? "")]));
}

/** A value to find a row by, as text that's the same whatever the column's type: a bigint's "42" for an int's 42, 2.5
 * for 2.50. */
export function sameKey(field: Field | undefined, value: unknown): string {
  const text = String(value);
  return field && isNumeric(field) && text.includes(".") && !/e/i.test(text) ? text.replace(/\.?0+$/, "") : text;
}

/** Whether a field is a number (right-aligned, in tabular figures). */
export const isNumeric = (field: Field) => field.kind === "integer" || field.kind === "decimal" || field.kind === "money";

/** A field's description for a form: what it takes. */
export function describeField(field: Field): string {
  switch (field.kind) {
    case "integer": return "A whole number";
    case "decimal": return field.scale !== undefined ? `A number, up to ${field.scale} decimal place${field.scale === 1 ? "" : "s"}` : "A number";
    case "money": return field.scale !== undefined ? `An amount, up to ${field.scale} decimal place${field.scale === 1 ? "" : "s"}` : "An amount";
    case "email": return "An email address";
    case "phone": return "A phone number";
    case "url": return "A web address";
    case "uuid": return "A GUID";
    case "date": return "A date";
    case "datetime": return field.utc ? "A date and time, UTC" : "A date and time";
    case "time": return field.utc ? "A time of day, UTC" : "A time of day";
    case "json": return "JSON";
    case "binary": return "Base64";
    case "bits": return field.minLength !== undefined && field.minLength === field.maxLength ? `${field.minLength} bits, 0 or 1` : field.maxLength !== undefined ? `Up to ${field.maxLength} bits, 0 or 1` : "Bits, 0 or 1";
    case "enum": return "One of its values";
    case "set": return "Any of its values";
    case "list": return field.options ? "Any of its values" : field.items === "integer" ? "Whole numbers: Enter or a comma adds one" : field.items === "decimal" ? "Numbers: Enter or a comma adds one" : "Enter adds an item";
    default: return "";
  }
}
