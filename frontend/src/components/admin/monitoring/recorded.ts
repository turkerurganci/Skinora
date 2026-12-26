import type { Bucket } from "@/lib/api/monitoring";
import { isBeforeRecording } from "@/lib/monitoring/catalog";

const BUCKET_MS: Record<Bucket, number> = { HOUR: 3_600_000, DAY: 86_400_000 };

/** Buckets that ended before the recording began hold no data, not zero. */
export function recordedValues(
  starts: readonly string[],
  values: readonly number[],
  bucket: Bucket,
): (number | null)[] {
  return values.map((value, i) =>
    isBeforeRecording(Date.parse(starts[i]) + BUCKET_MS[bucket]) ? null : value,
  );
}
