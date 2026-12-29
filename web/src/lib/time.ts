// Everyone sees event times in East Africa Time, wherever they are. It has no summer time.
const timeZone = "Africa/Nairobi"
const offset = "+03:00"

const show = (options: Intl.DateTimeFormatOptions) => {
  const format = new Intl.DateTimeFormat("en-GB", { timeZone, ...options })
  return (utc: string) => format.format(new Date(utc))
}

export const dateTime = show({ weekday: "short", day: "numeric", month: "short", year: "numeric", hour: "2-digit", minute: "2-digit" })
export const shortDateTime = show({ day: "numeric", month: "short", hour: "2-digit", minute: "2-digit" })
export const date = show({ day: "numeric", month: "short", year: "numeric" })
export const time = show({ hour: "2-digit", minute: "2-digit" })
export const dayNumber = show({ day: "2-digit" })
export const monthName = show({ month: "short" })

/** For date and time inputs, which have no time zone of their own. */
export const toInput = (utc?: string | null) => (utc ? new Date(new Date(utc).getTime() + 3 * 3600_000).toISOString().slice(0, 16) : "")
export const fromInput = (value: string) => (value ? `${value}:00${offset}` : null)

/** A local day like 2026-05-01, some days from now. */
export const localDay = (daysFromNow = 0) => toInput(new Date(Date.now() + daysFromNow * 86_400_000).toISOString()).slice(0, 10)
