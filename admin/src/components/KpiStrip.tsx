import { IconTrendDown, IconTrendUp } from './Icons';

export interface KpiCardData {
  id: string;
  label: string;
  value: string;
  chipText: string;
  trend: 'up' | 'down';
  sparklinePoints: string;
  areaPath: string;
}

interface KpiStripProps {
  cards: KpiCardData[];
}

export function KpiStrip({ cards }: KpiStripProps) {
  return (
    <section
      aria-label="Key assessment metrics"
      className="kpi-scroll no-scrollbar flex items-stretch min-h-[112px] w-full overflow-x-auto"
      style={{ borderBottom: '1px solid var(--border-default)' }}
    >
      {cards.map((card, idx) => {
        const isUp = card.trend === 'up';
        const gradId = `klyro-spark-g${idx + 1}`;
        return (
          <div
            key={card.id}
            className="kpi-card relative min-w-[290px] flex-1 h-[111px] shrink-0"
            style={{
              borderLeft: idx > 0 ? '1px solid var(--border-default)' : 'none',
            }}
          >
            <div
              className="absolute left-[20.8px] top-[19.8px] text-body-regular"
              style={{ color: 'var(--text-secondary)' }}
            >
              {card.label}
            </div>

            <div className="absolute left-[20.8px] top-[53px] flex items-center gap-[10px]">
              <span
                className="text-kpi-value"
                style={{ color: 'var(--text-primary)' }}
              >
                {card.value}
              </span>
              <span
                className="h-[26px] px-[8px] rounded-[7px] inline-flex items-center gap-[6px] text-label-score"
                style={{
                  backgroundColor: isUp
                    ? 'var(--status-success-bg)'
                    : 'var(--status-danger-bg)',
                  color: isUp
                    ? 'var(--status-success-fg)'
                    : 'var(--status-danger-fg)',
                }}
              >
                {isUp ? <IconTrendUp size={14} /> : <IconTrendDown size={14} />}
                <span>{card.chipText}</span>
              </span>
            </div>

            {/* Distinct Sparkline (82 x 34 anchored 18.5px from right, ~44px from top) */}
            <svg
              width="82"
              height="34"
              viewBox="0 0 82 34"
              fill="none"
              aria-hidden="true"
              className="absolute right-[18.5px] top-[44px]"
            >
              <defs>
                <linearGradient id={gradId} x1="0" y1="0" x2="0" y2="34" gradientUnits="userSpaceOnUse">
                  <stop offset="0%" stopColor="var(--chart-fill-start)" />
                  <stop offset="100%" stopColor="var(--chart-fill-end)" />
                </linearGradient>
              </defs>
              <path d={card.areaPath} fill={`url(#${gradId})`} />
              <polyline
                points={card.sparklinePoints}
                fill="none"
                stroke={isUp ? 'var(--chart-line)' : 'var(--status-danger-fg)'}
                strokeWidth="1.8"
                strokeLinecap="round"
                strokeLinejoin="round"
              />
            </svg>
          </div>
        );
      })}
    </section>
  );
}
