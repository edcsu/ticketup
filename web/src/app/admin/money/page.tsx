"use client"

import { useState } from "react"
import { toast } from "sonner"
import { z } from "zod"
import { api, type Schemas } from "@/lib/api"
import { money, toMajor, toMinor } from "@/lib/money"
import { usePayoutDetails } from "@/lib/session"
import { date } from "@/lib/time"
import { DataTable, Loaded, PageTitle, Pager, Panel, Popup, word } from "@/components/bits"
import { Form, TextField, useZodForm } from "@/components/form"
import { Button } from "@/components/ui/button"

type Row = { organizerId: string; organizerName: string; balance: Schemas["Balance"] }

export default function AdminMoneyPage() {
  const [page, setPage] = useState(1)
  const balances = api.useQuery("get", "/api/v1/admin/balances")
  const payouts = api.useQuery("get", "/api/v1/admin/payouts", { params: { query: { page } } })
  return (
    <>
      <PageTitle title="Payouts" note="Send the money yourself first, then record it here." />
      <Panel title="What we owe">
        <Loaded query={balances}>
          {(list) => (
            <DataTable
              rows={list.flatMap((o) => o.balances.map((balance): Row => ({ organizerId: o.organizerId, organizerName: o.organizerName, balance })))}
              rowKey={(r) => r.organizerId + r.balance.currency}
              empty="Nothing owed yet."
              columns={[
                { title: "Organizer", cell: (r) => r.organizerName },
                { title: "Ready to pay", cell: (r) => <span className="font-medium">{money(r.balance.payable, r.balance.currency)}</span>, right: true },
                { title: "Whole balance", cell: (r) => money(r.balance.total, r.balance.currency), right: true },
                { title: "Paid so far", cell: (r) => money(Math.abs(r.balance.paidOut), r.balance.currency), right: true },
                {
                  title: "",
                  right: true,
                  cell: (r) =>
                    r.balance.payable > 0 && (
                      <Popup trigger={<Button size="sm">Record payout</Button>} title={`Pay ${r.organizerName}`}>
                        {(close) => <PayoutForm row={r} close={close} />}
                      </Popup>
                    ),
                },
              ]}
            />
          )}
        </Loaded>
      </Panel>
      <Panel title="Past payouts">
        <Loaded query={payouts}>
          {(list) => (
            <>
              <DataTable
                rows={list.items}
                rowKey={(p) => p.id}
                empty="No payouts yet."
                columns={[
                  { title: "Date", cell: (p) => date(p.createdAtUtc) },
                  { title: "Organizer", cell: (p) => p.organizerName },
                  { title: "Reference", cell: (p) => p.reference },
                  { title: "Amount", cell: (p) => money(p.amount, p.currency), right: true },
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
  amount: z.string().regex(/^\d+(\.\d{1,2})?$/, "Type an amount."),
  reference: z.string().trim().min(1, "Add the reference from your bank or mobile money."),
  note: z.string(),
})

function PayoutForm({ row, close }: { row: Row; close: () => void }) {
  const { currency, payable } = row.balance
  const params = { path: { organizerId: row.organizerId } }
  const details = usePayoutDetails(row.organizerId)
  const record = api.useMutation("post", "/api/v1/admin/organizers/{organizerId}/payouts")
  const form = useZodForm(schema, { amount: String(toMajor(payable, currency)), reference: "", note: "" })
  return (
    <>
      <div className="rounded-lg bg-muted p-3 text-sm">
        {details.data ? (
          <>
            {word(details.data.method)}, {details.data.institution}
            <span className="block font-medium">
              {details.data.accountName}, {details.data.accountNumber}
            </span>
            <span className="text-xs text-muted-foreground">Last changed {date(details.data.changedAtUtc)}</span>
          </>
        ) : details.data === null ? (
          "They haven't said where to send the money yet."
        ) : (
          "Loading…"
        )}
      </div>
      <Form
        form={form}
        submit="Record payout"
        onSubmit={async (v) => {
          await record.mutateAsync({ params, body: { currency, amount: toMinor(v.amount, currency), reference: v.reference, note: v.note || null } })
          toast.success("Recorded. We emailed the organizer.")
          close()
        }}
      >
        <TextField name="amount" label={`Amount in ${currency}`} inputMode="decimal" hint={`Up to ${money(payable, currency)}.`} />
        <TextField name="reference" label="Reference" />
        <TextField name="note" label="Note" />
      </Form>
    </>
  )
}
