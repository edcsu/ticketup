"use client"

import { useState } from "react"
import { api, type Schemas } from "@/lib/api"
import { shortDateTime } from "@/lib/time"
import { DataTable, ExportMenu, Loaded, PageTitle, Pager, Panel, Popup, toQuery } from "@/components/bits"
import { Pick } from "@/components/form"
import { Button } from "@/components/ui/button"
import { Input } from "@/components/ui/input"

type Trail = Schemas["AuditResponse"]
const verbs = { Create: "Created", Update: "Changed", Delete: "Deleted", Export: "Exported" }

export default function AuditPage() {
  const [entity, setEntity] = useState("")
  const [type, setType] = useState("")
  const [page, setPage] = useState(1)
  const trail = api.useQuery(
    "get",
    "/api/v1/admin/audit",
    { params: { query: { Entity: entity || undefined, Type: (type || undefined) as Trail["type"] | undefined, page } } },
    { placeholderData: (old) => old }
  )
  return (
    <>
      <PageTitle title="Audit trail" note="Who changed what, and when.">
        <Input type="search" aria-label="Kind of record" placeholder="Kind, like Order" className="w-44" value={entity} onChange={(e) => { setEntity(e.target.value.trim()); setPage(1) }} />
        <Pick aria-label="Action" value={type} onChange={(v) => { setType(v); setPage(1) }} options={[{ value: "", label: "Any action" }, ...Object.entries(verbs).map(([value, label]) => ({ value, label }))]} />
        <ExportMenu url={`/api/v1/admin/audit/export${toQuery({ Entity: entity, Type: type })}`} />
      </PageTitle>
      <Panel>
        <Loaded query={trail}>
          {(list) => (
            <>
              <DataTable
                rows={list.items}
                rowKey={(t) => t.id}
                empty="Nothing matches."
                columns={[
                  { title: "When", cell: (t) => shortDateTime(t.dateUtc) },
                  { title: "Who", cell: (t) => t.userName ?? "The app" },
                  { title: "Action", cell: (t) => verbs[t.type] },
                  { title: "Record", cell: (t) => t.entity },
                  { title: "Fields", cell: (t) => <span className="block max-w-72 truncate text-muted-foreground">{t.changedColumns.join(", ")}</span> },
                  {
                    title: "",
                    right: true,
                    cell: (t) => (
                      <Popup trigger={<Button variant="ghost" size="sm">See values</Button>} title={`${verbs[t.type]} ${t.entity}`} text={t.entityId ?? undefined}>
                        {() => <Values trail={t} />}
                      </Popup>
                    ),
                  },
                ]}
              />
              <Pager {...list} onPage={setPage} />
            </>
          )}
        </Loaded>
      </Panel>
    </>
  )
}

function Values({ trail }: { trail: Trail }) {
  const before = trail.oldValues as Record<string, unknown>
  const after = trail.newValues as Record<string, unknown>
  const names = [...new Set([...Object.keys(before), ...Object.keys(after)])]
  const show = (value: unknown) => (value === undefined || value === null ? "–" : typeof value === "object" ? JSON.stringify(value) : String(value))
  return (
    <DataTable
      rows={names}
      rowKey={(n) => n}
      empty="No values were saved for this one."
      columns={[
        { title: "Field", cell: (n) => n },
        { title: "Before", cell: (n) => <span className="block max-w-40 break-all whitespace-normal">{show(before[n])}</span> },
        { title: "After", cell: (n) => <span className="block max-w-40 break-all whitespace-normal">{show(after[n])}</span> },
      ]}
    />
  )
}
