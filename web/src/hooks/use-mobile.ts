import { useSyncExternalStore } from "react"

const query = "(max-width: 767px)"

function subscribe(tell: () => void) {
  const media = window.matchMedia(query)
  media.addEventListener("change", tell)
  return () => media.removeEventListener("change", tell)
}

export function useIsMobile() {
  return useSyncExternalStore(subscribe, () => window.matchMedia(query).matches, () => false)
}
