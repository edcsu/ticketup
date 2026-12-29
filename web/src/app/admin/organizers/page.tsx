"use client"

import { useState } from "react"
import { api } from "@/lib/api"
import { date } from "@/lib/time"
import { DataTable, Loaded, PageTitle, Pager, Panel } from "@/components/bits"
import { Input } from "@/components/ui/input"

export default function OrganizersPage() {
  return (
    <>
      <PageTitle title="Organizers and people" />
      <Organizers />
      <People />
    </>
  )
}

function useSearch() {
  const [search, setSearch] = useState("")
  const [page, setPage] = useState(1)
  const box = (label: string) => (
    <Input type="search" aria-label={label} placeholder="Search" className="w-48" value={search} onChange={(e) => { setSearch(e.target.value); setPage(1) }} />
  )
  return { params: { query: { search: search || undefined, page } }, setPage, box }
}

function Organizers() {
  const { params, setPage, box } = useSearch()
  const list = api.useQuery("get", "/api/v1/admin/organizers", { params }, { placeholderData: (old) => old })
  return (
    <Panel title="Organizers" action={box("Search organizers")}>
      <Loaded query={list}>
        {(l) => (
          <>
            <DataTable
              rows={l.items}
              rowKey={(o) => o.id}
              empty="No organizers here."
              columns={[
                { title: "Name", cell: (o) => o.name },
                { title: "Contact", cell: (o) => o.contactEmail },
                { title: "Since", cell: (o) => date(o.createdAtUtc) },
              ]}
            />
            <Pager {...l} onPage={setPage} />
          </>
        )}
      </Loaded>
    </Panel>
  )
}

function People() {
  const { params, setPage, box } = useSearch()
  const list = api.useQuery("get", "/api/v1/admin/users", { params }, { placeholderData: (old) => old })
  return (
    <Panel title="People" action={box("Search people")}>
      <Loaded query={list}>
        {(l) => (
          <>
            <DataTable
              rows={l.items}
              rowKey={(u) => u.id}
              empty="Nobody here."
              columns={[
                { title: "Name", cell: (u) => u.fullName },
                { title: "Email", cell: (u) => u.email },
                { title: "Email confirmed", cell: (u) => (u.emailConfirmed ? "Yes" : "Not yet") },
                { title: "Since", cell: (u) => date(u.createdAtUtc) },
              ]}
            />
            <Pager {...l} onPage={setPage} />
          </>
        )}
      </Loaded>
    </Panel>
  )
}
