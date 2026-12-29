"use client"

import { PlusIcon } from "lucide-react"
import { toast } from "sonner"
import { z } from "zod"
import { api, type Schemas } from "@/lib/api"
import { money, toMajor, toMinor } from "@/lib/money"
import { fromInput, shortDateTime, toInput } from "@/lib/time"
import { DataTable, Loaded, Panel, Popup } from "@/components/bits"
import { CheckField, ChecksField, Form, SelectField, TextField, useZodForm } from "@/components/form"
import { Button } from "@/components/ui/button"
import type { EventInfo } from "./page"

type Code = Schemas["PromoCodeResponse"]

function useTypes(eventId: string) {
  const { data = [] } = api.useQuery("get", "/api/v1/events/{eventId}/ticket-types", { params: { path: { eventId } } })
  return data
}

export function PromoCodes({ event }: { event: EventInfo }) {
  const codes = api.useQuery("get", "/api/v1/events/{eventId}/promo-codes", { params: { path: { eventId: event.id } } })
  return (
    <Panel
      title="Promo codes"
      action={
        <Popup trigger={<Button size="sm"><PlusIcon /> Add code</Button>} title="New promo code">
          {(close) => <CodeForm event={event} close={close} />}
        </Popup>
      }
    >
      <Loaded query={codes}>
        {(list) => (
          <DataTable
            rows={list}
            rowKey={(c) => c.id}
            empty="No codes yet."
            columns={[
              { title: "Code", cell: (c) => <span className="font-mono font-medium">{c.code}</span> },
              { title: "Takes off", cell: (c) => (c.kind === "Percent" ? `${c.value}%` : money(c.value, event.currency)) },
              { title: "Used", cell: (c) => `${c.used}${c.maxUses ? ` of ${c.maxUses}` : ""}${c.reserved ? `, ${c.reserved} on hold` : ""}`, right: true },
              { title: "Ends", cell: (c) => (c.endsAtUtc ? shortDateTime(c.endsAtUtc) : "Never") },
              { title: "State", cell: (c) => (c.active ? "On" : "Off") },
              {
                title: "",
                right: true,
                cell: (c) => (
                  <Popup trigger={<Button variant="ghost" size="sm" aria-label={`Edit ${c.code}`}>Edit</Button>} title={c.code}>
                    {(close) => <CodeForm event={event} code={c} close={close} />}
                  </Popup>
                ),
              },
            ]}
          />
        )}
      </Loaded>
    </Panel>
  )
}

const limit = z.string().regex(/^([1-9]\d*)?$/, "Type a whole number, or leave it empty.")
const codeSchema = z.object({
  code: z.string().trim().min(3, "Use at least 3 letters or numbers."),
  kind: z.enum(["Percent", "Amount"]),
  value: z.string().regex(/^\d+(\.\d{1,2})?$/, "Type a number."),
  startsAt: z.string(),
  endsAt: z.string(),
  maxUses: limit,
  maxUsesPerPerson: limit,
  ticketTypeIds: z.array(z.string()),
  active: z.boolean(),
})

function CodeForm({ event, code, close }: { event: EventInfo; code?: Code; close: () => void }) {
  const types = useTypes(event.id)
  const add = api.useMutation("post", "/api/v1/events/{eventId}/promo-codes")
  const save = api.useMutation("put", "/api/v1/events/{eventId}/promo-codes/{codeId}")
  const form = useZodForm(codeSchema, {
    code: code?.code ?? "",
    kind: code?.kind ?? "Percent",
    value: code ? String(code.kind === "Percent" ? code.value : toMajor(code.value, event.currency)) : "",
    startsAt: toInput(code?.startsAtUtc),
    endsAt: toInput(code?.endsAtUtc),
    maxUses: code?.maxUses ? String(code.maxUses) : "",
    maxUsesPerPerson: code?.maxUsesPerPerson ? String(code.maxUsesPerPerson) : "",
    ticketTypeIds: code?.ticketTypeIds ?? [],
    active: code?.active ?? true,
  })
  return (
    <Form
      form={form}
      submit={code ? "Save" : "Add code"}
      onSubmit={async (v) => {
        const body = {
          ...v,
          value: v.kind === "Percent" ? Number(v.value) : toMinor(v.value, event.currency),
          startsAt: fromInput(v.startsAt),
          endsAt: fromInput(v.endsAt),
          maxUses: v.maxUses ? Number(v.maxUses) : null,
          maxUsesPerPerson: v.maxUsesPerPerson ? Number(v.maxUsesPerPerson) : null,
        }
        if (code) await save.mutateAsync({ params: { path: { eventId: event.id, codeId: code.id } }, body })
        else await add.mutateAsync({ params: { path: { eventId: event.id } }, body })
        close()
      }}
    >
      <TextField name="code" label="Code" placeholder="EARLY10" autoComplete="off" />
      <div className="grid grid-cols-2 gap-4">
        <SelectField name="kind" label="Kind" options={[{ value: "Percent", label: "Percent off" }, { value: "Amount", label: `${event.currency} off` }]} />
        <TextField name="value" label="How much" inputMode="decimal" />
      </div>
      <div className="grid grid-cols-2 gap-4">
        <TextField name="maxUses" label="Total uses" inputMode="numeric" hint="Empty means no limit." />
        <TextField name="maxUsesPerPerson" label="Uses per person" inputMode="numeric" />
      </div>
      <div className="grid gap-4 sm:grid-cols-2">
        <TextField name="startsAt" label="Starts" type="datetime-local" />
        <TextField name="endsAt" label="Ends" type="datetime-local" />
      </div>
      <ChecksField name="ticketTypeIds" label="Works for" hint="Tick none to include every type." options={types.map((t) => ({ value: t.id, label: t.name }))} />
      <CheckField name="active" label="People can use it" />
    </Form>
  )
}

export function Guests({ event }: { event: EventInfo }) {
  const guests = api.useQuery("get", "/api/v1/events/{eventId}/guests", { params: { path: { eventId: event.id } } })
  return (
    <Panel
      title="Guest list"
      action={
        <Popup trigger={<Button size="sm"><PlusIcon /> Add guest</Button>} title="Add a guest" text="They get free tickets by email. These come out of the same seats you sell.">
          {(close) => <GuestForm event={event} close={close} />}
        </Popup>
      }
    >
      <Loaded query={guests}>
        {(list) => (
          <DataTable
            rows={list}
            rowKey={(g) => g.id}
            empty="No guests yet."
            columns={[
              { title: "Name", cell: (g) => g.name },
              { title: "Email", cell: (g) => g.email },
              { title: "Ticket", cell: (g) => g.typeName },
              { title: "How many", cell: (g) => g.quantity, right: true },
              { title: "Added", cell: (g) => shortDateTime(g.createdAtUtc) },
            ]}
          />
        )}
      </Loaded>
    </Panel>
  )
}

const guestSchema = z.object({
  name: z.string().trim().min(1, "Who is it?"),
  email: z.email("Type an email address."),
  ticketTypeId: z.string().min(1, "Pick a ticket type."),
  quantity: z.string().regex(/^[1-9]\d*$/, "Type a whole number, 1 or more."),
})

function GuestForm({ event, close }: { event: EventInfo; close: () => void }) {
  const types = useTypes(event.id)
  const add = api.useMutation("post", "/api/v1/events/{eventId}/guests")
  const form = useZodForm(guestSchema, { name: "", email: "", ticketTypeId: types[0]?.id ?? "", quantity: "1" })
  return (
    <Form
      form={form}
      submit="Send tickets"
      onSubmit={async (v) => {
        await add.mutateAsync({ params: { path: { eventId: event.id } }, body: { ...v, quantity: Number(v.quantity) } })
        toast.success(`Tickets are on their way to ${v.email}.`)
        close()
      }}
    >
      <TextField name="name" label="Name" />
      <TextField name="email" label="Email" type="email" />
      <SelectField name="ticketTypeId" label="Ticket" options={types.map((t) => ({ value: t.id, label: t.name }))} />
      <TextField name="quantity" label="How many" inputMode="numeric" />
    </Form>
  )
}
