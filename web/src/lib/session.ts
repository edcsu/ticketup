"use client"

import { useSyncExternalStore } from "react"
import { useQuery } from "@tanstack/react-query"
import { api, client, type Permission } from "./api"

/** The signed-in person. `me` is null when nobody is signed in. */
export function useMe() {
  const { data, isPending } = api.useQuery("get", "/api/v1/me", {}, { retry: false, staleTime: 60_000 })
  return { me: data ?? null, isPending }
}

/** Which features are switched on for you. */
export function useFeature(name: string) {
  const { data } = api.useQuery("get", "/api/v1/features", {}, { staleTime: 30_000 })
  return (data as Record<string, boolean> | undefined)?.[name] ?? false
}

const storageKey = "ticketup.organizer"
const listeners = new Set<() => void>()

export function chooseOrganizer(id: string) {
  localStorage.setItem(storageKey, id)
  listeners.forEach((tell) => tell())
}

/** The organizers you work with, and the one you picked last. */
export function useOrganizers() {
  const { me } = useMe()
  const chosen = useSyncExternalStore(
    (tell) => {
      listeners.add(tell)
      return () => listeners.delete(tell)
    },
    () => localStorage.getItem(storageKey),
    () => null
  )
  const { data, isPending } = api.useQuery("get", "/api/v1/organizers", {}, { enabled: !!me, retry: false, staleTime: 30_000 })
  const all = data ?? []
  const current = all.find((o) => o.id === chosen) ?? all[0] ?? null
  return { all, current, isPending, can: (permission: Permission) => current?.permissions.includes(permission) ?? false }
}

/** Where an organizer's payouts go. `data` is null when they haven't said yet. */
export function usePayoutDetails(organizerId: string) {
  return useQuery({
    queryKey: ["payout-details", organizerId],
    queryFn: async () => (await client.GET("/api/v1/organizers/{organizerId}/payout-details", { params: { path: { organizerId } } })).data || null,
  })
}

/** Starts fresh after signing in or out, so nothing from the last person stays on screen. */
export function goFresh(path: string) {
  window.location.assign(path)
}

/** Only allows pages on this site, so a link can't send people somewhere else after they sign in. */
export function safePath(path: string | null, fallback = "/") {
  return path?.startsWith("/") && !path.startsWith("//") && !path.includes("\\") ? path : fallback
}
