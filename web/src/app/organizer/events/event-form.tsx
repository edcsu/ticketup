"use client"

import { z } from "zod"
import type { Schemas } from "@/lib/api"
import { currencies } from "@/lib/money"
import { fromInput, toInput } from "@/lib/time"
import { AreaField, Form, SelectField, TextField, useZodForm } from "@/components/form"

const schema = z
  .object({
    name: z.string().trim().min(1, "Give your event a name."),
    description: z.string().trim().min(1, "Tell people what it's about."),
    venue: z.string().trim().min(1, "Where is it?"),
    startsAt: z.string().min(1, "When does it start?"),
    endsAt: z.string().min(1, "When does it end?"),
    currency: z.string(),
  })
  .refine((v) => v.endsAt > v.startsAt, { path: ["endsAt"], message: "It has to end after it starts." })

export function EventForm({ event, submit, onSave }: { event?: Schemas["EventResponse"]; submit: string; onSave: (body: Schemas["EventRequest"]) => Promise<unknown> }) {
  const form = useZodForm(schema, {
    name: event?.name ?? "",
    description: event?.description ?? "",
    venue: event?.venue ?? "",
    startsAt: toInput(event?.startsAtUtc),
    endsAt: toInput(event?.endsAtUtc),
    currency: event?.currency ?? "UGX",
  })
  return (
    <Form form={form} submit={submit} onSubmit={(v) => onSave({ ...v, startsAt: fromInput(v.startsAt)!, endsAt: fromInput(v.endsAt)! })} className="max-w-xl">
      <TextField name="name" label="Name" />
      <AreaField name="description" label="About the event" />
      <TextField name="venue" label="Place" />
      <div className="grid gap-4 sm:grid-cols-2">
        <TextField name="startsAt" label="Starts" type="datetime-local" hint="East Africa Time" />
        <TextField name="endsAt" label="Ends" type="datetime-local" />
      </div>
      <SelectField name="currency" label="Currency" hint="This can't change once people have ordered." options={currencies.map((c) => ({ value: c, label: c }))} />
    </Form>
  )
}
