export function mm(value: number | null | undefined): string {
  if (value === null || value === undefined || Number.isNaN(value)) return "—";
  return `${Math.round(value)} mm`;
}

export function metres(valueMm: number): string {
  return `${(valueMm / 1000).toFixed(2)} m`;
}

export function metres2(value: number): string {
  return `${value.toFixed(2)} m²`;
}

export function percent(value: number): string {
  return `${Math.round(value * 100)}%`;
}

export function shortId(id: string): string {
  return id.length > 12 ? `${id.slice(0, 9)}…` : id;
}

export function formatDate(iso: string | undefined): string {
  if (!iso) return "—";
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) return iso;
  return date.toLocaleString(undefined, {
    year: "numeric",
    month: "short",
    day: "2-digit",
    hour: "2-digit",
    minute: "2-digit",
  });
}

export function sizeText(width?: number | null, height?: number | null, diameter?: number | null): string {
  if (diameter) return `⌀${Math.round(diameter)}`;
  if (width && height) return `${Math.round(width)}×${Math.round(height)}`;
  return "size not traced";
}
