"use client"

import { useState } from "react"
import { api } from "@/lib/api"
import { date } from "@/lib/time"
import { DataTable, ExportMenu, Loaded, PageTitle, Panel, toQuery } from "@/components/bits"
import { lastDays, RangePicker, SalesPanel, totalColumns } from "@/components/reports"

export default function AdminReportsPage() {
  const [range, setRange] = useState(() => lastDays(30))
  const dates = { from: range.from, to: range.to }
  const query = { params: { query: dates } }
  const base = "/api/v1/admin/reports"
  const sales = api.useQuery("get", "/api/v1/admin/reports/sales", { params: { query: range } }, { placeholderData: (old) => old })
  const events = api.useQuery("get", "/api/v1/admin/reports/top-events", query, { placeholderData: (old) => old })
  const organizers = api.useQuery("get", "/api/v1/admin/reports/organizers", query, { placeholderData: (old) => old })
  return (
    <>
      <PageTitle title="Reports">
        <RangePicker value={range} onChange={setRange} />
        <ExportMenu url={`${base}/sales/export${toQuery(range)}`} />
      </PageTitle>
      <Loaded query={sales}>{(points) => <SalesPanel points={points} range={range} />}</Loaded>
      <Panel title="Organizers" action={<ExportMenu url={`${base}/organizers/export${toQuery(dates)}`} />}>
        <Loaded query={organizers}>
          {(list) => (
            <DataTable rows={list} rowKey={(o) => o.organizerId + o.totals.currency} empty="No sales in these dates." columns={[{ title: "Organizer", cell: (o) => o.organizerName }, ...totalColumns<(typeof list)[number]>((o) => o.totals)]} />
          )}
        </Loaded>
      </Panel>
      <Panel title="Top events" action={<ExportMenu url={`${base}/top-events/export${toQuery(dates)}`} />}>
        <Loaded query={events}>
          {(list) => (
            <DataTable
              rows={list}
              rowKey={(e) => e.eventId + e.totals.currency}
              empty="No sales in these dates."
              columns={[{ title: "Event", cell: (e) => e.eventName }, { title: "Date", cell: (e) => date(e.startsAtUtc) }, ...totalColumns<(typeof list)[number]>((e) => e.totals)]}
            />
          )}
        </Loaded>
      </Panel>
    </>
  )
}
