"use client"

import { useParams } from "next/navigation"
import { DownloadIcon } from "lucide-react"
import { api, download } from "@/lib/api"
import { useLive } from "@/lib/live"
import { money, price } from "@/lib/money"
import { dateTime } from "@/lib/time"
import { ActionButton, ButtonLink, Loaded, PageTitle, Panel, SignedIn, Status } from "@/components/bits"

export default function OrderPage() {
  return (
    <SignedIn>
      <OrderView id={useParams<{ id: string }>().id} />
    </SignedIn>
  )
}

function OrderView({ id }: { id: string }) {
  useLive()
  const order = api.useQuery("get", "/api/v1/orders/{orderId}", { params: { path: { orderId: id } } }, { refetchInterval: 15_000 })
  return (
    <div className="mx-auto max-w-2xl">
      <Loaded query={order}>
        {(o) => {
          const works = o.tickets.filter((t) => t.status === "Valid" || t.status === "Used").length
          return (
            <div className="grid gap-6">
              <PageTitle title={o.status === "Completed" ? "You're going!" : "Your order"} note={`${o.eventName}, ${dateTime(o.eventStartsAtUtc)}`}>
                <Status value={o.status} />
              </PageTitle>
              {works > 0 && (
                <div className="flex flex-wrap gap-2">
                  <ButtonLink href="/tickets" size="lg">
                    Show my {works === 1 ? "ticket" : "tickets"}
                  </ButtonLink>
                  <ActionButton variant="outline" size="lg" onAction={() => download(`/api/v1/orders/${id}/tickets/pdf`)}>
                    <DownloadIcon /> Download PDF
                  </ActionButton>
                </div>
              )}
              {o.tickets.length > 0 && (
                <Panel title="Tickets">
                  <ul className="grid gap-3 text-sm">
                    {o.tickets.map((t) => (
                      <li key={t.id} className="flex items-center justify-between gap-3">
                        {t.typeName}
                        <span className="flex items-center gap-3 tabular-nums">
                          {price(t.pricePaid, o.currency)}
                          <Status value={t.status} />
                        </span>
                      </li>
                    ))}
                  </ul>
                </Panel>
              )}
              <Panel title="Payment">
                <dl className="grid gap-2 text-sm tabular-nums">
                  <Row label="Order" value={o.reference} />
                  <Row label="Tickets" value={money(o.subtotal, o.currency)} />
                  {o.discount > 0 && <Row label={`Discount, code ${o.promoCode}`} value={`−${money(o.discount, o.currency)}`} />}
                  <Row label="Total" value={money(o.total, o.currency)} />
                </dl>
              </Panel>
            </div>
          )
        }}
      </Loaded>
    </div>
  )
}

function Row({ label, value }: { label: string; value: string }) {
  return (
    <div className="flex justify-between">
      <dt className="text-muted-foreground">{label}</dt>
      <dd>{value}</dd>
    </div>
  )
}
