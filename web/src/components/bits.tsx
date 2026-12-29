"use client"

import { useEffect, useState } from "react"
import Link from "next/link"
import { usePathname, useRouter } from "next/navigation"
import { ChevronLeftIcon, ChevronRightIcon, DownloadIcon, Loader2Icon } from "lucide-react"
import { toast } from "sonner"
import { ApiError, download } from "@/lib/api"
import { useFeature, useMe } from "@/lib/session"
import { cn } from "@/lib/utils"
import { Badge } from "@/components/ui/badge"
import { Button, buttonVariants } from "@/components/ui/button"
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card"
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle, DialogTrigger } from "@/components/ui/dialog"
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from "@/components/ui/dropdown-menu"
import { Skeleton } from "@/components/ui/skeleton"
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table"

export function showError(error: unknown) {
  toast.error(error instanceof ApiError ? error.message : "We couldn't reach TicketUp. Please try again.")
}

export function PageTitle({ title, note, children }: { title: string; note?: React.ReactNode; children?: React.ReactNode }) {
  return (
    <div className="flex flex-wrap items-end justify-between gap-3">
      <div className="min-w-0">
        <h1 className="text-2xl font-semibold tracking-tight text-balance">{title}</h1>
        {note && <p className="mt-1 text-sm text-muted-foreground">{note}</p>}
      </div>
      {children && <div className="flex flex-wrap items-center gap-2">{children}</div>}
    </div>
  )
}

export function Panel({ title, action, children, className }: { title?: string; action?: React.ReactNode; children: React.ReactNode; className?: string }) {
  return (
    <Card className={className}>
      {title && (
        <CardHeader className="flex items-center justify-between gap-2">
          <CardTitle>{title}</CardTitle>
          {action}
        </CardHeader>
      )}
      <CardContent className="grid gap-4">{children}</CardContent>
    </Card>
  )
}

export function Empty({ title, text, children }: { title: string; text?: string; children?: React.ReactNode }) {
  return (
    <div className="grid justify-items-center gap-2 rounded-xl border border-dashed px-6 py-12 text-center">
      <p className="font-medium">{title}</p>
      {text && <p className="max-w-sm text-sm text-muted-foreground">{text}</p>}
      {children && <div className="mt-2 flex gap-2">{children}</div>}
    </div>
  )
}

export function ButtonLink({ variant, size, className, ...props }: React.ComponentProps<typeof Link> & { variant?: "default" | "outline" | "ghost" | "secondary"; size?: "default" | "sm" | "lg" }) {
  return <Link className={cn(buttonVariants({ variant, size }), className)} {...props} />
}

export function Stat({ label, value, note }: { label: string; value: React.ReactNode; note?: string }) {
  return (
    <Card size="sm">
      <CardContent>
        <p className="text-xs text-muted-foreground">{label}</p>
        <p className="mt-1 text-xl font-semibold tracking-tight tabular-nums">{value}</p>
        {note && <p className="mt-0.5 text-xs text-muted-foreground">{note}</p>}
      </CardContent>
    </Card>
  )
}

/** Shows a loading shape, an error, or the content. */
export function Loaded<T>({ query, children }: { query: { data: T | undefined; error: unknown; isPending: boolean }; children: (data: NonNullable<T>) => React.ReactNode }) {
  if (query.isPending)
    return (
      <div className="grid gap-3" aria-busy="true" aria-label="Loading">
        <Skeleton className="h-8 w-1/3" />
        <Skeleton className="h-32" />
      </div>
    )
  if (query.data === undefined || query.data === null) {
    const gone = query.error instanceof ApiError && query.error.status === 404
    return (
      <Empty
        title={gone ? "We can't find that" : "This didn't load"}
        text={gone ? "It may have been removed, or you may not have access." : query.error instanceof ApiError ? query.error.message : "Check your connection and refresh the page."}
      />
    )
  }
  return <>{children(query.data)}</>
}

export type Column<T> = { title: string; cell: (row: T) => React.ReactNode; right?: boolean }

export function DataTable<T>({ rows, columns, empty, rowKey }: { rows: T[]; columns: Column<T>[]; empty: string; rowKey: (row: T) => string }) {
  if (rows.length === 0) return <p className="py-8 text-center text-sm text-muted-foreground">{empty}</p>
  return (
    <Table>
      <TableHeader>
        <TableRow>
          {columns.map((c) => (
            <TableHead key={c.title} className={cn(c.right && "text-right")}>
              {c.title}
            </TableHead>
          ))}
        </TableRow>
      </TableHeader>
      <TableBody>
        {rows.map((row) => (
          <TableRow key={rowKey(row)}>
            {columns.map((c) => (
              <TableCell key={c.title} className={cn(c.right && "text-right tabular-nums")}>
                {c.cell(row)}
              </TableCell>
            ))}
          </TableRow>
        ))}
      </TableBody>
    </Table>
  )
}

export function Pager({ page, pageSize, total, onPage }: { page: number; pageSize: number; total: number; onPage: (page: number) => void }) {
  const last = Math.max(1, Math.ceil(total / pageSize))
  if (last === 1) return null
  return (
    <nav aria-label="Pages" className="flex items-center justify-end gap-2 text-sm text-muted-foreground">
      Page {page} of {last}
      <Button variant="outline" size="icon-sm" aria-label="Previous page" disabled={page <= 1} onClick={() => onPage(page - 1)}>
        <ChevronLeftIcon />
      </Button>
      <Button variant="outline" size="icon-sm" aria-label="Next page" disabled={page >= last} onClick={() => onPage(page + 1)}>
        <ChevronRightIcon />
      </Button>
    </nav>
  )
}

/** A button that waits for its work and shows what went wrong. */
export function ActionButton({ onAction, children, disabled, ...props }: { onAction: () => Promise<unknown> } & Omit<React.ComponentProps<typeof Button>, "onClick">) {
  const [busy, setBusy] = useState(false)
  return (
    <Button
      {...props}
      disabled={disabled || busy}
      onClick={async () => {
        setBusy(true)
        try {
          await onAction()
        } catch (error) {
          showError(error)
        } finally {
          setBusy(false)
        }
      }}
    >
      {busy && <Loader2Icon className="animate-spin" />}
      {children}
    </Button>
  )
}

/** A dialog you open with a button. Call `close` when you're done. */
export function Popup({ trigger, title, text, children }: { trigger: React.ReactElement; title: string; text?: string; children: (close: () => void) => React.ReactNode }) {
  const [open, setOpen] = useState(false)
  return (
    <Dialog open={open} onOpenChange={setOpen}>
      <DialogTrigger render={trigger} />
      <DialogContent className="max-h-[90svh] overflow-y-auto">
        <DialogHeader>
          <DialogTitle>{title}</DialogTitle>
          {text && <DialogDescription>{text}</DialogDescription>}
        </DialogHeader>
        {open && children(() => setOpen(false))}
      </DialogContent>
    </Dialog>
  )
}

/** Asks "are you sure?" first. */
export function Confirm({ trigger, title, text, yes, onYes }: { trigger: React.ReactElement; title: string; text: string; yes: string; onYes: () => Promise<unknown> }) {
  return (
    <Popup trigger={trigger} title={title} text={text}>
      {(close) => (
        <div className="flex justify-end gap-2">
          <Button variant="outline" onClick={close}>
            Go back
          </Button>
          <ActionButton variant="destructive" onAction={() => onYes().then(close)}>
            {yes}
          </ActionButton>
        </div>
      )}
    </Popup>
  )
}

const formats = [
  { id: "pdf", label: "PDF", feature: "Exports.Pdf" },
  { id: "xlsx", label: "Excel", feature: "Exports.Excel" },
  { id: "csv", label: "CSV", feature: "Exports.Csv" },
]

/** Downloads the same list you see, with the same filters. */
export function ExportMenu({ url }: { url: string }) {
  const [busy, setBusy] = useState(false)
  const on = [useFeature("Exports.Pdf"), useFeature("Exports.Excel"), useFeature("Exports.Csv")]
  const available = formats.filter((_, i) => on[i])
  if (available.length === 0) return null

  const save = async (format: string) => {
    setBusy(true)
    try {
      await download(`${url}${url.includes("?") ? "&" : "?"}format=${format}`)
    } catch (error) {
      showError(error)
    } finally {
      setBusy(false)
    }
  }
  return (
    <DropdownMenu>
      <DropdownMenuTrigger render={<Button variant="outline" disabled={busy} />}>
        {busy ? <Loader2Icon className="animate-spin" /> : <DownloadIcon />}
        Export
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end">
        {available.map((f) => (
          <DropdownMenuItem key={f.id} onClick={() => save(f.id)}>
            {f.label}
          </DropdownMenuItem>
        ))}
      </DropdownMenuContent>
    </DropdownMenu>
  )
}

/** Turns filters into the end of a web address, leaving out the empty ones. */
export function toQuery(values: Record<string, string | undefined>) {
  const used = Object.entries(values).filter((pair): pair is [string, string] => !!pair[1])
  return used.length ? `?${new URLSearchParams(used)}` : ""
}

const words: Record<string, string> = {
  PartlyRefunded: "Partly refunded",
  NeedsAttention: "Needs attention",
  NeedsReview: "Needs review",
  AlreadyUsed: "Already used",
  WrongEvent: "Wrong event",
  NotFound: "Not found",
  GuestList: "Guest list",
  BoxOffice: "Box office",
  GateStaff: "Gate staff",
  FeeReturned: "Fee returned",
  MobileMoney: "Mobile money",
  Held: "On hold",
}
export const word = (value: string) => words[value] ?? value

const good = ["Published", "Completed", "Valid", "Done", "Succeeded", "Sent", "On"]
const bad = ["Cancelled", "NeedsAttention", "NeedsReview", "Failed", "WrongEvent", "NotFound", "Expired"]

/** The words carry the meaning. The dot is only a helper. */
export function Status({ value }: { value: string }) {
  return (
    <Badge variant="outline" className="gap-1.5">
      <span aria-hidden className={cn("size-1.5 rounded-full", good.includes(value) ? "bg-emerald-600" : bad.includes(value) ? "bg-red-600" : "bg-amber-500")} />
      {word(value)}
    </Badge>
  )
}

/** Sends people to sign in, then back here. */
export function SignedIn({ children }: { children: React.ReactNode }) {
  const { me, isPending } = useMe()
  const router = useRouter()
  const path = usePathname()
  const away = !isPending && !me
  useEffect(() => {
    if (away) router.replace(`/sign-in?next=${encodeURIComponent(path + window.location.search)}`)
  }, [away, path, router])
  return me ? <>{children}</> : <Skeleton className="m-6 h-40" aria-label="Loading" />
}

/** Seconds left until a moment, counting down on screen. */
export function useSecondsLeft(until?: string | null) {
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => {
    const timer = setInterval(() => setNow(Date.now()), 1000)
    return () => clearInterval(timer)
  }, [])
  return until ? Math.max(0, Math.floor((new Date(until).getTime() - now) / 1000)) : 0
}

export const clock = (seconds: number) => `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, "0")}`
