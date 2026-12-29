"use client"

import { useParams, useSearchParams } from "next/navigation"
import { api, type Schemas } from "@/lib/api"
import { money } from "@/lib/money"
import { ActionButton, Loaded, Panel } from "@/components/bits"

const outcomes: { id: NonNullable<Schemas["MockOutcome"]>; label: string }[] = [
  { id: "Approve", label: "Approve" },
  { id: "Decline", label: "Decline" },
  { id: "NeverAnswer", label: "Never answer" },
  { id: "ApproveLate", label: "Approve after the hold ends" },
  { id: "ApproveButRefundFails", label: "Approve, but later refunds fail" },
]

/** Stands in for a real provider's page. It does nothing in Production. */
export default function MockPayPage() {
  const { reference } = useParams<{ reference: string }>()
  const back = useSearchParams().get("return")
  const charge = api.useQuery("get", "/api/v1/dev/mock-payments/{reference}", { params: { path: { reference } } })
  const finish = api.useMutation("post", "/api/v1/dev/mock-payments/{reference}")

  const choose = async (outcome: (typeof outcomes)[number]["id"]) => {
    await finish.mutateAsync({ params: { path: { reference } }, body: { outcome, sendCallback: true } })
    // Only go back to our own pages.
    if (back && URL.canParse(back) && new URL(back).origin === window.location.origin) window.location.assign(back)
  }

  return (
    <div className="mx-auto max-w-sm">
      <Loaded query={charge}>
        {(c) => (
          <Panel title="Test payment">
            <p className="text-3xl font-semibold tabular-nums">{money(c.amount, c.currency)}</p>
            <p className="text-sm text-muted-foreground">No real money moves here. Pick how this payment should end.</p>
            {c.outcome ? (
              <p className="text-sm">You already picked an answer for this payment.</p>
            ) : (
              outcomes.map((o, i) => (
                <ActionButton key={o.id} size="lg" variant={i === 0 ? "default" : "outline"} onAction={() => choose(o.id)}>
                  {o.label}
                </ActionButton>
              ))
            )}
          </Panel>
        )}
      </Loaded>
    </div>
  )
}
