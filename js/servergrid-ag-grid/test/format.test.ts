import { describe, expect, it } from 'vitest';
import { createFormatter, formatValue } from '../src';

describe('number formats', () => {
  it('N<d> groups with fixed decimals', () => {
    expect(formatValue(1234567.891, 'N2')).toBe('1,234,567.89');
    expect(formatValue(1234567.5, 'N0')).toBe('1,234,568');
    expect(formatValue(12, 'N')).toBe('12.00');
  });
  it('F<d> fixed without grouping', () => {
    expect(formatValue(1234.5, 'F2')).toBe('1234.50');
    expect(formatValue(1234.5678, 'F1')).toBe('1234.6');
  });
  it('P<d> percent of a fraction', () => {
    expect(formatValue(0.25, 'P0')).toBe('25%');
    expect(formatValue(0.12345, 'P1')).toBe('12.3%');
  });
  it('D plain integer, D<n> zero-padded', () => {
    expect(formatValue(100001, 'D')).toBe('100001');
    expect(formatValue(42, 'D5')).toBe('00042');
  });
  it('handles null, blanks and non-numbers', () => {
    expect(formatValue(null, 'N2')).toBe('');
    expect(formatValue(undefined, 'N2')).toBe('');
    expect(formatValue('abc', 'N2')).toBe('abc');
    expect(formatValue('12.5', 'N1')).toBe('12.5');
  });
  it('honours the locale option', () => {
    expect(formatValue(1234.5, 'N2', { locale: 'de-DE' })).toBe('1.234,50');
  });
});

describe('date patterns', () => {
  it('formats dates and date-times textually (no timezone shift)', () => {
    expect(formatValue('2024-03-01', 'dd/MM/yyyy')).toBe('01/03/2024');
    expect(formatValue('2024-03-01T14:05:09', 'yyyy-MM-dd HH:mm')).toBe('2024-03-01 14:05');
    expect(formatValue('2024-03-01T14:05:09.1234567', 'HH:mm:ss')).toBe('14:05:09');
    expect(formatValue('2024-03-01', 'yyyy-MM-dd HH:mm:ss')).toBe('2024-03-01 00:00:00');
  });
  it('keeps other characters and quoted text literal', () => {
    expect(formatValue('2024-03-01T14:05:00', "yyyy.MM.dd 'at' HH\\h")).toBe('2024.03.01 at 14h');
  });
  it('treats any format on a date column as a pattern', () => {
    expect(createFormatter('D', { dataType: 'date' })!('2024-03-01')).toBe('D');
  });
  it('converts UTC values to local time', () => {
    const d = new Date('2024-03-01T14:05:00Z');
    const expected = `${String(d.getHours()).padStart(2, '0')}:${String(d.getMinutes()).padStart(2, '0')}`;
    expect(formatValue('2024-03-01T14:05:00Z', 'HH:mm')).toBe(expected);
  });
  it('returns unparseable values as-is and blanks as empty', () => {
    expect(formatValue('not a date', 'yyyy')).toBe('not a date');
    expect(formatValue(null, 'yyyy')).toBe('');
  });
});
