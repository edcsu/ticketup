"use client"

import { useState } from "react"
import Link from "next/link"
import { PlusIcon } from "lucide-react"
import { api } from "@/lib/api"
import { useOrganizers } from "@/lib/session"
import { dateTime } from "@/lib/time"
import { ButtonLink, Empty, Loaded, PageTitle, Panel, Status } from "@/components/bits"
import { lastDays, SalesPanel } from "@/components/reports"

export default function DashboardPage() {
  const { current, can } = useOrganizers()
  const [range] = useState(() => lastDays(30))
  const path = { organizerId: current?.id ?? "" }
  const sales = api.useQuery("get", "/api/v1/organizers/{organizerId}/reports/sales", { params: { path, query: range } }, { enabled: can("ViewReports") })
  const events = api.useQuery("get", "/api/v1/organizers/{organizerId}/events", { params: { path, query: { time: "Upcoming", pageSize: 5 } } })

  return (
    <>
      <PageTitle title="Dashboard" note="The last 30 days">
        {can("EditEvents") && (
          <ButtonLink href="/organizer/events/new">
            <PlusIcon /> New event
          </ButtonLink>
        )}
      </PageTitle>
      {can("ViewReports") && <Loaded query={sales}>{(points) => <SalesPanel points={points} range={range} />}</Loaded>}
      <Panel title="Coming up">
        <Loaded query={events}>
          {(list) =>
            list.items.length === 0 ? (
              <Empty title="Nothing coming up" text="Create an event, add ticket types, then publish it." />
            ) : (
              <ul className="divide-y">
                {list.items.map((e) => (
                  <li key={e.id}>
                    <Link href={`/organizer/events/${e.id}`} className="flex items-center justify-between gap-3 py-3 hover:underline">
                      <span>
                        <span className="block font-medium">{e.name}</span>
                        <span className="text-muted-foreground">
                          {dateTime(e.startsAtUtc)}, {e.venue}
                        </span>
                      </span>
                      <Status value={e.status} />
                    </Link>
                  </li>
                ))}
              </ul>
            )
          }
        </Loaded>
      </Panel>
    </>
  )
}
