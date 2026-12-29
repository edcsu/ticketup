"use client"

import { useEffect, useState } from "react"
import { useRouter } from "next/navigation"
import { SearchIcon } from "lucide-react"
import { AppSidebar, type NavGroup } from "@/components/app-sidebar"
import { ButtonLink } from "@/components/bits"
import { ThemeToggle } from "@/components/theme-toggle"
import { Button } from "@/components/ui/button"
import { CommandDialog, CommandEmpty, CommandGroup, CommandInput, CommandItem, CommandList, Command } from "@/components/ui/command"
import { SidebarInset, SidebarProvider, SidebarTrigger } from "@/components/ui/sidebar"

/** The frame around the organizer and admin areas: sidebar, top bar and quick search. */
export function AreaShell({ groups, home, picker, children }: { groups: NavGroup[]; home: string; picker?: React.ReactNode; children: React.ReactNode }) {
  return (
    <SidebarProvider>
      <AppSidebar groups={groups} home={home}>
        {picker}
      </AppSidebar>
      <SidebarInset className="min-w-0">
        <header className="flex h-14 shrink-0 items-center gap-2 px-4">
          <SidebarTrigger className="-ml-1" />
          <div className="ml-auto flex items-center gap-2">
            <QuickSearch groups={groups} />
            <ButtonLink href="/" variant="ghost">
              Public site
            </ButtonLink>
            <ThemeToggle />
          </div>
        </header>
        <div className="grid flex-1 content-start gap-6 p-4 pb-12 md:p-6">{children}</div>
      </SidebarInset>
    </SidebarProvider>
  )
}

function QuickSearch({ groups }: { groups: NavGroup[] }) {
  const [open, setOpen] = useState(false)
  const router = useRouter()
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key.toLowerCase() !== "k" || !(e.metaKey || e.ctrlKey)) return
      e.preventDefault()
      setOpen((now) => !now)
    }
    document.addEventListener("keydown", onKey)
    return () => document.removeEventListener("keydown", onKey)
  }, [])
  return (
    <>
      <Button variant="outline" onClick={() => setOpen(true)} aria-label="Go to a page">
        <SearchIcon />
        <kbd className="hidden font-mono text-xs text-muted-foreground sm:inline">Ctrl K</kbd>
      </Button>
      <CommandDialog open={open} onOpenChange={setOpen} title="Go to a page" description="Type a page name">
        <Command>
          <CommandInput placeholder="Go to…" />
          <CommandList>
            <CommandEmpty>No page with that name.</CommandEmpty>
            {groups.map((g) => (
              <CommandGroup key={g.label} heading={g.label}>
                {g.items.map((i) => (
                  <CommandItem
                    key={i.url}
                    onSelect={() => {
                      setOpen(false)
                      router.push(i.url)
                    }}
                  >
                    <i.icon />
                    {i.title}
                  </CommandItem>
                ))}
              </CommandGroup>
            ))}
          </CommandList>
        </Command>
      </CommandDialog>
    </>
  )
}
