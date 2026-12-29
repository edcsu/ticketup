"use client"

import { Suspense, useEffect } from "react"
import { useParams, usePathname, useRouter, useSearchParams } from "next/navigation"
import { ExternalLinkIcon } from "lucide-react"
import { toast } from "sonner"
import { api, type Permission, type Schemas } from "@/lib/api"
import { useLive } from "@/lib/live"
import { useOrganizers } from "@/lib/session"
import { dateTime } from "@/lib/time"
import { ActionButton, ButtonLink, Confirm, Loaded, PageTitle, Status } from "@/components/bits"
import { Button } from "@/components/ui/button"
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs"
import { EventForm } from "../event-form"
import { Documents } from "./documents"
import { Guests, PromoCodes } from "./promotions"
import { Attendees, Orders, Summary } from "./sales"
import { TicketTypes } from "./ticket-types"

export type EventInfo = Schemas["EventResponse"]

const tabs: { id: string; label: string; needs: Permission; show: React.ComponentType<{ event: EventInfo }> }[] = [
  { id: "sales", label: "Sales", needs: "ViewReports", show: Summary },
  { id: "tickets", label: "Tickets", needs: "ManageTickets", show: TicketTypes },
  { id: "orders", label: "Orders", needs: "ViewOrders", show: Orders },
  { id: "attendees", label: "Attendees", needs: "ViewAttendees", show: Attendees },
  { id: "promos", label: "Promo codes", needs: "ManagePromotions", show: PromoCodes },
  { id: "guests", label: "Guests", needs: "ManagePromotions", show: Guests },
  { id: "files", label: "Files", needs: "ManageDocuments", show: Documents },
  { id: "details", label: "Details", needs: "EditEvents", show: Details },
]

export default function EventPage() {
  return (
    <Suspense>
      <EventAdmin />
    </Suspense>
  )
}

function EventAdmin() {
  const { id } = useParams<{ id: string }>()
  useLive(id)
  const { can } = useOrganizers()
  const router = useRouter()
  const path = usePathname()
  const event = api.useQuery("get", "/api/v1/events/{eventId}", { params: { path: { eventId: id } } })
  const publish = api.useMutation("post", "/api/v1/events/{eventId}/publish")
  const cancel = api.useMutation("post", "/api/v1/events/{eventId}/cancel")
  const mine = tabs.filter((t) => can(t.needs))
  const wanted = useSearchParams().get("tab")
  const tab = mine.find((t) => t.id === wanted) ?? mine[0]
  const params = { params: { path: { eventId: id } } }
  const isReady = !!event.data
  const tabId = tab?.id
  // On a phone the open tab can be off to the side.
  useEffect(() => {
    if (isReady && tabId) document.getElementById(`tab-${tabId}`)?.scrollIntoView({ block: "nearest", inline: "center" })
  }, [isReady, tabId])

  return (
    <Loaded query={event}>
      {(e) => (
        <>
          <PageTitle
            title={e.name}
            note={
              <>
                {dateTime(e.startsAtUtc)}, {e.venue}
              </>
            }
          >
            <Status value={e.status} />
            <ButtonLink href={`/events/${id}`} variant="outline">
              <ExternalLinkIcon /> {e.status === "Draft" ? "Preview" : "View"}
            </ButtonLink>
            {can("EditEvents") && e.status === "Draft" && (
              <ActionButton onAction={() => publish.mutateAsync(params).then(() => toast.success("Your event is live."))}>Publish</ActionButton>
            )}
            {can("EditEvents") && e.status === "Published" && (
              <Confirm
                trigger={<Button variant="outline">Cancel event</Button>}
                title={`Cancel ${e.name}?`}
                text="Sales stop right away. Everyone who paid gets their money back, and we email them. You can't undo this."
                yes="Cancel the event"
                onYes={() => cancel.mutateAsync(params).then(() => toast.success("The event is cancelled. Refunds are on their way."))}
              />
            )}
          </PageTitle>
          {tab && (
            <Tabs value={tab.id} onValueChange={(next) => router.replace(`${path}?tab=${next}`, { scroll: false })} className="min-w-0 gap-4">
              <div className="overflow-x-auto pb-1">
                <TabsList variant="line">
                  {mine.map((t) => (
                    <TabsTrigger key={t.id} id={`tab-${t.id}`} value={t.id}>
                      {t.label}
                    </TabsTrigger>
                  ))}
                </TabsList>
              </div>
              <TabsContent value={tab.id} className="grid gap-4">
                <tab.show event={e} />
              </TabsContent>
            </Tabs>
          )}
        </>
      )}
    </Loaded>
  )
}

function Details({ event }: { event: EventInfo }) {
  const save = api.useMutation("put", "/api/v1/events/{eventId}")
  return <EventForm event={event} submit="Save" onSave={(body) => save.mutateAsync({ params: { path: { eventId: event.id } }, body }).then(() => toast.success("Saved."))} />
}
