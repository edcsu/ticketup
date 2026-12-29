"use client"

import { PlusIcon } from "lucide-react"
import { toast } from "sonner"
import { z } from "zod"
import { api, type Schemas } from "@/lib/api"
import { price, toMajor, toMinor } from "@/lib/money"
import { fromInput, shortDateTime, toInput } from "@/lib/time"
import { ActionButton, DataTable, Loaded, Panel, Popup } from "@/components/bits"
import { Form, TextField, useZodForm } from "@/components/form"
import { Button } from "@/components/ui/button"
import type { EventInfo } from "./page"

type TicketType = Schemas["TicketTypeResponse"]

const states = { OnSale: "On sale", NotStarted: "Not started", Ended: "Ended", SoldOut: "Sold out" }

export function TicketTypes({ event }: { event: EventInfo }) {
  const types = api.useQuery("get", "/api/v1/events/{eventId}/ticket-types", { params: { path: { eventId: event.id } } })
  return (
    <>
      <Panel
        title="Ticket types"
        action={
          <Popup trigger={<Button size="sm"><PlusIcon /> Add type</Button>} title="New ticket type">
            {(close) => <TypeForm event={event} close={close} />}
          </Popup>
        }
      >
        <Loaded query={types}>
          {(list) => (
            <DataTable
              rows={list}
              rowKey={(t) => t.id}
              empty="Add a ticket type to start selling."
              columns={[
                { title: "Name", cell: (t) => <span className="font-medium">{t.name}</span> },
                { title: "Price", cell: (t) => price(t.price, t.currency), right: true },
                { title: "Seats", cell: (t) => t.quantity, right: true },
                { title: "Left", cell: (t) => t.available, right: true },
                { title: "Sale dates", cell: (t) => `${t.salesStartUtc ? shortDateTime(t.salesStartUtc) : "Now"} to ${t.salesEndUtc ? shortDateTime(t.salesEndUtc) : "the start"}` },
                { title: "State", cell: (t) => states[t.state] },
                {
                  title: "",
                  right: true,
                  cell: (t) => (
                    <Popup trigger={<Button variant="ghost" size="sm" aria-label={`Edit ${t.name}`}>Edit</Button>} title={t.name}>
                      {(close) => <TypeForm event={event} type={t} close={close} />}
                    </Popup>
                  ),
                },
              ]}
            />
          )}
        </Loaded>
      </Panel>
      <Capacity event={event} />
    </>
  )
}

const count = z.string().regex(/^[1-9]\d*$/, "Type a whole number, 1 or more.")
const typeSchema = z.object({
  name: z.string().trim().min(1, "Give it a name."),
  description: z.string(),
  price: z.string().regex(/^\d+(\.\d{1,2})?$/, "Type a price. Use 0 for free."),
  quantity: count,
  maxPerOrder: count,
  salesStart: z.string(),
  salesEnd: z.string(),
})

function TypeForm({ event, type, close }: { event: EventInfo; type?: TicketType; close: () => void }) {
  const add = api.useMutation("post", "/api/v1/events/{eventId}/ticket-types")
  const save = api.useMutation("put", "/api/v1/events/{eventId}/ticket-types/{typeId}")
  const remove = api.useMutation("delete", "/api/v1/events/{eventId}/ticket-types/{typeId}")
  const form = useZodForm(typeSchema, {
    name: type?.name ?? "",
    description: type?.description ?? "",
    price: type ? String(toMajor(type.price, event.currency)) : "",
    quantity: type ? String(type.quantity) : "",
    maxPerOrder: String(type?.maxPerOrder ?? 10),
    salesStart: toInput(type?.salesStartUtc),
    salesEnd: toInput(type?.salesEndUtc),
  })
  const path = { eventId: event.id }
  return (
    <>
      <Form
        form={form}
        submit={type ? "Save" : "Add type"}
        onSubmit={async (v) => {
          const body = {
            name: v.name,
            description: v.description || null,
            price: toMinor(v.price, event.currency),
            quantity: Number(v.quantity),
            maxPerOrder: Number(v.maxPerOrder),
            salesStart: fromInput(v.salesStart),
            salesEnd: fromInput(v.salesEnd),
          }
          if (type) await save.mutateAsync({ params: { path: { ...path, typeId: type.id } }, body })
          else await add.mutateAsync({ params: { path }, body })
          close()
        }}
      >
        <TextField name="name" label="Name" placeholder="Regular" />
        <TextField name="description" label="What's included" />
        <TextField name="price" label={`Price in ${event.currency}`} inputMode="decimal" hint="Use 0 for free." />
        <div className="grid grid-cols-2 gap-4">
          <TextField name="quantity" label="Seats" inputMode="numeric" />
          <TextField name="maxPerOrder" label="Most per order" inputMode="numeric" />
        </div>
        <div className="grid gap-4 sm:grid-cols-2">
          <TextField name="salesStart" label="Sales start" type="datetime-local" hint="Empty means now." />
          <TextField name="salesEnd" label="Sales end" type="datetime-local" hint="Empty means when it starts." />
        </div>
      </Form>
      {type && (
        <ActionButton variant="ghost" className="text-destructive" onAction={() => remove.mutateAsync({ params: { path: { ...path, typeId: type.id } } }).then(close)}>
          Delete this type
        </ActionButton>
      )}
    </>
  )
}

const capacitySchema = z.object({ capacity: z.string().regex(/^([1-9]\d*)?$/, "Type a whole number, or leave it empty.") })

function Capacity({ event }: { event: EventInfo }) {
  const params = { path: { eventId: event.id } }
  const capacity = api.useQuery("get", "/api/v1/events/{eventId}/capacity", { params })
  return (
    <Panel title="Limit for the whole event">
      <Loaded query={capacity}>{(c) => <CapacityForm key={c.capacity} eventId={event.id} capacity={c.capacity} />}</Loaded>
    </Panel>
  )
}

function CapacityForm({ eventId, capacity }: { eventId: string; capacity: number | null }) {
  const save = api.useMutation("put", "/api/v1/events/{eventId}/capacity")
  const form = useZodForm(capacitySchema, { capacity: capacity ? String(capacity) : "" })
  return (
    <Form
      form={form}
      submit="Save"
      className="max-w-xs"
      onSubmit={(v) => save.mutateAsync({ params: { path: { eventId } }, body: { capacity: v.capacity ? Number(v.capacity) : null } }).then(() => toast.success("Saved."))}
    >
      <TextField name="capacity" label="Most people" inputMode="numeric" hint="Counts all ticket types together. Empty means no extra limit." />
    </Form>
  )
}
