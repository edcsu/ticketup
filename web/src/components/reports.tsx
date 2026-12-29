"use client"

import { useState } from "react"
import { Bar, BarChart, CartesianGrid, XAxis, YAxis } from "recharts"
import type { Schemas } from "@/lib/api"
import { money, toMajor } from "@/lib/money"
import { date, localDay } from "@/lib/time"
import { DataTable, Panel, Stat, type Column } from "@/components/bits"
import { Pick } from "@/components/form"
import { Button } from "@/components/ui/button"
import { ChartContainer, ChartTooltip, ChartTooltipContent } from "@/components/ui/chart"
import { Input } from "@/components/ui/input"

type Totals = Schemas["Totals"]
type Point = Schemas["SalesPoint"]

export type Range = { from: string; to: string; groupBy: "Day" | "Month" }
export const lastDays = (days: number): Range => ({ from: localDay(1 - days), to: localDay(), groupBy: days > 92 ? "Month" : "Day" })

export function RangePicker({ value, onChange }: { value: Range; onChange: (value: Range) => void }) {
  return (
    <div className="flex flex-wrap items-center gap-2">
      <Input type="date" aria-label="From" className="w-36" value={value.from} max={value.to} onChange={(e) => e.target.value && onChange({ ...value, from: e.target.value })} />
      <Input type="date" aria-label="To" className="w-36" value={value.to} min={value.from} onChange={(e) => e.target.value && onChange({ ...value, to: e.target.value })} />
      <Pick
        aria-label="Group by"
        value={value.groupBy}
        onChange={(groupBy) => onChange({ ...value, groupBy: groupBy as Range["groupBy"] })}
        options={[
          { value: "Day", label: "By day" },
          { value: "Month", label: "By month" },
        ]}
      />
    </div>
  )
}

function addUp(list: Totals[]): Totals[] {
  const byCurrency = new Map<string, Totals>()
  for (const t of list) {
    const sum = byCurrency.get(t.currency) ?? { currency: t.currency, sold: 0, refunded: 0, gross: 0, discounts: 0, refunds: 0, fees: 0, net: 0 }
    for (const key of ["sold", "refunded", "gross", "discounts", "refunds", "fees", "net"] as const) sum[key] += t[key]
    byCurrency.set(t.currency, sum)
  }
  return [...byCurrency.values()]
}

/** Totals and a chart for one currency at a time. Currencies are never added together. */
export function SalesPanel({ points, range }: { points: Point[]; range: Range }) {
  const totals = addUp(points.map((p) => p.totals))
  const [picked, setPicked] = useState<string>()
  const total = totals.find((t) => t.currency === picked) ?? totals[0]
  const [asTable, setAsTable] = useState(false)
  if (!total) return <Panel title="Sales"><p className="py-8 text-center text-sm text-muted-foreground">No sales in these dates.</p></Panel>
  const { currency } = total
  const rows = points.filter((p) => p.totals.currency === currency)

  return (
    <div className="grid gap-4">
      {totals.length > 1 && <Pick aria-label="Currency" value={currency} onChange={setPicked} options={totals.map((t) => ({ value: t.currency, label: t.currency }))} />}
      <TotalStats totals={total} />
      <Panel
        title={`Ticket sales after discounts, ${currency}`}
        action={
          <Button variant="ghost" size="sm" onClick={() => setAsTable(!asTable)}>
            {asTable ? "Show chart" : "Show table"}
          </Button>
        }
      >
        {asTable ? (
          <DataTable
            rows={rows}
            rowKey={(p) => p.period}
            empty="No sales."
            columns={[{ title: range.groupBy === "Month" ? "Month" : "Day", cell: (p) => periodName(p.period, range) }, ...totalColumns<Point>((p) => p.totals)]}
          />
        ) : (
          <SalesChart rows={rows} range={range} currency={currency} />
        )}
      </Panel>
    </div>
  )
}

export function TotalStats({ totals: t }: { totals: Totals }) {
  return (
    <div className="grid grid-cols-2 gap-3 lg:grid-cols-4">
      <Stat label="Tickets sold" value={t.sold.toLocaleString("en")} note={t.refunded ? `${t.refunded} refunded` : undefined} />
      <Stat label="Sales after discounts" value={money(t.gross - t.discounts, t.currency)} note={t.discounts ? `${money(t.discounts, t.currency)} in discounts` : undefined} />
      <Stat label="Refunds" value={money(t.refunds, t.currency)} />
      <Stat label="Left after fees" value={money(t.net, t.currency)} note={`${money(t.fees, t.currency)} in fees`} />
    </div>
  )
}

const periodName = (day: string, range: Range) => (range.groupBy === "Month" ? date(day).slice(-8) : date(day).slice(0, -5))

function SalesChart({ rows, range, currency }: { rows: Point[]; range: Range; currency: string }) {
  // Days without sales get an empty slot, so gaps in time look like gaps.
  const sold = new Map(rows.map((p) => [p.period, p.totals]))
  const data: { name: string; sales: number }[] = []
  const day = new Date(range.from)
  if (range.groupBy === "Month") day.setUTCDate(1)
  while (day.toISOString().slice(0, 10) <= range.to && data.length < 400) {
    const key = day.toISOString().slice(0, 10)
    const t = sold.get(key)
    data.push({ name: periodName(key, range), sales: t ? toMajor(t.gross - t.discounts, currency) : 0 })
    if (range.groupBy === "Month") day.setUTCMonth(day.getUTCMonth() + 1)
    else day.setUTCDate(day.getUTCDate() + 1)
  }
  return (
    <ChartContainer config={{ sales: { label: "Sales", color: "var(--chart-1)" } }} className="aspect-auto h-64 w-full">
      <BarChart data={data} margin={{ left: 0, right: 0, top: 8 }} accessibilityLayer>
        <CartesianGrid vertical={false} />
        <XAxis dataKey="name" tickLine={false} axisLine={false} minTickGap={28} />
        <YAxis tickLine={false} axisLine={false} width={48} tickFormatter={(v: number) => Intl.NumberFormat("en", { notation: "compact" }).format(v)} />
        <ChartTooltip content={<ChartTooltipContent hideIndicator formatter={(value) => <span className="tabular-nums">{`${currency} ${Number(value).toLocaleString("en")}`}</span>} />} />
        <Bar dataKey="sales" fill="var(--color-sales)" radius={[4, 4, 0, 0]} maxBarSize={24} isAnimationActive={false} />
      </BarChart>
    </ChartContainer>
  )
}

export function totalColumns<T>(of: (row: T) => Totals): Column<T>[] {
  const amount = (key: "gross" | "discounts" | "refunds" | "fees" | "net") => (row: T) => money(of(row)[key], of(row).currency)
  return [
    { title: "Sold", cell: (r) => of(r).sold, right: true },
    { title: "Gross", cell: amount("gross"), right: true },
    { title: "Discounts", cell: amount("discounts"), right: true },
    { title: "Refunds", cell: amount("refunds"), right: true },
    { title: "Fees", cell: amount("fees"), right: true },
    { title: "Net", cell: amount("net"), right: true },
  ]
}
