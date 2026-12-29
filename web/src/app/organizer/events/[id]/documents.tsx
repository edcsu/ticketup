"use client"

import { useRef, useState } from "react"
import { UploadIcon } from "lucide-react"
import { toast } from "sonner"
import { useQueryClient } from "@tanstack/react-query"
import { api, download, upload, type Schemas } from "@/lib/api"
import { useFeature } from "@/lib/session"
import { shortDateTime } from "@/lib/time"
import { ActionButton, Confirm, DataTable, Loaded, Panel, showError } from "@/components/bits"
import { Pick } from "@/components/form"
import { Cover } from "@/components/cover"
import { Button } from "@/components/ui/button"
import type { EventInfo } from "./page"

type Visibility = Schemas["Visibility"]
const audiences = [
  { value: "OrganizerOnly", label: "Your team only" },
  { value: "TicketHolders", label: "Ticket holders" },
]

const size = (bytes: number) => (bytes < 1_000_000 ? `${Math.ceil(bytes / 1000)} KB` : `${(bytes / 1_000_000).toFixed(1)} MB`)

export function Documents({ event }: { event: EventInfo }) {
  const files = api.useQuery("get", "/api/v1/events/{eventId}/documents", { params: { path: { eventId: event.id } } })
  const share = api.useMutation("put", "/api/v1/documents/{documentId}/visibility")
  const remove = api.useMutation("delete", "/api/v1/documents/{documentId}")
  const canUpload = useFeature("Documents.Upload")
  const [audience, setAudience] = useState("TicketHolders")

  return (
    <>
      <Panel title="Files">
        {canUpload ? (
          <div className="flex flex-wrap items-center gap-2">
            <Pick aria-label="Who can see it" value={audience} onChange={setAudience} options={audiences} />
            <UploadButton
              label="Upload a file"
              accept=".pdf,.png,.jpg,.jpeg,.webp,.docx,.xlsx,.pptx,.txt,.csv"
              onPick={(file) => {
                const form = new FormData()
                form.set("file", file)
                form.set("visibility", audience)
                return upload("POST", `/api/v1/events/${event.id}/documents`, form)
              }}
            />
            <span className="text-xs text-muted-foreground">PDF, images, Office files or text, up to 10 MB.</span>
          </div>
        ) : (
          <p className="text-sm text-muted-foreground">Uploads are paused right now. You can still download files.</p>
        )}
        <Loaded query={files}>
          {(list) => (
            <DataTable
              rows={list}
              rowKey={(d) => d.id}
              empty="No files yet. Maps, programmes and parking passes go here."
              columns={[
                { title: "Name", cell: (d) => <ActionButton variant="link" className="px-0" onAction={() => download(`/api/v1/documents/${d.id}/download`)}>{d.name}</ActionButton> },
                { title: "Size", cell: (d) => size(d.size), right: true },
                { title: "Added", cell: (d) => shortDateTime(d.uploadedAtUtc) },
                {
                  title: "Who can see it",
                  cell: (d) => (
                    <Pick
                      aria-label={`Who can see ${d.name}`}
                      size="sm"
                      value={d.visibility}
                      onChange={(v) => share.mutateAsync({ params: { path: { documentId: d.id } }, body: { visibility: v as Visibility } }).catch(showError)}
                      options={audiences}
                    />
                  ),
                },
                {
                  title: "",
                  right: true,
                  cell: (d) => (
                    <Confirm
                      trigger={<Button variant="ghost" size="sm" aria-label={`Delete ${d.name}`}>Delete</Button>}
                      title={`Delete ${d.name}?`}
                      text="The file is removed for good."
                      yes="Delete"
                      onYes={() => remove.mutateAsync({ params: { path: { documentId: d.id } } })}
                    />
                  ),
                },
              ]}
            />
          )}
        </Loaded>
      </Panel>
      <Panel title="Cover picture">
        <div className="aspect-[2/1] max-w-sm overflow-hidden rounded-lg border">
          <Cover coverId={event.coverId} startsAt={event.startsAtUtc} />
        </div>
        {canUpload && (
          <UploadButton
            label="Change picture"
            accept=".png,.jpg,.jpeg,.webp"
            onPick={(file) => {
              const form = new FormData()
              form.set("file", file)
              return upload("PUT", `/api/v1/events/${event.id}/cover`, form)
            }}
          />
        )}
      </Panel>
    </>
  )
}

function UploadButton({ label, accept, onPick }: { label: string; accept: string; onPick: (file: File) => Promise<void> }) {
  const input = useRef<HTMLInputElement>(null)
  const queries = useQueryClient()
  const [busy, setBusy] = useState(false)
  return (
    <>
      <input
        ref={input}
        type="file"
        hidden
        accept={accept}
        aria-label={label}
        onChange={async (e) => {
          const file = e.target.files?.[0]
          e.target.value = ""
          if (!file) return
          setBusy(true)
          try {
            await onPick(file)
            toast.success(`${file.name} is uploaded.`)
            await queries.invalidateQueries()
          } catch (error) {
            showError(error)
          } finally {
            setBusy(false)
          }
        }}
      />
      <Button variant="outline" disabled={busy} className="justify-self-start" onClick={() => input.current?.click()}>
        <UploadIcon /> {busy ? "Uploading…" : label}
      </Button>
    </>
  )
}
