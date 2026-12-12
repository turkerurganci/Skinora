/**
 * Standard API response envelope (07 §2.4).
 */
export interface ApiResponse<T> {
  success: boolean;
  data: T | null;
  error: ApiErrorDetail | null;
  traceId: string;
}

export interface ApiErrorDetail {
  code: string;
  message: string;
  details: Record<string, string[]> | null;
}

/**
 * Paginated result wrapper.
 */
export interface PagedResult<T> {
  items: T[];
  totalCount: number;
  page: number;
  pageSize: number;
}

/**
 * Backend `PagedResult` sayfa sayısı göndermez; sayfa sayısı buradan hesaplanır
 * (T172i: eski `totalPages` alanı hep undefined geldiği için sayfalayıcıda boş
 * düğme çıkıyor, panelde hiç sayfalayıcı görünmüyordu).
 */
export function pageCountOf(
  result: Pick<PagedResult<unknown>, "totalCount" | "pageSize"> | undefined,
): number {
  if (!result || result.pageSize <= 0) return 0;
  return Math.ceil(result.totalCount / result.pageSize);
}
