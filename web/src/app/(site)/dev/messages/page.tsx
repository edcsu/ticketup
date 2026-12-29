"use client"

import { useState } from "react"
import { api } from "@/lib/api"
import { shortDateTime } from "@/lib/time"
import { Loaded, PageTitle, Panel } from "@/components/bits"
import { Input } from "@/components/ui/input"

/** Every email and text the app would have sent. It doesn't exist in Production. */
export default function MessagesPage() {
  const [to, setTo] = useState("")
  const messages = api.useQuery("get", "/api/v1/dev/messages", { params: { query: { to: to || undefined } } }, { refetchInterval: 3_000, placeholderData: (old) => old })
  return (
    <div className="mx-auto grid max-w-3xl gap-6">
      <PageTitle title="Test messages" note="Nothing is really sent. Emails and texts land here instead.">
        <Input aria-label="Filter by address" placeholder="Filter by address" value={to} onChange={(e) => setTo(e.target.value)} className="w-60" />
      </PageTitle>
      <Loaded query={messages}>
        {(list) => (
          <>
            {list.length === 0 && <p className="text-sm text-muted-foreground">No messages yet.</p>}
            {list.map((m) => (
              <Panel key={m.id} title={m.subject || "Text message"}>
                <p className="text-xs text-muted-foreground">
                  {m.channel} to {m.to}, {shortDateTime(m.createdAtUtc)}, {m.status.toLowerCase()}
                </p>
                {m.channel === "Email" ? (
                  // The frame can't run scripts. Links open in a new tab.
                  <iframe title={m.subject} sandbox="allow-popups allow-popups-to-escape-sandbox" srcDoc={`<base target="_blank">${m.body}`} className="h-72 w-full rounded-lg border bg-white" />
                ) : (
                  <p className="text-sm">{m.body}</p>
                )}
              </Panel>
            ))}
          </>
        )}
      </Loaded>
    </div>
  )
}
