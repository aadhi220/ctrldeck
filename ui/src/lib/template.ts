// State paths ("mic.muted", "volume.sessions.0.level") and label templates ("{stats.cpuLoad:pct}").

export const MISSING = '–';

/** Value at a dotted path, or undefined. Array indices are numeric segments. */
export function getPath(root: unknown, path: string): unknown {
  let cur: unknown = root;
  for (const part of path.split('.')) {
    if (cur === null || cur === undefined) return undefined;
    if (Array.isArray(cur)) {
      if (!/^\d+$/.test(part)) return undefined;
      cur = cur[Number(part)];
    } else if (typeof cur === 'object') {
      if (!Object.prototype.hasOwnProperty.call(cur, part)) return undefined;
      cur = (cur as Record<string, unknown>)[part];
    } else {
      return undefined;
    }
  }
  return cur;
}

/** True only for a boolean true at the path (same rule as the hub). */
export function getBool(root: unknown, path: string | undefined): boolean {
  return path ? getPath(root, path) === true : false;
}

/** Formats one value: pct (0..1 → "42%"), int (rounded), a digit (that many decimals). */
export function formatValue(value: unknown, format?: string): string {
  if (value === undefined || value === null || typeof value === 'object') return MISSING;
  if (!format) {
    if (typeof value === 'number') return Number.isInteger(value) ? String(value) : String(Math.round(value * 100) / 100);
    return String(value);
  }
  if (typeof value !== 'number' || !Number.isFinite(value)) return format === 'pct' || format === 'int' || /^\d$/.test(format) ? MISSING : String(value);
  if (format === 'pct') return `${Math.round(value * 100)}%`;
  if (format === 'int') return String(Math.round(value));
  if (/^\d$/.test(format)) return value.toFixed(Number(format));
  return String(value);
}

const TEMPLATE = /\{([^{}:]+)(?::([^{}]+))?\}/g;

/** Replaces every {path} / {path:format} with the formatted state value; unknown paths → "–". */
export function formatTemplate(template: string, state: unknown): string {
  return template.replace(TEMPLATE, (_, path: string, format?: string) => formatValue(getPath(state, path.trim()), format?.trim()));
}

export function hasTemplate(template: string | undefined): boolean {
  return !!template && /\{[^{}]+\}/.test(template);
}
