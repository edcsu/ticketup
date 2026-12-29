"use client"

import { useState } from "react"
import { z } from "zod"
import { api, type Schemas } from "@/lib/api"
import { money } from "@/lib/money"
import { shortDateTime } from "@/lib/time"
import { ActionButton, DataTable, Loaded, PageTitle, Pager, Panel, Popup, Status, word } from "@/components/bits"
import { Form, Pick, TextField, useZodForm } from "@/components/form"
import { Button } from "@/components/ui/button"

type RefundStatus = Schemas["RefundStatus"]
type PaymentStatus = Schemas["PaymentStatus"]
const any = { value: "", label: "Any status" }
const options = (list: string[]) => [any, ...list.map((s) => ({ value: s, label: word(s) }))]

export default function RefundsPage() {
  return (
    <>
      <PageTitle title="Refunds and payments" note="Refunds that keep failing land here, so you can pay them back by hand." />
      <Refunds />
      <Payments />
    </>
  )
}

function Refunds() {
  const [status, setStatus] = useState("")
  const [page, setPage] = useState(1)
  const refunds = api.useQuery("get", "/api/v1/admin/refunds", { params: { query: { status: (status || undefined) as RefundStatus | undefined, page } } }, { refetchInterval: 10_000 })
  const retry = api.useMutation("post", "/api/v1/admin/refunds/{refundId}/retry")
  return (
    <Panel title="Refunds" action={<Pick aria-label="Refund status" value={status} onChange={(v) => { setStatus(v); setPage(1) }} options={options(["NeedsAttention", "Pending", "Sent", "Done"])} />}>
      <Loaded query={refunds}>
        {(list) => (
          <>
            <DataTable
              rows={list.items}
              rowKey={(r) => r.id}
              empty="No refunds here."
              columns={[
                { title: "Order", cell: (r) => <span className="font-mono text-xs">{r.orderReference}</span> },
                { title: "Buyer", cell: (r) => <>{r.buyerName}<span className="block text-xs text-muted-foreground">{r.phone ?? r.buyerEmail}</span></> },
                { title: "Amount", cell: (r) => money(r.amount, r.currency), right: true },
                { title: "Reason", cell: (r) => <span className="block max-w-64 whitespace-normal">{r.problem ?? r.reason}</span> },
                { title: "Status", cell: (r) => <Status value={r.status} /> },
                {
                  title: "",
                  right: true,
                  cell: (r) =>
                    r.status === "NeedsAttention" && (
                      <>
                        <ActionButton variant="ghost" size="sm" onAction={() => retry.mutateAsync({ params: { path: { refundId: r.id } } })}>
                          Try again
                        </ActionButton>
                        <Popup trigger={<Button variant="outline" size="sm">Paid by hand</Button>} title="Paid by hand" text={`You sent ${money(r.amount, r.currency)} to ${r.buyerName} yourself.`}>
                          {(close) => <ByHandForm refundId={r.id} close={close} />}
                        </Popup>
                      </>
                    ),
                },
              ]}
            />
            <Pager {...list} onPage={setPage} />
          </>
        )}
      </Loaded>
    </Panel>
  )
}

const schema = z.object({ reference: z.string().trim().min(1, "Add the reference.") })

function ByHandForm({ refundId, close }: { refundId: string; close: () => void }) {
  const save = api.useMutation("post", "/api/v1/admin/refunds/{refundId}/paid-by-hand")
  const form = useZodForm(schema, { reference: "" })
  return (
    <Form form={form} submit="Save" onSubmit={(body) => save.mutateAsync({ params: { path: { refundId } }, body }).then(close)}>
      <TextField name="reference" label="Reference" hint="From your bank or mobile money." />
    </Form>
  )
}

function Payments() {
  const [status, setStatus] = useState("")
  const [page, setPage] = useState(1)
  const payments = api.useQuery("get", "/api/v1/admin/payments", { params: { query: { status: (status || undefined) as PaymentStatus | undefined, page } } })
  return (
    <Panel title="Payments" action={<Pick aria-label="Payment status" value={status} onChange={(v) => { setStatus(v); setPage(1) }} options={options(["NeedsReview", "Pending", "Succeeded", "Failed", "Abandoned"])} />}>
      <Loaded query={payments}>
        {(list) => (
          <>
            <DataTable
              rows={list.items}
              rowKey={(p) => p.id}
              empty="No payments here."
              columns={[
                { title: "When", cell: (p) => shortDateTime(p.createdAtUtc) },
                { title: "Provider", cell: (p) => p.provider },
                { title: "Reference", cell: (p) => <span className="font-mono text-xs">{p.providerReference}</span> },
                { title: "Amount", cell: (p) => money(p.amount, p.currency), right: true },
                { title: "Status", cell: (p) => <Status value={p.status} /> },
                { title: "Problem", cell: (p) => <span className="block max-w-64 whitespace-normal">{p.problem}</span> },
              ]}
            />
            <Pager {...list} onPage={setPage} />
          </>
        )}
      </Loaded>
    </Panel>
  )
}
