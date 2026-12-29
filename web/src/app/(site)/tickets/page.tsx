"use client"

import { DownloadIcon, FileIcon } from "lucide-react"
import { QRCodeSVG } from "qrcode.react"
import { api, download, type Schemas } from "@/lib/api"
import { useLive } from "@/lib/live"
import { dateTime } from "@/lib/time"
import { ActionButton, ButtonLink, Empty, Loaded, PageTitle, SignedIn, Status } from "@/components/bits"

type Ticket = Schemas["TicketResponse"]

export default function TicketsPage() {
  return (
    <SignedIn>
      <Tickets />
    </SignedIn>
  )
}

function Tickets() {
  useLive()
  const tickets = api.useQuery("get", "/api/v1/me/tickets")
  return (
    <div className="mx-auto grid max-w-3xl gap-8">
      <PageTitle title="My tickets" note="Show the code at the gate. Each one works once." />
      <Loaded query={tickets}>
        {(all) => {
          const events = [...Map.groupBy(all, (t) => t.eventId).values()]
          return (
            <>
              {events.length === 0 && (
                <Empty title="No tickets yet" text="Tickets you buy or get as a guest show up here.">
                  <ButtonLink href="/">See what&apos;s on</ButtonLink>
                </Empty>
              )}
              {events.map((list) => (
                <EventTickets key={list[0].eventId} tickets={list} />
              ))}
            </>
          )
        }}
      </Loaded>
    </div>
  )
}

function EventTickets({ tickets }: { tickets: Ticket[] }) {
  const first = tickets[0]
  return (
    <section className="grid gap-4">
      <div>
        <h2 className="text-lg font-semibold">{first.eventName}</h2>
        <p className="text-sm text-muted-foreground">
          {dateTime(first.startsAtUtc)}, {first.venue}
        </p>
      </div>
      <ul className="grid gap-4 sm:grid-cols-2">
        {tickets.map((t) => (
          <li key={t.id} className="overflow-hidden rounded-xl border">
            <div className="flex items-center justify-between gap-2 p-4">
              <div>
                <p className="font-medium">{t.typeName}</p>
                <p className="text-sm text-muted-foreground">{t.holderName}</p>
              </div>
              <Status value={t.status} />
            </div>
            {t.code && (
              <div className="grid justify-items-center gap-3 border-t border-dashed p-5">
                {/* Always black on white, so scanners can read it in dark mode too. */}
                <div className={t.status === "Used" ? "rounded-lg bg-white p-3 opacity-30" : "rounded-lg bg-white p-3"}>
                  <QRCodeSVG value={t.code} size={176} title={`Ticket code ${t.code}`} />
                </div>
                <p className="font-mono text-sm tracking-wider">{t.code.match(/.{4}/g)?.join(" ")}</p>
                <ActionButton variant="ghost" size="sm" onAction={() => download(`/api/v1/tickets/${t.id}/pdf`)}>
                  <DownloadIcon /> PDF
                </ActionButton>
              </div>
            )}
          </li>
        ))}
      </ul>
      {tickets.some((t) => t.code) && <EventFiles eventId={first.eventId} />}
    </section>
  )
}

function EventFiles({ eventId }: { eventId: string }) {
  const { data = [] } = api.useQuery("get", "/api/v1/events/{eventId}/documents", { params: { path: { eventId } } })
  if (data.length === 0) return null
  return (
    <div className="flex flex-wrap items-center gap-2">
      <span className="text-sm text-muted-foreground">Files from the organizer</span>
      {data.map((d) => (
        <ActionButton key={d.id} variant="outline" size="sm" onAction={() => download(`/api/v1/documents/${d.id}/download`)}>
          <FileIcon /> {d.name}
        </ActionButton>
      ))}
    </div>
  )
}
