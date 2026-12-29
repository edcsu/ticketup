"use client"

import { useRouter } from "next/navigation"
import { api } from "@/lib/api"
import { useOrganizers } from "@/lib/session"
import { PageTitle } from "@/components/bits"
import { EventForm } from "../event-form"

export default function NewEventPage() {
  const router = useRouter()
  const { current } = useOrganizers()
  const create = api.useMutation("post", "/api/v1/organizers/{organizerId}/events")
  return (
    <>
      <PageTitle title="New event" note="It stays a draft until you publish it." />
      <EventForm
        submit="Create event"
        onSave={async (body) => {
          const id = await create.mutateAsync({ params: { path: { organizerId: current!.id } }, body })
          router.push(`/organizer/events/${id}?tab=tickets`)
        }}
      />
    </>
  )
}
