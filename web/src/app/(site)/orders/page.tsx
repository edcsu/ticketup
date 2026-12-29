"use client"

import { useState } from "react"
import Link from "next/link"
import { api } from "@/lib/api"
import { price } from "@/lib/money"
import { date } from "@/lib/time"
import { ButtonLink, Empty, Loaded, PageTitle, Pager, SignedIn, Status } from "@/components/bits"

export default function OrdersPage() {
  return (
    <SignedIn>
      <Orders />
    </SignedIn>
  )
}

function Orders() {
  const [page, setPage] = useState(1)
  const orders = api.useQuery("get", "/api/v1/me/orders", { params: { query: { page } } })
  return (
    <div className="mx-auto grid max-w-3xl gap-6">
      <PageTitle title="Orders" />
      <Loaded query={orders}>
        {(list) => (
          <>
            {list.items.length === 0 && (
              <Empty title="No orders yet" text="Your orders and refunds show up here.">
                <ButtonLink href="/">See what&apos;s on</ButtonLink>
              </Empty>
            )}
            <ul className="divide-y">
              {list.items.map((o) => (
                <li key={o.id}>
                  <Link href={o.status === "Held" ? `/checkout/${o.id}` : `/orders/${o.id}`} className="flex items-center justify-between gap-4 py-4 hover:bg-muted/50">
                    <div>
                      <p className="font-medium">{o.eventName}</p>
                      <p className="text-sm text-muted-foreground">
                        {date(o.createdAtUtc)}. {o.lines.map((l) => `${l.quantity} × ${l.typeName}`).join(", ")}
                      </p>
                    </div>
                    <div className="grid justify-items-end gap-1 text-sm tabular-nums">
                      {price(o.total, o.currency)}
                      <Status value={o.status} />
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
