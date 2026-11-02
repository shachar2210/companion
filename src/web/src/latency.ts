export interface LatencySummary {
  medianMs: number
  p95Ms: number
  samples: number
}

/**
 * Rolling round-trip times from ping/pong. Kept in memory only and never sent anywhere. RTT is an
 * upper bound for network latency, not end-to-end input latency (touch sampling and display add more).
 */
export class LatencyTracker {
  private readonly capacity: number
  private readonly samples: number[] = []

  constructor(capacity = 100) {
    this.capacity = capacity
  }

  add(rttMs: number): void {
    if (!Number.isFinite(rttMs) || rttMs < 0) return
    this.samples.push(rttMs)
    if (this.samples.length > this.capacity) this.samples.shift()
  }

  summary(): LatencySummary | null {
    if (this.samples.length === 0) return null
    const sorted = [...this.samples].sort((a, b) => a - b)
    return { medianMs: nearestRank(sorted, 0.5), p95Ms: nearestRank(sorted, 0.95), samples: sorted.length }
  }
}

function nearestRank(sorted: number[], percentile: number): number {
  const index = Math.max(0, Math.ceil(percentile * sorted.length) - 1)
  return sorted[Math.min(index, sorted.length - 1)] ?? 0
}
