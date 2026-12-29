"use client"

import { useState } from "react"
import { toast } from "sonner"
import { z } from "zod"
import { api, type Schemas } from "@/lib/api"
import { money } from "@/lib/money"
import { useOrganizers, usePayoutDetails } from "@/lib/session"
import { date, shortDateTime } from "@/lib/time"
import { DataTable, ExportMenu, Loaded, PageTitle, Pager, Panel, Popup, Stat, word } from "@/components/bits"
import { Form, SelectField, TextField, useZodForm } from "@/components/form"
import { Button } from "@/components/ui/button"

type Details = Schemas["PayoutDetailsResponse"]

export default function MoneyPage() {
  const { current, can } = useOrganizers()
  const path = { organizerId: current?.id ?? "" }
  const [page, setPage] = useState(1)
  const balance = api.useQuery("get", "/api/v1/organizers/{organizerId}/balance", { params: { path } })
  const payouts = api.useQuery("get", "/api/v1/organizers/{organizerId}/payouts", { params: { path } })
  const ledger = api.useQuery("get", "/api/v1/organizers/{organizerId}/ledger", { params: { path, query: { page } } }, { placeholderData: (old) => old })
  const details = usePayoutDetails(path.organizerId)

  return (
    <>
      <PageTitle title="Balance and payouts" note="Money from an event is ready to pay out once the event is over." />
      <Loaded query={balance}>
        {(list) => (
          <>
            {list.length === 0 && <p className="text-sm text-muted-foreground">No sales yet, so nothing to pay out.</p>}
            {list.map((b) => (
              <div key={b.currency} className="grid grid-cols-2 gap-3 lg:grid-cols-4">
                <Stat label="Ready to pay out" value={money(b.payable, b.currency)} />
                <Stat label="Your balance" value={money(b.total, b.currency)} note="Includes events still to come" />
                <Stat label="Sales" value={money(b.sales, b.currency)} note={`${money(Math.abs(b.fees), b.currency)} in fees, ${money(Math.abs(b.refunds), b.currency)} refunded`} />
                <Stat label="Paid out so far" value={money(Math.abs(b.paidOut), b.currency)} />
              </div>
            ))}
          </>
        )}
      </Loaded>
      <Panel
        title="Where we send your money"
        action={
          can("EditPayoutDetails") && (
            <Popup trigger={<Button variant="outline" size="sm">{details.data ? "Change" : "Add"}</Button>} title="Where should we send your money?" text="Every owner gets an email when this changes.">
              {(close) => <DetailsForm organizerId={path.organizerId} details={details.data} close={close} />}
            </Popup>
          )
        }
      >
        {details.data ? (
          <p className="text-sm">
            {word(details.data.method)}, {details.data.institution}. {details.data.accountName}, {details.data.accountNumber}
            <span className="block text-xs text-muted-foreground">Last changed {date(details.data.changedAtUtc)}</span>
          </p>
        ) : (
          <p className="text-sm text-muted-foreground">{details.data === null ? "Nothing here yet. We can't pay you until an owner adds this." : "Loading…"}</p>
        )}
      </Panel>
      <Panel title="Payouts">
        <Loaded query={payouts}>
          {(list) => (
            <DataTable
              rows={list.items}
              rowKey={(p) => p.id}
              empty="No payouts yet."
              columns={[
                { title: "Date", cell: (p) => date(p.createdAtUtc) },
                { title: "Reference", cell: (p) => p.reference },
                { title: "Note", cell: (p) => p.note },
                { title: "Amount", cell: (p) => money(p.amount, p.currency), right: true },
              ]}
            />
          )}
        </Loaded>
      </Panel>
      <Panel title="Every change to your balance" action={<ExportMenu url={`/api/v1/organizers/${path.organizerId}/ledger/export`} />}>
        <Loaded query={ledger}>
          {(list) => (
            <>
              <DataTable
                rows={list.items}
                rowKey={(l) => l.id}
                empty="Nothing yet."
                columns={[
                  { title: "When", cell: (l) => shortDateTime(l.atUtc) },
                  { title: "What", cell: (l) => word(l.kind) },
                  { title: "Amount", cell: (l) => money(l.amount, l.currency), right: true },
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

const schema = z.object({
  method: z.enum(["MobileMoney", "Bank"]),
  institution: z.string().trim().min(1, "Which bank or network?"),
  accountName: z.string().trim().min(1, "Whose account is it?"),
  accountNumber: z.string().trim().min(1, "Type the number."),
})

function DetailsForm({ organizerId, details, close }: { organizerId: string; details?: Details | null; close: () => void }) {
  const save = api.useMutation("put", "/api/v1/organizers/{organizerId}/payout-details")
  const form = useZodForm(schema, { method: details?.method ?? "MobileMoney", institution: details?.institution ?? "", accountName: details?.accountName ?? "", accountNumber: details?.accountNumber ?? "" })
  return (
    <Form
      form={form}
      submit="Save"
      onSubmit={async (body) => {
        await save.mutateAsync({ params: { path: { organizerId } }, body })
        toast.success("Saved.")
        close()
      }}
    >
      <SelectField name="method" label="How" options={[{ value: "MobileMoney", label: "Mobile money" }, { value: "Bank", label: "Bank" }]} />
      <TextField name="institution" label="Network or bank" placeholder="MTN" />
      <TextField name="accountName" label="Name on the account" />
      <TextField name="accountNumber" label="Phone or account number" />
    </Form>
  )
}
