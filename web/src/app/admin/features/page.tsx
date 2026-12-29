"use client"

import { useState } from "react"
import { toast } from "sonner"
import { XIcon } from "lucide-react"
import { api, type Schemas } from "@/lib/api"
import { ActionButton, Loaded, PageTitle, Panel, Popup, showError } from "@/components/bits"
import { Button } from "@/components/ui/button"
import { Input } from "@/components/ui/input"
import { Switch } from "@/components/ui/switch"

type Flag = Schemas["FlagResponse"]

export default function FeaturesPage() {
  const flags = api.useQuery("get", "/api/v1/admin/features")
  const save = api.useMutation("put", "/api/v1/admin/features/{name}")
  const update = (flag: Flag, body: Schemas["UpdateFlagRequest"]) =>
    save.mutateAsync({ params: { path: { name: flag.name } }, body }).then(() => toast.success("Saved. It takes up to 30 seconds everywhere."))
  return (
    <>
      <PageTitle title="Features" note="Turning off a payment provider only stops new payments. Running ones and refunds carry on." />
      <Panel>
        <Loaded query={flags}>
          {(list) => (
            <ul className="divide-y">
              {list.map((f) => (
                <li key={f.name} className="flex items-center justify-between gap-4 py-3">
                  <div>
                    <p className="font-medium">{f.name}</p>
                    <p className="text-muted-foreground">{f.description}</p>
                    {f.state === "Partial" && (
                      <p>
                        On for {f.percentage}% of people{f.userIds.length > 0 && ` and ${f.userIds.length} by name`}
                      </p>
                    )}
                  </div>
                  <div className="flex items-center gap-3">
                    <Popup trigger={<Button variant="ghost" size="sm" aria-label={`Some people: ${f.name}`}>Some people</Button>} title={f.name} text="Turn this on for part of your users.">
                      {(close) => <SomePeople flag={f} onSave={(body) => update(f, body).then(close)} />}
                    </Popup>
                    <Switch
                      aria-label={f.name}
                      checked={f.state !== "Off"}
                      onCheckedChange={(on) => update(f, { state: on ? "On" : "Off", userIds: [], percentage: 0 }).catch(showError)}
                    />
                  </div>
                </li>
              ))}
            </ul>
          )}
        </Loaded>
      </Panel>
    </>
  )
}

function SomePeople({ flag, onSave }: { flag: Flag; onSave: (body: Schemas["UpdateFlagRequest"]) => Promise<unknown> }) {
  const [percentage, setPercentage] = useState(flag.percentage)
  const [people, setPeople] = useState(flag.userIds.map((id) => ({ id, label: `Person ${id.slice(0, 8)}` })))
  const [search, setSearch] = useState("")
  const found = api.useQuery("get", "/api/v1/admin/users", { params: { query: { search, pageSize: 5 } } }, { enabled: search.length > 1 })
  return (
    <div className="grid gap-4 text-sm">
      <label className="grid gap-1.5 font-medium">
        Share of people, in percent
        <Input type="number" min={0} max={100} value={percentage} onChange={(e) => setPercentage(Number(e.target.value))} />
      </label>
      <label className="grid gap-1.5 font-medium">
        Always on for
        <Input type="search" placeholder="Search by name or email" value={search} onChange={(e) => setSearch(e.target.value)} />
      </label>
      {search.length > 1 && (
        <ul className="grid gap-1">
          {found.data?.items
            .filter((u) => !people.some((p) => p.id === u.id))
            .map((u) => (
              <li key={u.id}>
                <Button variant="ghost" size="sm" onClick={() => { setPeople([...people, { id: u.id, label: u.email }]); setSearch("") }}>
                  Add {u.fullName}, {u.email}
                </Button>
              </li>
            ))}
        </ul>
      )}
      <ul className="flex flex-wrap gap-2">
        {people.map((p) => (
          <li key={p.id}>
            <Button variant="outline" size="sm" aria-label={`Remove ${p.label}`} onClick={() => setPeople(people.filter((x) => x.id !== p.id))}>
              {p.label} <XIcon />
            </Button>
          </li>
        ))}
      </ul>
      <ActionButton size="lg" onAction={() => onSave({ state: "Partial", percentage, userIds: people.map((p) => p.id) })}>
        Save
      </ActionButton>
    </div>
  )
}
