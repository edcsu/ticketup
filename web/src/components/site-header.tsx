"use client"

import Link from "next/link"
import { usePathname } from "next/navigation"
import { MenuIcon, TicketIcon } from "lucide-react"
import { client } from "@/lib/api"
import { goFresh, useMe, useOrganizers } from "@/lib/session"
import { cn } from "@/lib/utils"
import { ButtonLink, showError } from "@/components/bits"
import { ThemeToggle } from "@/components/theme-toggle"
import { Button } from "@/components/ui/button"
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuSeparator, DropdownMenuTrigger } from "@/components/ui/dropdown-menu"

export function Logo() {
  return (
    <Link href="/" className="flex items-center gap-2 font-semibold tracking-tight">
      <span className="flex size-7 items-center justify-center rounded-lg bg-primary text-primary-foreground">
        <TicketIcon className="size-4 -rotate-45" />
      </span>
      TicketUp
    </Link>
  )
}

export async function signOut() {
  try {
    await client.POST("/api/v1/auth/logout")
    goFresh("/")
  } catch (error) {
    showError(error)
  }
}

const links = [
  { href: "/", label: "Events" },
  { href: "/tickets", label: "My tickets" },
  { href: "/orders", label: "Orders" },
]

export function SiteHeader() {
  const { me, isPending } = useMe()
  const { all } = useOrganizers()
  const path = usePathname()
  const isGateOnly = all.length > 0 && all.every((o) => o.role === "GateStaff")

  return (
    <header className="sticky top-0 z-20 border-b bg-background/90 backdrop-blur">
      <div className="mx-auto flex h-14 max-w-6xl items-center gap-6 px-4">
        <Logo />
        <nav className="hidden gap-5 text-sm sm:flex">
          {links.map((l) => (
            <Link key={l.href} href={l.href} className={cn("text-muted-foreground hover:text-foreground", path === l.href && "font-medium text-foreground")}>
              {l.label}
            </Link>
          ))}
        </nav>
        <div className="ml-auto flex items-center gap-2">
          <ThemeToggle />
          {!isPending && !me && (
            <>
              <ButtonLink href="/sign-in" variant="ghost">
                Sign in
              </ButtonLink>
              <ButtonLink href="/register">Sign up</ButtonLink>
            </>
          )}
          {me && (
            <DropdownMenu>
              <DropdownMenuTrigger render={<Button variant="outline" aria-label="Your menu" />}>
                <MenuIcon />
                <span className="hidden max-w-32 truncate sm:inline">{me.fullName}</span>
              </DropdownMenuTrigger>
              <DropdownMenuContent align="end" className="w-52">
                <div className="sm:hidden">
                  {links.map((l) => (
                    <DropdownMenuItem key={l.href} render={<Link href={l.href} />}>
                      {l.label}
                    </DropdownMenuItem>
                  ))}
                  <DropdownMenuSeparator />
                </div>
                <DropdownMenuItem render={<Link href={isGateOnly ? "/gate" : "/organizer"} />}>
                  {isGateOnly ? "Check-in" : all.length ? "Organizer area" : "Organize an event"}
                </DropdownMenuItem>
                {me.isAdmin && <DropdownMenuItem render={<Link href="/admin/money" />}>Admin area</DropdownMenuItem>}
                <DropdownMenuItem render={<Link href="/settings" />}>Settings</DropdownMenuItem>
                <DropdownMenuSeparator />
                <DropdownMenuItem onClick={signOut}>Sign out</DropdownMenuItem>
              </DropdownMenuContent>
            </DropdownMenu>
          )}
        </div>
      </div>
    </header>
  )
}
