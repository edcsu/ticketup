"use client"

import { useState } from "react"
import { useRouter } from "next/navigation"
import { CalendarIcon, MapPinIcon, MinusIcon, PlusIcon } from "lucide-react"
import { toast } from "sonner"
import { api, type Schemas } from "@/lib/api"
import { useLive } from "@/lib/live"
import { money, price } from "@/lib/money"
import { useFeature, useMe } from "@/lib/session"
import { dateTime, shortDateTime, time } from "@/lib/time"
import { ActionButton, ButtonLink, Loaded, Panel } from "@/components/bits"
import { Cover } from "@/components/cover"
import { Button } from "@/components/ui/button"

type TicketType = Schemas["TicketTypeResponse"]

export function EventView({ id }: { id: string }) {
  useLive(id)
  const event = api.useQuery("get", "/api/v1/events/{eventId}", { params: { path: { eventId: id } } })
  return (
    <Loaded query={event}>
      {(e) => (
        <div className="grid gap-8 lg:grid-cols-[1fr_380px]">
          <article className="grid content-start gap-6">
            <div className="aspect-[2/1] overflow-hidden rounded-xl border">
              <Cover coverId={e.coverId} startsAt={e.startsAtUtc} />
            </div>
            <div className="grid gap-3">
              <h1 className="text-3xl font-semibold tracking-tight text-balance">{e.name}</h1>
              {e.status === "Cancelled" && <p className="font-medium text-destructive">This event was cancelled. Everyone who paid gets their money back.</p>}
              <p className="flex items-center gap-2 text-sm">
                <CalendarIcon className="size-4 text-muted-foreground" />
                {dateTime(e.startsAtUtc)} to {time(e.endsAtUtc)}
              </p>
              <p className="flex items-center gap-2 text-sm">
                <MapPinIcon className="size-4 text-muted-foreground" />
                {e.venue}
              </p>
            </div>
            <p className="max-w-prose whitespace-pre-line text-muted-foreground">{e.description}</p>
            <p className="text-sm text-muted-foreground">
              By {e.organizerName}.{" "}
              <a href={`mailto:${e.organizerEmail}`} className="underline underline-offset-4">
                Ask a question
              </a>
            </p>
          </article>
          {e.status !== "Cancelled" && (
            <aside className="lg:sticky lg:top-20 lg:self-start">
              <Tickets event={e} />
            </aside>
          )}
        </div>
      )}
    </Loaded>
  )
}

function Tickets({ event }: { event: Schemas["EventResponse"] }) {
  const router = useRouter()
  const { me } = useMe()
  const path = { params: { path: { eventId: event.id } } }
  const types = api.useQuery("get", "/api/v1/events/{eventId}/ticket-types", path, { refetchInterval: 30_000 })
  const mine = api.useQuery("get", "/api/v1/events/{eventId}/me", path, { enabled: !!me })
  const canOrder = useFeature("Ticketing.NewOrders")
  const [wanted, setWanted] = useState<Record<string, number>>({})
  const order = api.useMutation("post", "/api/v1/events/{eventId}/orders")

  const signIn = () => router.push(`/sign-in?next=/events/${event.id}`)
  const count = (t: TicketType) => Math.min(wanted[t.id] ?? 0, t.available, t.maxPerOrder)

  const hold = async (list: TicketType[]) => {
    if (!me) return signIn()
    const items = list.filter((t) => count(t) > 0).map((t) => ({ ticketTypeId: t.id, quantity: count(t) }))
    router.push(`/checkout/${await order.mutateAsync({ ...path, body: { items } })}`)
  }

  return (
    <div className="grid gap-4">
      {mine.data?.openOrderId && (
        <Panel title={mine.data.offeredFromWaitingList ? "It's your turn" : "Your tickets are on hold"}>
          <p className="text-sm text-muted-foreground">Finish your order before {shortDateTime(mine.data.holdExpiresAtUtc!)}.</p>
          <ButtonLink href={`/checkout/${mine.data.openOrderId}`} size="lg">
            Continue
          </ButtonLink>
        </Panel>
      )}
      {!!mine.data?.ticketCount && (
        <p className="text-sm">
          You have {mine.data.ticketCount} {mine.data.ticketCount === 1 ? "ticket" : "tickets"} for this.{" "}
          <a href="/tickets" className="underline underline-offset-4">
            See them
          </a>
        </p>
      )}
      <Panel title="Tickets">
        <Loaded query={types}>
          {(list) => {
            const total = list.reduce((sum, t) => sum + count(t) * t.price, 0)
            const picked = list.reduce((sum, t) => sum + count(t), 0)
            return (
              <>
                {list.length === 0 && <p className="text-sm text-muted-foreground">Tickets are not on sale yet.</p>}
                <ul className="divide-y">
                  {list.map((t) => (
                    <li key={t.id} className="grid gap-3 py-4 first:pt-0">
                      <div className="flex items-start justify-between gap-4">
                        <div>
                          <p className="font-medium">{t.name}</p>
                          <p className="text-sm tabular-nums">{price(t.price, t.currency)}</p>
                          {t.description && <p className="mt-1 text-sm text-muted-foreground">{t.description}</p>}
                          <p className="mt-1 text-xs text-muted-foreground">
                            <Availability type={t} />
                          </p>
                        </div>
                        {t.state === "OnSale" && canOrder && (
                          <div className="flex items-center gap-2">
                            <Button variant="outline" size="icon" aria-label={`One less ${t.name}`} disabled={count(t) === 0} onClick={() => setWanted({ ...wanted, [t.id]: count(t) - 1 })}>
                              <MinusIcon />
                            </Button>
                            <span className="w-6 text-center tabular-nums" aria-live="polite" aria-label={`${t.name} count`}>
                              {count(t)}
                            </span>
                            <Button
                              variant="outline"
                              size="icon"
                              aria-label={`One more ${t.name}`}
                              disabled={count(t) >= Math.min(t.available, t.maxPerOrder)}
                              onClick={() => setWanted({ ...wanted, [t.id]: count(t) + 1 })}
                            >
                              <PlusIcon />
                            </Button>
                          </div>
                        )}
                      </div>
                      {t.state === "SoldOut" && canOrder && (
                        <WaitingLine type={t} eventId={event.id} place={mine.data?.waiting.find((w) => w.ticketTypeId === t.id)} hasHold={!!mine.data?.openOrderId} onSignIn={me ? undefined : signIn} />
                      )}
                    </li>
                  ))}
                </ul>
                {!canOrder && list.length > 0 && <p className="text-sm text-muted-foreground">New orders are paused right now. Please check back soon.</p>}
                {canOrder && list.some((t) => t.state === "OnSale") && (
                  <div className="grid gap-2">
                    <ActionButton size="lg" disabled={picked === 0 || !!mine.data?.openOrderId} onAction={() => hold(list)}>
                      {picked === 0 ? "Pick your tickets" : total === 0 ? `Get ${picked} for free` : `Continue, ${money(total, event.currency)}`}
                    </ActionButton>
                    <p className="text-xs text-muted-foreground">We hold your tickets for 30 minutes while you finish.</p>
                  </div>
                )}
              </>
            )
          }}
        </Loaded>
      </Panel>
    </div>
  )
}

function Availability({ type }: { type: TicketType }) {
  if (type.state === "NotStarted") return <>On sale from {shortDateTime(type.salesStartUtc!)}</>
  if (type.state === "Ended") return <>Sales have ended</>
  if (type.state === "SoldOut") return <>Sold out{type.waiting > 0 && `. ${type.waiting} waiting`}</>
  return type.available <= 10 ? <>Only {type.available} left</> : <>Available</>
}

function WaitingLine({ type, eventId, place, hasHold, onSignIn }: { type: TicketType; eventId: string; place?: Schemas["WaitingPlace"]; hasHold: boolean; onSignIn?: () => void }) {
  const join = api.useMutation("post", "/api/v1/events/{eventId}/waiting-list")
  const leave = api.useMutation("delete", "/api/v1/waiting-list/{entryId}")
  const [quantity, setQuantity] = useState(1)

  if (place)
    return (
      <div className="flex items-center justify-between gap-2 rounded-lg bg-muted p-3 text-sm">
        <span>
          You are number {place.position} in line for {place.quantity}.
        </span>
        <ActionButton variant="ghost" size="sm" onAction={() => leave.mutateAsync({ params: { path: { entryId: place.id } } })}>
          Leave
        </ActionButton>
      </div>
    )
  if (hasHold) return null
  return (
    <div className="flex items-center gap-2">
      <input
        type="number"
        min={1}
        max={type.maxPerOrder}
        value={quantity}
        onChange={(e) => setQuantity(Number(e.target.value))}
        aria-label={`How many ${type.name} tickets to wait for`}
        className="h-8 w-16 rounded-lg border bg-transparent px-2 text-sm"
      />
      <ActionButton
        variant="outline"
        onAction={async () => {
          if (onSignIn) return onSignIn()
          await join.mutateAsync({ params: { path: { eventId } }, body: { ticketTypeId: type.id, quantity } })
          toast.success("You're in line. We'll email you when it's your turn.")
        }}
      >
        Join the waiting list
      </ActionButton>
    </div>
  )
}
