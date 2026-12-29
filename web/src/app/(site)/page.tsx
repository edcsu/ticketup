"use client"

import { useDeferredValue, useState } from "react"
import Link from "next/link"
import { SearchIcon } from "lucide-react"
import { api } from "@/lib/api"
import { price } from "@/lib/money"
import { dateTime } from "@/lib/time"
import { Empty, Loaded, Pager } from "@/components/bits"
import { Cover } from "@/components/cover"
import { InputGroup, InputGroupAddon, InputGroupInput } from "@/components/ui/input-group"

export default function EventsPage() {
  const [search, setSearch] = useState("")
  const [page, setPage] = useState(1)
  const text = useDeferredValue(search)
  const events = api.useQuery("get", "/api/v1/events", { params: { query: { search: text || undefined, page, pageSize: 12 } } }, { placeholderData: (old) => old })

  return (
    <div className="grid gap-8">
      <div className="flex flex-wrap items-end justify-between gap-4">
        <h1 className="text-3xl font-semibold tracking-tight">What&apos;s on</h1>
        <InputGroup className="h-9 w-full sm:w-72">
          <InputGroupAddon>
            <SearchIcon />
          </InputGroupAddon>
          <InputGroupInput
            type="search"
            aria-label="Search events"
            placeholder="Search by name or place"
            value={search}
            onChange={(e) => {
              setSearch(e.target.value)
              setPage(1)
            }}
          />
        </InputGroup>
      </div>
      <Loaded query={events}>
        {(list) => (
          <>
            {list.items.length === 0 && (
              <Empty title={text ? "No events match that" : "Nothing is on yet"} text={text ? "Try another name or place." : "New events show up here as soon as they are published."} />
            )}
            <ul className="grid gap-x-6 gap-y-10 sm:grid-cols-2 lg:grid-cols-3">
              {list.items.map((e) => (
                <li key={e.id}>
                  <Link href={`/events/${e.id}`} className="group grid gap-3 rounded-xl outline-offset-4">
                    <div className="aspect-[4/3] overflow-hidden rounded-xl border">
                      <Cover coverId={e.coverId} startsAt={e.startsAtUtc} />
                    </div>
                    <div className="grid gap-0.5">
                      <h2 className="font-medium group-hover:underline group-hover:underline-offset-4">{e.name}</h2>
                      <p className="text-sm text-muted-foreground">{dateTime(e.startsAtUtc)}</p>
                      <p className="text-sm text-muted-foreground">{e.venue}</p>
                      <p className="mt-1 text-sm font-medium">
                        {e.soldOut ? "Sold out" : e.lowestPrice === null ? "Tickets soon" : e.lowestPrice === 0 ? "Free" : `From ${price(e.lowestPrice, e.currency)}`}
                      </p>
                    </div>
                  </Link>
                </li>
              ))}
            </ul>
            <Pager {...list} onPage={setPage} />
          </>
        )}
      </Loaded>
    </div>
  )
}
