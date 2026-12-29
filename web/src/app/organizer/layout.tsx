"use client"

import { useEffect } from "react"
import { useRouter } from "next/navigation"
import { BanknoteIcon, CalendarDaysIcon, ChartColumnIcon, LayoutDashboardIcon, ScanLineIcon, UsersIcon } from "lucide-react"
import { z } from "zod"
import { api } from "@/lib/api"
import { chooseOrganizer, useMe, useOrganizers } from "@/lib/session"
import { PageTitle, SignedIn } from "@/components/bits"
import { AreaShell } from "@/components/area-shell"
import { Form, Pick, TextField, useZodForm } from "@/components/form"
import { SiteHeader } from "@/components/site-header"

export default function OrganizerLayout({ children }: { children: React.ReactNode }) {
  return (
    <SignedIn>
      <Organizer>{children}</Organizer>
    </SignedIn>
  )
}

function Organizer({ children }: { children: React.ReactNode }) {
  const { all, current, isPending, can } = useOrganizers()
  const router = useRouter()
  const isGate = current?.role === "GateStaff"
  useEffect(() => {
    if (isGate) router.replace("/gate")
  }, [isGate, router])

  if (isPending || isGate) return null
  if (!current) return <Start />
  const groups = [
    {
      label: "Events",
      items: [
        { title: "Dashboard", url: "/organizer", icon: LayoutDashboardIcon },
        { title: "Events", url: "/organizer/events", icon: CalendarDaysIcon },
        ...(can("CheckIn") ? [{ title: "Check-in", url: "/gate", icon: ScanLineIcon }] : []),
      ],
    },
    {
      label: "Business",
      items: [
        ...(can("ViewReports") ? [{ title: "Reports", url: "/organizer/reports", icon: ChartColumnIcon }] : []),
        ...(can("ViewMoney") ? [{ title: "Balance and payouts", url: "/organizer/money", icon: BanknoteIcon }] : []),
        ...(can("ManageTeam") ? [{ title: "Team", url: "/organizer/team", icon: UsersIcon }] : []),
      ],
    },
  ].filter((g) => g.items.length > 0)

  return (
    <AreaShell
      groups={groups}
      home="/organizer"
      picker={
        all.length > 1 ? (
          <Pick
            aria-label="Organizer"
            className="w-full"
            value={current.id}
            onChange={(id) => {
              chooseOrganizer(id)
              router.push("/organizer")
            }}
            options={all.map((o) => ({ value: o.id, label: o.name }))}
          />
        ) : (
          <p className="truncate px-2 text-sm text-muted-foreground">{current.name}</p>
        )
      }
    >
      {children}
    </AreaShell>
  )
}

const schema = z.object({ name: z.string().trim().min(1, "Give it a name."), contactEmail: z.email("Type an email address.") })

function Start() {
  const { me } = useMe()
  const create = api.useMutation("post", "/api/v1/organizers")
  const form = useZodForm(schema, { name: "", contactEmail: me?.email ?? "" })
  return (
    <>
      <SiteHeader />
      <main className="mx-auto grid w-full max-w-md gap-6 px-4 py-12">
        <PageTitle title="Organize an event" note="Set up your team first. You can invite people later." />
        <Form form={form} submit="Create" onSubmit={async (body) => chooseOrganizer(await create.mutateAsync({ body }))}>
          <TextField name="name" label="Organizer name" hint="Buyers see this on your events." />
          <TextField name="contactEmail" label="Contact email" type="email" hint="Buyers can write to this address." />
        </Form>
      </main>
    </>
  )
}
