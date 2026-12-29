"use client"

import { useState } from "react"
import { MutationCache, QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { ThemeProvider } from "next-themes"
import { Toaster } from "sonner"
import { TooltipProvider } from "@/components/ui/tooltip"
import { ApiError } from "@/lib/api"

export function Providers({ children }: { children: React.ReactNode }) {
  const [client] = useState(() => {
    const queries: QueryClient = new QueryClient({
      defaultOptions: {
        queries: {
          staleTime: 5_000,
          // A clear "no" won't change by asking again.
          retry: (count, error) => count < 2 && !(error instanceof ApiError && error.status < 500),
        },
      },
      // After any change, refresh what's on screen. Simple, and never out of date.
      mutationCache: new MutationCache({ onSuccess: () => void queries.invalidateQueries() }),
    })
    return queries
  })
  return (
    <QueryClientProvider client={client}>
      <ThemeProvider attribute="class" defaultTheme="system" enableSystem disableTransitionOnChange>
        <TooltipProvider>{children}</TooltipProvider>
        <Toaster position="top-center" richColors closeButton />
      </ThemeProvider>
    </QueryClientProvider>
  )
}
