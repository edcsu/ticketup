import { dayNumber, monthName } from "@/lib/time"
import { cn } from "@/lib/utils"

/** The event's picture, or its date set large when there isn't one. */
export function Cover({ coverId, startsAt, className }: { coverId: string | null; startsAt: string; className?: string }) {
  if (coverId)
    return (
      // The API already serves these with long caching, so Next's image service adds nothing here.
      // eslint-disable-next-line @next/next/no-img-element
      <img src={`/api/v1/covers/${coverId}`} alt="" className={cn("size-full object-cover", className)} />
    )
  return (
    <div className={cn("flex size-full flex-col justify-end bg-muted p-5 leading-none", className)} aria-hidden>
      <span className="text-7xl font-semibold tracking-tighter tabular-nums">{dayNumber(startsAt)}</span>
      <span className="mt-1 text-xl text-muted-foreground">{monthName(startsAt)}</span>
    </div>
  )
}
