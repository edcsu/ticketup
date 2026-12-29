"use client"

import Link from "next/link"
import { usePathname } from "next/navigation"
import type { LucideIcon } from "lucide-react"
import { TicketIcon } from "lucide-react"
import {
  Sidebar,
  SidebarContent,
  SidebarGroup,
  SidebarGroupLabel,
  SidebarHeader,
  SidebarMenu,
  SidebarMenuButton,
  SidebarMenuItem,
  useSidebar,
} from "@/components/ui/sidebar"

export type NavItem = { title: string; url: string; icon: LucideIcon }
export type NavGroup = { label: string; items: NavItem[] }

/** The area pages share one start, so the first page only lights up on an exact match. */
const isOpen = (path: string, url: string, home: string) => path === url || (url !== home && path.startsWith(`${url}/`))

export function AppSidebar({ groups, home, children }: { groups: NavGroup[]; home: string; children?: React.ReactNode }) {
  const path = usePathname()
  const { setOpenMobile } = useSidebar()
  return (
    <Sidebar variant="inset">
      <SidebarHeader>
        <SidebarMenu>
          <SidebarMenuItem>
            <SidebarMenuButton size="lg" render={<Link href="/" />}>
              <div className="flex aspect-square size-8 items-center justify-center rounded-lg bg-sidebar-primary text-sidebar-primary-foreground">
                <TicketIcon className="size-4 -rotate-45" />
              </div>
              <span className="font-semibold">TicketUp</span>
            </SidebarMenuButton>
          </SidebarMenuItem>
        </SidebarMenu>
        {children}
      </SidebarHeader>
      <SidebarContent>
        {groups.map((g) => (
          <SidebarGroup key={g.label}>
            <SidebarGroupLabel>{g.label}</SidebarGroupLabel>
            <SidebarMenu>
              {g.items.map((i) => (
                <SidebarMenuItem key={i.url}>
                  <SidebarMenuButton isActive={isOpen(path, i.url, home)} render={<Link href={i.url} onClick={() => setOpenMobile(false)} />}>
                    <i.icon />
                    {i.title}
                  </SidebarMenuButton>
                </SidebarMenuItem>
              ))}
            </SidebarMenu>
          </SidebarGroup>
        ))}
      </SidebarContent>
    </Sidebar>
  )
}
