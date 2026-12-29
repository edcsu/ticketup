"use client"

import Link from "next/link"
import { ChevronRightIcon } from "lucide-react"
import { api } from "@/lib/api"
import { useOrganizers } from "@/lib/session"
import { dateTime } from "@/lib/time"
import { Empty, PageTitle } from "@/components/bits"

export default function GatePage() {
  const { all, isPending } = useOrganizers()
  const mine = all.filter((o) => o.permissions.includes("CheckIn"))
  return (
    <div className="grid gap-6">
      <PageTitle title="Check-in" note="Pick the event you are working at." />
      {!isPending && mine.length === 0 && <Empty title="No events to check in" text="Ask the organizer to add you to their team." />}
      {mine.map((o) => (
        <Events key={o.id} organizerId={o.id} only={o.role === "GateStaff" ? o.eventIds : undefined} name={mine.length > 1 ? o.name : undefined} />
      ))}
    </div>
  )
}

/** Gate staff only see the events they are assigned to. */
function Events({ organizerId, only, name }: { organizerId: string; only?: string[]; name?: string }) {
  const { data } = api.useQuery("get", "/api/v1/organizers/{organizerId}/events", { params: { path: { organizerId }, query: { time: "Upcoming", pageSize: 50 } } })
  const events = data?.items.filter((e) => e.status === "Published" && (!only || only.includes(e.id))) ?? []
  if (data && events.length === 0 && !name) return <Empty title="Nothing coming up" />
  return (
    <section>
      {name && <h2 className="mb-1 text-sm text-muted-foreground">{name}</h2>}
      <ul className="divide-y rounded-xl border">
        {events.map((e) => (
          <li key={e.id}>
            <Link href={`/gate/${e.id}`} className="flex items-center justify-between gap-3 p-4 hover:bg-muted/50">
              <span>
                <span className="block font-medium">{e.name}</span>
                <span className="text-sm text-muted-foreground">{dateTime(e.startsAtUtc)}</span>
              </span>
              <ChevronRightIcon className="size-4 text-muted-foreground" />
            </Link>
          </li>
        ))}
      </ul>
    </section>
  )
}
