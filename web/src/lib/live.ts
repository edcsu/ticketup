"use client"

import { useEffect } from "react"
import { useQueryClient } from "@tanstack/react-query"
import { HubConnectionBuilder, HubConnectionState, LogLevel, type HubConnection } from "@microsoft/signalr"

let connection: HubConnection | undefined
let starting: Promise<void> | undefined

function connect() {
  connection ??= new HubConnectionBuilder().withUrl("/hubs/live").withAutomaticReconnect().configureLogging(LogLevel.None).build()
  if (connection.state === HubConnectionState.Disconnected) starting = connection.start()
  return { connection, ready: starting ?? Promise.resolve() }
}

/**
 * Refreshes the page when this event, or one of your orders, changes.
 * Pages also refresh by themselves now and then, so a lost connection only makes them slower.
 */
export function useLive(eventId?: string) {
  const queries = useQueryClient()
  useEffect(() => {
    const { connection, ready } = connect()
    const refresh = () => void queries.invalidateQueries()
    const watch = () => (eventId ? connection.invoke("WatchEvent", eventId) : Promise.resolve())
    const onReconnect = () => void watch().then(refresh, () => {})

    connection.on("eventChanged", refresh)
    connection.on("orderChanged", refresh)
    connection.onreconnected(onReconnect)
    ready.then(watch).catch(() => {})
    return () => {
      connection.off("eventChanged", refresh)
      connection.off("orderChanged", refresh)
      if (eventId && connection.state === HubConnectionState.Connected) connection.invoke("StopWatchingEvent", eventId).catch(() => {})
    }
  }, [eventId, queries])
}
