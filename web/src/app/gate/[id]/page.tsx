"use client"

import { useRef, useState } from "react"
import { useParams } from "next/navigation"
import { BanIcon, CheckIcon, HistoryIcon, SearchXIcon } from "lucide-react"
import { api, type Schemas } from "@/lib/api"
import { useLive } from "@/lib/live"
import { shortDateTime, time } from "@/lib/time"
import { cn } from "@/lib/utils"
import { ActionButton, Loaded, PageTitle, showError, word } from "@/components/bits"
import { Scanner } from "@/components/scanner"
import { Input } from "@/components/ui/input"

type Scan = Schemas["ScanResponse"]

export default function GateEventPage() {
  const { id } = useParams<{ id: string }>()
  useLive(id)
  const params = { path: { eventId: id } }
  const summary = api.useQuery("get", "/api/v1/events/{eventId}/check-in", { params }, { refetchInterval: 10_000 })
  const check = api.useMutation("post", "/api/v1/events/{eventId}/check-in")
  const undo = api.useMutation("post", "/api/v1/events/{eventId}/check-in/{ticketId}/undo")
  const [gate, setGate] = useState("Main gate")
  const [code, setCode] = useState("")
  const [result, setResult] = useState<Scan>()
  const busy = useRef(false)

  const scan = async (text: string) => {
    if (busy.current || !text.trim()) return
    busy.current = true
    try {
      const answer = await check.mutateAsync({ params, body: { code: text.replace(/[\s-]/g, ""), gate: gate.trim() || "Main gate" } })
      setResult(answer)
      setCode("")
      // A short buzz for yes and a long one for no, so staff don't have to look.
      navigator.vibrate?.(answer.result === "Valid" ? 80 : [250, 80, 250])
    } catch (error) {
      showError(error)
    } finally {
      busy.current = false
    }
  }

  return (
    <Loaded query={summary}>
      {(s) => (
        <div className="grid gap-5">
          <PageTitle title={s.eventName} note={shortDateTime(s.startsAtUtc)} />
          <p className="text-4xl font-semibold tracking-tight tabular-nums" aria-label="Checked in">
            {s.checkedIn} <span className="text-xl font-normal text-muted-foreground">of {s.sold} in</span>
          </p>
          <div aria-live="assertive">{result && <Result scan={result} />}</div>
          <Scanner onCode={scan} />
          <form
            className="flex gap-2"
            onSubmit={(e) => {
              e.preventDefault()
              void scan(code)
            }}
          >
            <Input aria-label="Ticket code" placeholder="Or type the code" className="h-10 font-mono" autoComplete="off" value={code} onChange={(e) => setCode(e.target.value)} />
            <button className="h-10 rounded-lg bg-primary px-4 text-sm font-medium text-primary-foreground">Check</button>
          </form>
          <label className="flex items-center gap-3 text-sm">
            <span className="whitespace-nowrap">Your gate</span>
            <Input value={gate} onChange={(e) => setGate(e.target.value)} maxLength={50} />
          </label>
          {s.gates.length > 1 && (
            <ul className="flex flex-wrap gap-x-6 gap-y-1 text-sm tabular-nums">
              {s.gates.map((g) => (
                <li key={g.gate}>
                  {g.gate}: {g.count}
                </li>
              ))}
            </ul>
          )}
          <section>
            <h2 className="mb-2 font-medium">Last scans</h2>
            {s.recent.length === 0 && <p className="text-sm text-muted-foreground">Nobody yet.</p>}
            <ul className="divide-y text-sm">
              {s.recent.map((r) => (
                <li key={r.id} className="flex items-center justify-between gap-2 py-2">
                  <span>
                    {r.holderName ?? "Unknown code"}
                    <span className="block text-xs text-muted-foreground">
                      {word(r.result)}, {r.gate}, {time(r.atUtc)}
                    </span>
                  </span>
                  {s.canUndo && r.result === "Valid" && r.ticketId && (
                    <ActionButton variant="ghost" size="sm" onAction={() => undo.mutateAsync({ params: { path: { eventId: id, ticketId: r.ticketId! } } })}>
                      Undo
                    </ActionButton>
                  )}
                </li>
              ))}
            </ul>
          </section>
        </div>
      )}
    </Loaded>
  )
}

const looks: Record<string, { title: string; icon: typeof CheckIcon; color: string }> = {
  Valid: { title: "Let them in", icon: CheckIcon, color: "bg-emerald-700 text-white" },
  AlreadyUsed: { title: "Already used", icon: HistoryIcon, color: "bg-amber-400 text-black" },
  Refunded: { title: "Refunded ticket", icon: BanIcon, color: "bg-red-700 text-white" },
  WrongEvent: { title: "Not for this event", icon: BanIcon, color: "bg-red-700 text-white" },
  NotFound: { title: "Not a real ticket", icon: SearchXIcon, color: "bg-red-700 text-white" },
}

function Result({ scan }: { scan: Scan }) {
  const look = looks[scan.result] ?? looks.NotFound
  return (
    <div className={cn("flex items-center gap-4 rounded-xl p-4", look.color)}>
      <look.icon className="size-10 shrink-0" aria-hidden />
      <div>
        <p className="text-xl font-semibold">{look.title}</p>
        {scan.holderName && (
          <p>
            {scan.holderName}, {scan.typeName}
          </p>
        )}
        {scan.result === "AlreadyUsed" && scan.firstUsedAtUtc && (
          <p>
            Came in at {time(scan.firstUsedAtUtc)}, {scan.firstGate}
          </p>
        )}
      </div>
    </div>
  )
}
