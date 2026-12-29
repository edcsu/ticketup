"use client"

import { useEffect, useState } from "react"
import { useParams, useRouter } from "next/navigation"
import { Loader2Icon } from "lucide-react"
import { z } from "zod"
import { api, type Schemas } from "@/lib/api"
import { useLive } from "@/lib/live"
import { money } from "@/lib/money"
import { useFeature } from "@/lib/session"
import { dateTime } from "@/lib/time"
import { ActionButton, ButtonLink, clock, Confirm, Empty, Loaded, PageTitle, Panel, SignedIn, useSecondsLeft } from "@/components/bits"
import { Form, TextField, useZodForm } from "@/components/form"
import { Button } from "@/components/ui/button"

type Order = Schemas["OrderResponse"]

export default function CheckoutPage() {
  return (
    <SignedIn>
      <Checkout id={useParams<{ id: string }>().id} />
    </SignedIn>
  )
}

function Checkout({ id }: { id: string }) {
  useLive()
  const router = useRouter()
  const order = api.useQuery("get", "/api/v1/orders/{orderId}", { params: { path: { orderId: id } } }, { refetchInterval: 4_000 })
  const isDone = order.data?.status === "Completed"
  useEffect(() => {
    if (isDone) router.replace(`/orders/${id}`)
  }, [isDone, id, router])

  return (
    <div className="mx-auto max-w-2xl">
      <Loaded query={order}>
        {(o) =>
          o.status === "Held" || isDone ? (
            <OpenOrder order={o} />
          ) : (
            <Empty
              title={o.status === "Expired" ? "Your hold has ended" : "This order is closed"}
              text={o.status === "Expired" ? "Your tickets went back on sale. If you just paid, we'll give you the seats if they're still free, or all your money back." : "If you paid, your money is on its way back."}
            >
              <ButtonLink href={`/events/${o.eventId}`}>Back to the event</ButtonLink>
              <ButtonLink href={`/orders/${o.id}`} variant="outline">
                See the order
              </ButtonLink>
            </Empty>
          )
        }
      </Loaded>
    </div>
  )
}

function OpenOrder({ order }: { order: Order }) {
  const router = useRouter()
  const seconds = useSecondsLeft(order.holdExpiresAtUtc)
  const promoOn = useFeature("Promotions.Codes")
  const path = { params: { path: { orderId: order.id } } }
  const payment = api.useQuery("get", "/api/v1/orders/{orderId}/payment", path, { refetchInterval: 4_000 })
  const cancel = api.useMutation("post", "/api/v1/orders/{orderId}/cancel")
  const confirm = api.useMutation("post", "/api/v1/orders/{orderId}/confirm")
  const paid = payment.data?.payment?.status === "Succeeded" || order.status === "Completed"

  return (
    <div className="grid gap-6">
      <PageTitle title={order.eventName} note={dateTime(order.eventStartsAtUtc)}>
        {!paid && (
          <p className="text-right text-sm text-muted-foreground">
            Held for you
            <span className="block text-2xl font-semibold text-foreground tabular-nums" role="timer">
              {clock(seconds)}
            </span>
          </p>
        )}
      </PageTitle>
      <Panel title="Your order">
        <Lines order={order} />
        {promoOn && !order.checkoutStarted && <Promo order={order} />}
      </Panel>
      {paid ? (
        <Panel>
          <p className="flex items-center gap-2" role="status">
            <Loader2Icon className="size-4 animate-spin" /> Payment received. We&apos;re making your tickets.
          </p>
        </Panel>
      ) : order.total === 0 ? (
        <ActionButton size="lg" onAction={() => confirm.mutateAsync(path)}>
          Get my tickets
        </ActionButton>
      ) : (
        <Loaded query={payment}>{(p) => <Pay order={order} info={p} />}</Loaded>
      )}
      {!paid && payment.data?.payment?.status !== "Pending" && (
        <Confirm
          trigger={<Button variant="link" className="justify-self-center text-muted-foreground" />}
          title="Give up these tickets?"
          text="They go back on sale right away."
          yes="Give them up"
          onYes={async () => {
            await cancel.mutateAsync(path)
            router.replace(`/events/${order.eventId}`)
          }}
        />
      )}
    </div>
  )
}

function Lines({ order }: { order: Order }) {
  return (
    <dl className="grid gap-2 text-sm tabular-nums">
      {order.lines.map((l) => (
        <div key={l.ticketTypeId} className="flex justify-between">
          <dt>
            {l.quantity} × {l.typeName}
          </dt>
          <dd>{money(l.quantity * l.unitPrice, order.currency)}</dd>
        </div>
      ))}
      {order.discount > 0 && (
        <div className="flex justify-between">
          <dt>Discount, code {order.promoCode}</dt>
          <dd>−{money(order.discount, order.currency)}</dd>
        </div>
      )}
      <div className="flex justify-between border-t pt-2 text-base font-semibold">
        <dt>Total</dt>
        <dd>{money(order.total, order.currency)}</dd>
      </div>
    </dl>
  )
}

const promoSchema = z.object({ code: z.string().trim().min(1, "Type a code first.") })

function Promo({ order }: { order: Order }) {
  const apply = api.useMutation("put", "/api/v1/orders/{orderId}/promo")
  const form = useZodForm(promoSchema, { code: "" })
  const send = (code: string) => apply.mutateAsync({ params: { path: { orderId: order.id } }, body: { code } })
  if (order.promoCode)
    return (
      <ActionButton variant="ghost" size="sm" className="justify-self-start" onAction={() => send("")}>
        Remove code {order.promoCode}
      </ActionButton>
    )
  return (
    <Form form={form} submit="Use code" onSubmit={(v) => send(v.code)} className="grid-cols-[1fr_auto] items-end [&>button]:mb-0">
      <TextField name="code" label="Promo code" autoComplete="off" />
    </Form>
  )
}

function Pay({ order, info }: { order: Order; info: Schemas["OrderPaymentResponse"] }) {
  const start = api.useMutation("post", "/api/v1/orders/{orderId}/payment")
  const abandon = api.useMutation("post", "/api/v1/payments/{paymentId}/abandon")
  const [method, setMethod] = useState(info.methods[0]?.id)
  const [phone, setPhone] = useState("")
  const payment = info.payment
  const chosen = info.methods.find((m) => m.id === method)

  if (payment?.status === "NeedsReview")
    return (
      <Panel title="We're checking your payment">
        <p className="text-sm text-muted-foreground">The amount we got doesn&apos;t match this order. Someone will look at it and contact you.</p>
      </Panel>
    )

  if (payment?.status === "Pending")
    return (
      <Panel title={payment.kind === "Phone" ? "Check your phone" : "Waiting for your payment"}>
        <p className="flex items-center gap-2 text-sm" role="status">
          <Loader2Icon className="size-4 animate-spin" />
          {payment.kind === "Phone" ? "Approve the payment on your phone. This page updates by itself." : "Finish on the payment page. This page updates by itself."}
        </p>
        {payment.problem && <p className="text-sm text-destructive">{payment.problem}</p>}
        <div className="flex flex-wrap gap-2">
          {payment.redirectUrl && (
            <a href={payment.redirectUrl} className="inline-flex h-9 items-center rounded-lg bg-primary px-3 text-sm font-medium text-primary-foreground">
              {payment.kind === "Phone" ? "Open the pretend phone" : "Open the payment page"}
            </a>
          )}
          <ActionButton variant="outline" size="lg" onAction={() => abandon.mutateAsync({ params: { path: { paymentId: payment.id } } })}>
            Pay another way
          </ActionButton>
        </div>
      </Panel>
    )

  return (
    <Panel title="How do you want to pay?">
      {payment?.status === "Failed" && (
        <p role="alert" className="text-sm text-destructive">
          {payment.problem} You can try again.
        </p>
      )}
      {info.methods.length === 0 && <p className="text-sm text-muted-foreground">There is no way to pay in {order.currency} right now. Please try again later.</p>}
      <fieldset className="grid gap-2">
        <legend className="sr-only">Ways to pay</legend>
        {info.methods.map((m) => (
          <label key={m.id} className="flex cursor-pointer items-center gap-3 rounded-lg border p-3 text-sm has-checked:border-foreground has-focus-visible:ring-2">
            <input type="radio" name="method" className="accent-current" checked={method === m.id} onChange={() => setMethod(m.id)} />
            {m.label}
          </label>
        ))}
      </fieldset>
      {chosen?.kind === "Phone" && (
        <label className="grid gap-1.5 text-sm font-medium">
          Phone number
          <input
            type="tel"
            autoComplete="tel"
            placeholder="+256700123456"
            value={phone}
            onChange={(e) => setPhone(e.target.value)}
            className="h-9 rounded-lg border bg-transparent px-2.5 font-normal"
          />
        </label>
      )}
      {chosen && (
        <ActionButton
          size="lg"
          onAction={async () => {
            const started = await start.mutateAsync({ params: { path: { orderId: order.id } }, body: { method: chosen.id, phone: chosen.kind === "Phone" ? phone : null } })
            if (started.kind === "Redirect" && started.redirectUrl && started.status === "Pending") window.location.assign(started.redirectUrl)
          }}
        >
          Pay {money(order.total, order.currency)}
        </ActionButton>
      )}
    </Panel>
  )
}
