import type { GridDataType } from './protocol';

/**
 * Formatting for the subset of .NET format strings in the protocol:
 * `N<d>` grouped number with d decimals, `F<d>` fixed decimals, `P<d>` percent (0.25 → 25%), `D` plain integer
 * (`D<n>` zero-pads to n digits), otherwise a date pattern using the tokens `yyyy MM dd HH mm ss` (other
 * characters are literal; `'quoted'` text and `\x` escapes are literal too).
 */
export interface FormatOptions {
  /** Column data type; a format on a date/dateTime column is always treated as a date pattern. */
  dataType?: GridDataType;
  /** Locale for number formats. Default 'en-US' (stable across server and browser). */
  locale?: string;
}

export type ValueFormatter = (value: unknown) => string;

const NUMERIC_FORMAT = /^([NnFfPpDd])(\d{0,2})$/;

/** Builds a formatter for a protocol format string. Returns undefined for an empty format. */
export function createFormatter(format: string | null | undefined, options: FormatOptions = {}): ValueFormatter | undefined {
  if (!format) return undefined;
  const isDateType = options.dataType === 'date' || options.dataType === 'dateTime';
  const numeric = isDateType ? null : NUMERIC_FORMAT.exec(format);
  if (numeric) return numberFormatter(numeric[1].toUpperCase(), numeric[2], options.locale ?? 'en-US');
  const tokens = tokenizeDatePattern(format);
  return (value) => formatDate(value, tokens);
}

/** One-off formatting helper (prefer `createFormatter` in hot paths). */
export function formatValue(value: unknown, format: string | null | undefined, options: FormatOptions = {}): string {
  const formatter = createFormatter(format, options);
  if (formatter) return formatter(value);
  return value === null || value === undefined ? '' : String(value);
}

function numberFormatter(kind: string, digitsText: string, locale: string): ValueFormatter {
  const digits = digitsText === '' ? undefined : Number(digitsText);
  let nf: Intl.NumberFormat;
  switch (kind) {
    case 'N':
      nf = new Intl.NumberFormat(locale, fixed(digits ?? 2, true));
      break;
    case 'F':
      nf = new Intl.NumberFormat(locale, fixed(digits ?? 2, false));
      break;
    case 'P':
      nf = new Intl.NumberFormat(locale, { ...fixed(digits ?? 2, true), style: 'percent' });
      break;
    default: // 'D'
      nf = new Intl.NumberFormat(locale, {
        maximumFractionDigits: 0,
        useGrouping: false,
        minimumIntegerDigits: digits && digits > 0 ? Math.min(digits, 21) : 1,
      });
      break;
  }
  return (value) => {
    if (value === null || value === undefined || value === '') return '';
    const n = typeof value === 'number' ? value : Number(value);
    if (!Number.isFinite(n)) return String(value);
    return nf.format(kind === 'D' ? Math.trunc(n) : n);
  };
}

function fixed(digits: number, grouping: boolean): Intl.NumberFormatOptions {
  return { minimumFractionDigits: digits, maximumFractionDigits: digits, useGrouping: grouping };
}

type DateToken = { kind: 'yyyy' | 'MM' | 'dd' | 'HH' | 'mm' | 'ss' } | { kind: 'literal'; text: string };

const DATE_TOKENS = ['yyyy', 'MM', 'dd', 'HH', 'mm', 'ss'] as const;

function tokenizeDatePattern(pattern: string): DateToken[] {
  const tokens: DateToken[] = [];
  const literal = (text: string) => {
    const last = tokens[tokens.length - 1];
    if (last && last.kind === 'literal') last.text += text;
    else tokens.push({ kind: 'literal', text });
  };
  let i = 0;
  while (i < pattern.length) {
    const ch = pattern[i];
    if (ch === '\\' && i + 1 < pattern.length) {
      literal(pattern[i + 1]);
      i += 2;
      continue;
    }
    if (ch === "'" || ch === '"') {
      const end = pattern.indexOf(ch, i + 1);
      const stop = end === -1 ? pattern.length : end;
      literal(pattern.slice(i + 1, stop));
      i = stop + 1;
      continue;
    }
    const token = DATE_TOKENS.find((t) => pattern.startsWith(t, i));
    if (token) {
      tokens.push({ kind: token });
      i += token.length;
      continue;
    }
    literal(ch);
    i += 1;
  }
  return tokens;
}

interface DateParts {
  yyyy: string;
  MM: string;
  dd: string;
  HH: string;
  mm: string;
  ss: string;
}

const ISO = /^(\d{4})-(\d{2})-(\d{2})(?:[T ](\d{2}):(\d{2})(?::(\d{2}))?(?:\.\d+)?)?(Z|[+-]\d{2}:?\d{2})?$/;

const pad = (n: number, width = 2) => String(n).padStart(width, '0');

/** Reads wire date/dateTime values. Values without an offset are shown as-is; UTC/offset values in local time. */
export function parseDateParts(value: unknown): DateParts | undefined {
  if (value instanceof Date) return Number.isNaN(value.getTime()) ? undefined : localParts(value);
  if (typeof value !== 'string') return undefined;
  const m = ISO.exec(value.trim());
  if (!m) {
    return undefined;
  }
  if (m[7]) {
    const date = new Date(value);
    return Number.isNaN(date.getTime()) ? undefined : localParts(date);
  }
  return { yyyy: m[1], MM: m[2], dd: m[3], HH: m[4] ?? '00', mm: m[5] ?? '00', ss: m[6] ?? '00' };
}

function localParts(d: Date): DateParts {
  return {
    yyyy: pad(d.getFullYear(), 4),
    MM: pad(d.getMonth() + 1),
    dd: pad(d.getDate()),
    HH: pad(d.getHours()),
    mm: pad(d.getMinutes()),
    ss: pad(d.getSeconds()),
  };
}

function formatDate(value: unknown, tokens: DateToken[]): string {
  if (value === null || value === undefined || value === '') return '';
  const parts = parseDateParts(value);
  if (!parts) return String(value);
  let out = '';
  for (const t of tokens) out += t.kind === 'literal' ? t.text : parts[t.kind];
  return out;
}
