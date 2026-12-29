"use client"

import { useState } from "react"
import { api } from "@/lib/api"
import { useOrganizers } from "@/lib/session"
import { date } from "@/lib/time"
import { DataTable, ExportMenu, Loaded, PageTitle, Panel, toQuery } from "@/components/bits"
import { lastDays, RangePicker, SalesPanel, totalColumns } from "@/components/reports"

export default function ReportsPage() {
  const { current } = useOrganizers()
  const [range, setRange] = useState(() => lastDays(30))
  const path = { organizerId: current?.id ?? "" }
  const dates = { from: range.from, to: range.to }
  const base = `/api/v1/organizers/${path.organizerId}/reports`
  const sales = api.useQuery("get", "/api/v1/organizers/{organizerId}/reports/sales", { params: { path, query: range } }, { placeholderData: (old) => old })
  const events = api.useQuery("get", "/api/v1/organizers/{organizerId}/reports/top-events", { params: { path, query: dates } }, { placeholderData: (old) => old })
  return (
    <>
      <PageTitle title="Reports">
        <RangePicker value={range} onChange={setRange} />
        <ExportMenu url={`${base}/sales/export${toQuery(range)}`} />
      </PageTitle>
      <Loaded query={sales}>{(points) => <SalesPanel points={points} range={range} />}</Loaded>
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
