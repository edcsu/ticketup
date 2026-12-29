"use client"

import { useState } from "react"
import Link from "next/link"
import { PlusIcon } from "lucide-react"
import { api } from "@/lib/api"
import { useOrganizers } from "@/lib/session"
import { dateTime } from "@/lib/time"
import { ButtonLink, DataTable, Loaded, PageTitle, Pager, Panel, Status } from "@/components/bits"
import { Pick } from "@/components/form"
import { Input } from "@/components/ui/input"

type When = "All" | "Upcoming" | "Past"

export default function EventsPage() {
  const { current, can } = useOrganizers()
  const [search, setSearch] = useState("")
  const [time, setTime] = useState<When>("All")
  const [page, setPage] = useState(1)
  const events = api.useQuery(
    "get",
    "/api/v1/organizers/{organizerId}/events",
    { params: { path: { organizerId: current?.id ?? "" }, query: { search: search || undefined, time, page } } },
    { placeholderData: (old) => old }
  )
  return (
    <>
      <PageTitle title="Events">
        {can("EditEvents") && (
          <ButtonLink href="/organizer/events/new">
            <PlusIcon /> New event
          </ButtonLink>
        )}
      </PageTitle>
      <Panel>
        <div className="flex flex-wrap gap-2">
          <Input type="search" aria-label="Search" placeholder="Search" className="w-56" value={search} onChange={(e) => { setSearch(e.target.value); setPage(1) }} />
          <Pick aria-label="When" value={time} onChange={(v) => { setTime(v as When); setPage(1) }} options={["All", "Upcoming", "Past"].map((v) => ({ value: v, label: v }))} />
        </div>
        <Loaded query={events}>
          {(list) => (
            <>
              <DataTable
                rows={list.items}
                rowKey={(e) => e.id}
                empty="No events here."
                columns={[
                  { title: "Event", cell: (e) => <Link href={`/organizer/events/${e.id}`} className="font-medium hover:underline">{e.name}</Link> },
                  { title: "Starts", cell: (e) => dateTime(e.startsAtUtc) },
                  { title: "Place", cell: (e) => e.venue },
                  { title: "Status", cell: (e) => <Status value={e.status} /> },
                ]}
              />
              <Pager {...list} onPage={setPage} />
            </>
          )}
        </Loaded>
      </Panel>
    </>
  )
}
