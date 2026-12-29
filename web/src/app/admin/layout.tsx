"use client"

import { BanknoteIcon, BuildingIcon, ChartColumnIcon, HistoryIcon, ToggleRightIcon, Undo2Icon } from "lucide-react"
import { useMe } from "@/lib/session"
import { AreaShell } from "@/components/area-shell"
import { Empty, SignedIn } from "@/components/bits"

const groups = [
  {
    label: "Money",
    items: [
      { title: "Payouts", url: "/admin/money", icon: BanknoteIcon },
      { title: "Refunds and payments", url: "/admin/refunds", icon: Undo2Icon },
      { title: "Reports", url: "/admin/reports", icon: ChartColumnIcon },
    ],
  },
  {
    label: "Site",
    items: [
      { title: "Organizers and people", url: "/admin/organizers", icon: BuildingIcon },
      { title: "Features", url: "/admin/features", icon: ToggleRightIcon },
      { title: "Audit trail", url: "/admin/audit", icon: HistoryIcon },
    ],
  },
]

export default function AdminLayout({ children }: { children: React.ReactNode }) {
  const { me } = useMe()
  return (
    <SignedIn>
      {me?.isAdmin ? (
        <AreaShell groups={groups} home="/admin/money">
          {children}
        </AreaShell>
      ) : (
        <main className="m-auto p-6">
          <Empty title="This area is for site admins" />
        </main>
      )}
    </SignedIn>
  )
}
