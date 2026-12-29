"use client"

import { useState } from "react"
import Link from "next/link"
import { api, type Schemas } from "@/lib/api"
import { money, price } from "@/lib/money"
import { shortDateTime } from "@/lib/time"
import { DataTable, ExportMenu, Loaded, Pager, Panel, Stat, Status, toQuery, word } from "@/components/bits"
import { Pick } from "@/components/form"
import { TotalStats } from "@/components/reports"
import { Input } from "@/components/ui/input"
import type { EventInfo } from "./page"

type OrderStatus = Schemas["OrderStatus"]

export function Summary({ event }: { event: EventInfo }) {
  const path = { params: { path: { eventId: event.id } } }
  const sales = api.useQuery("get", "/api/v1/events/{eventId}/sales", path, { retry: false })
  const report = api.useQuery("get", "/api/v1/events/{eventId}/report", path)
  return (
    <>
      {sales.data && (
        <Panel title="Seats right now">
          <div className="grid grid-cols-2 gap-3 lg:grid-cols-4">
            <Stat label="Sold" value={sales.data.sold} note={sales.data.capacity ? `of ${sales.data.capacity} places` : undefined} />
            <Stat label="On hold" value={sales.data.held} />
            <Stat label="Waiting" value={sales.data.waiting} />
            <Stat label="Checked in" value={sales.data.used} />
          </div>
          <DataTable
            rows={sales.data.types}
            rowKey={(t) => t.id}
            empty="Add ticket types to start selling."
            columns={[
              { title: "Ticket", cell: (t) => t.name },
              { title: "Price", cell: (t) => price(t.price, sales.data.currency), right: true },
              { title: "Sold", cell: (t) => `${t.sold} of ${t.quantity}`, right: true },
              { title: "On hold", cell: (t) => t.held, right: true },
              { title: "Waiting", cell: (t) => t.waiting, right: true },
            ]}
          />
        </Panel>
      )}
      <Loaded query={report}>
        {(r) => (
          <>
            <div className="flex items-center justify-between">
              <h2 className="font-medium">Money</h2>
              <ExportMenu url={`/api/v1/events/${event.id}/report/export`} />
            </div>
            {r.totals.length === 0 && <p className="text-sm text-muted-foreground">No sales yet.</p>}
            {r.totals.map((t) => (
              <TotalStats key={t.currency} totals={t} />
            ))}
            {r.types.length > 0 && (
              <Panel title="By ticket type">
                <DataTable
                  rows={r.types}
                  rowKey={(t) => `${t.typeName}${t.channel}${t.currency}`}
                  empty=""
                  columns={[
                    { title: "Ticket", cell: (t) => t.typeName },
                    { title: "Sold by", cell: (t) => word(t.channel) },
                    { title: "Sold", cell: (t) => t.sold, right: true },
                    { title: "Refunded", cell: (t) => t.refunded, right: true },
                    { title: "Gross", cell: (t) => money(t.gross, t.currency), right: true },
                    { title: "Discounts", cell: (t) => money(t.discounts, t.currency), right: true },
                    { title: "Refunds", cell: (t) => money(t.refunds, t.currency), right: true },
                  ]}
                />
              </Panel>
            )}
            {r.promoCodes.length > 0 && (
              <Panel title="Promo codes used">
                <DataTable
                  rows={r.promoCodes}
                  rowKey={(p) => p.code + p.currency}
                  empty=""
                  columns={[
                    { title: "Code", cell: (p) => p.code },
                    { title: "Orders", cell: (p) => p.orders, right: true },
                    { title: "Given away", cell: (p) => money(p.discount, p.currency), right: true },
                  ]}
                />
              </Panel>
            )}
          </>
        )}
      </Loaded>
    </>
  )
}

const statuses: OrderStatus[] = ["Held", "Completed", "PartlyRefunded", "Refunding", "Refunded", "Cancelled", "Expired"]

export function Orders({ event }: { event: EventInfo }) {
  const [search, setSearch] = useState("")
  const [status, setStatus] = useState("")
  const [page, setPage] = useState(1)
  const orders = api.useQuery(
    "get",
    "/api/v1/events/{eventId}/orders",
    { params: { path: { eventId: event.id }, query: { search: search || undefined, status: (status || undefined) as OrderStatus | undefined, page } } },
    { placeholderData: (old) => old }
  )
  return (
    <Panel>
      <div className="flex flex-wrap gap-2">
        <Input type="search" aria-label="Search orders" placeholder="Name, email or order" className="w-56" value={search} onChange={(e) => { setSearch(e.target.value); setPage(1) }} />
        <Pick aria-label="Status" value={status} onChange={(v) => { setStatus(v); setPage(1) }} options={[{ value: "", label: "Any status" }, ...statuses.map((s) => ({ value: s, label: word(s) }))]} />
        <div className="ml-auto">
          <ExportMenu url={`/api/v1/events/${event.id}/orders/export${toQuery({ search, status })}`} />
        </div>
      </div>
      <Loaded query={orders}>
        {(list) => (
          <>
            <DataTable
              rows={list.items}
              rowKey={(o) => o.id}
              empty="No orders here."
              columns={[
                { title: "Order", cell: (o) => <Link href={`/organizer/orders/${o.id}`} className="font-mono text-xs font-medium underline underline-offset-4">{o.reference}</Link> },
                { title: "Buyer", cell: (o) => <Person name={o.buyerName} email={o.buyerEmail} /> },
                { title: "Tickets", cell: (o) => o.ticketCount, right: true },
                { title: "Total", cell: (o) => price(o.total, o.currency), right: true },
                { title: "When", cell: (o) => shortDateTime(o.createdAtUtc) },
                { title: "Status", cell: (o) => <Status value={o.status} /> },
              ]}
            />
            <Pager {...list} onPage={setPage} />
          </>
        )}
      </Loaded>
    </Panel>
  )
}

function Person({ name, email }: { name: string; email: string }) {
  return (
    <>
      {name}
      <span className="block text-xs text-muted-foreground">{email}</span>
    </>
  )
}

export function Attendees({ event }: { event: EventInfo }) {
  const [search, setSearch] = useState("")
  const [page, setPage] = useState(1)
  const people = api.useQuery(
    "get",
    "/api/v1/events/{eventId}/attendees",
    { params: { path: { eventId: event.id }, query: { search: search || undefined, page } } },
    { placeholderData: (old) => old }
  )
  return (
    <Panel>
      <div className="flex flex-wrap justify-between gap-2">
        <Input type="search" aria-label="Search attendees" placeholder="Name or email" className="w-56" value={search} onChange={(e) => { setSearch(e.target.value); setPage(1) }} />
        <ExportMenu url={`/api/v1/events/${event.id}/attendees/export${toQuery({ search })}`} />
      </div>
      <Loaded query={people}>
        {(list) => (
          <>
            <DataTable
              rows={list.items}
              rowKey={(a) => a.ticketId}
              empty="Nobody has a ticket yet."
              columns={[
                { title: "Name", cell: (a) => <Person name={a.name} email={a.email} /> },
                { title: "Ticket", cell: (a) => a.typeName },
                { title: "Code ends in", cell: (a) => <span className="font-mono text-xs">{a.codeEnding}</span> },
                { title: "Status", cell: (a) => <Status value={a.status} /> },
              ]}
            />
            <Pager {...list} onPage={setPage} />
          </>
        )}
      </Loaded>
    </Panel>
  )
}
