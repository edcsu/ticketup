import type { Metadata } from "next"
import { EventView } from "./event-view"

const apiUrl = process.env.API_URL ?? "http://localhost:5080"

type Props = { params: Promise<{ id: string }> }

/** Gives shared links the event's name. */
export async function generateMetadata({ params }: Props): Promise<Metadata> {
  const { id } = await params
  try {
    const response = await fetch(`${apiUrl}/api/v1/events/${encodeURIComponent(id)}`, { cache: "no-store" })
    if (!response.ok) return {}
    const event = await response.json()
    return { title: event.name, description: String(event.description).slice(0, 160) }
  } catch {
    return {}
  }
}

export default async function EventPage({ params }: Props) {
  return <EventView id={(await params).id} />
}
