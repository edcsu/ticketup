"use client"

import { useParams } from "next/navigation"
import { toast } from "sonner"
import { z } from "zod"
import { api, type Schemas } from "@/lib/api"
import { useLive } from "@/lib/live"
import { money, price } from "@/lib/money"
import { useOrganizers } from "@/lib/session"
import { dateTime } from "@/lib/time"
import { ButtonLink, DataTable, Loaded, PageTitle, Panel, Popup, Stat, Status, word } from "@/components/bits"
import { ChecksField, Form, TextField, useZodForm } from "@/components/form"
import { Button } from "@/components/ui/button"

type Order = Schemas["OrderResponse"]

export default function OrderPage() {
  const { id } = useParams<{ id: string }>()
  const { can } = useOrganizers()
  const order = api.useQuery("get", "/api/v1/orders/{orderId}", { params: { path: { orderId: id } } }, { refetchInterval: 10_000 })
  useLive(order.data?.eventId)
  return (
    <Loaded query={order}>
      {(o) => {
        const refundable = o.tickets.filter((t) => t.status === "Valid" || t.status === "Used")
        return (
          <>
            <PageTitle title={`Order ${o.reference}`} note={`${o.eventName}, ${dateTime(o.eventStartsAtUtc)}`}>
              <Status value={o.status} />
              <ButtonLink href={`/organizer/events/${o.eventId}?tab=orders`} variant="outline">
                All orders
              </ButtonLink>
              {can("Refund") && refundable.length > 0 && (
                <Popup trigger={<Button>Refund</Button>} title="Refund tickets" text="The money goes back to whoever paid. The tickets stop working right away.">
                  {(close) => <RefundForm order={o} tickets={refundable} close={close} />}
                </Popup>
              )}
            </PageTitle>
            <div className="grid grid-cols-2 gap-3 lg:grid-cols-4">
              <Stat label="Buyer" value={<span className="text-base">{o.buyerName}</span>} note={o.buyerEmail} />
              <Stat label="Total" value={price(o.total, o.currency)} note={o.discount ? `${money(o.discount, o.currency)} off with ${o.promoCode}` : undefined} />
              <Stat label="Sold by" value={word(o.channel)} />
              <Stat label="Ordered" value={<span className="text-base">{dateTime(o.createdAtUtc)}</span>} />
            </div>
            <Panel title="Tickets">
              <DataTable
                rows={o.tickets}
                rowKey={(t) => t.id}
                empty="No tickets were made for this order."
                columns={[
                  { title: "Ticket", cell: (t) => t.typeName },
                  { title: "Name", cell: (t) => t.holderName },
                  { title: "Paid", cell: (t) => price(t.pricePaid, o.currency), right: true },
                  { title: "Status", cell: (t) => <Status value={t.status} /> },
                ]}
              />
            </Panel>
          </>
        )
      }}
    </Loaded>
  )
}

const schema = z.object({ ticketIds: z.array(z.string()).min(1, "Tick at least one ticket."), reason: z.string().trim().min(1, "Say why, in a few words.") })

function RefundForm({ order, tickets, close }: { order: Order; tickets: Order["tickets"]; close: () => void }) {
  const refund = api.useMutation("post", "/api/v1/orders/{orderId}/refund")
  const form = useZodForm(schema, { ticketIds: tickets.map((t) => t.id), reason: "" })
  return (
    <Form
      form={form}
      submit="Refund"
      onSubmit={async (body) => {
        await refund.mutateAsync({ params: { path: { orderId: order.id } }, body })
        toast.success("The refund is on its way.")
        close()
      }}
    >
      <ChecksField name="ticketIds" label="Which tickets" options={tickets.map((t, i) => ({ value: t.id, label: `${i + 1}. ${t.typeName}, ${price(t.pricePaid, order.currency)}` }))} />
      <TextField name="reason" label="Reason" />
    </Form>
  )
}
