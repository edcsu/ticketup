"use client"

import { PlusIcon } from "lucide-react"
import { toast } from "sonner"
import { z } from "zod"
import { api, type Schemas } from "@/lib/api"
import { useMe, useOrganizers } from "@/lib/session"
import { date } from "@/lib/time"
import { ActionButton, Confirm, DataTable, Loaded, PageTitle, Panel, Popup, word } from "@/components/bits"
import { ChecksField, Form, SelectField, TextField, useZodForm } from "@/components/form"
import { Button } from "@/components/ui/button"

type Role = Schemas["OrganizerRole"]
const roles: { value: Role; label: string }[] = [
  { value: "Manager", label: "Manager: events, sales and refunds" },
  { value: "Finance", label: "Finance: orders, reports and money" },
  { value: "GateStaff", label: "Gate staff: check-in for chosen events" },
  { value: "Owner", label: "Owner: everything" },
]

export default function TeamPage() {
  const { current } = useOrganizers()
  const { me } = useMe()
  const params = { path: { organizerId: current?.id ?? "" } }
  const members = api.useQuery("get", "/api/v1/organizers/{organizerId}/members", { params })
  const invites = api.useQuery("get", "/api/v1/organizers/{organizerId}/invites", { params })
  const save = api.useMutation("put", "/api/v1/organizers/{organizerId}/members/{memberId}")
  const remove = api.useMutation("delete", "/api/v1/organizers/{organizerId}/members/{memberId}")
  const invite = api.useMutation("post", "/api/v1/organizers/{organizerId}/invites")
  const withdraw = api.useMutation("delete", "/api/v1/organizers/{organizerId}/invites/{inviteId}")
  if (!current) return null

  return (
    <>
      <PageTitle title="Team">
        <Popup trigger={<Button><PlusIcon /> Invite someone</Button>} title="Invite someone" text="We email them a link. It works for a few days.">
          {(close) => (
            <RoleForm
              organizerId={current.id}
              submit="Send invite"
              askEmail
              onSave={async (body) => {
                await invite.mutateAsync({ params, body })
                toast.success(`We invited ${body.email}.`)
                close()
              }}
            />
          )}
        </Popup>
      </PageTitle>
      <Panel>
        <Loaded query={members}>
          {(list) => (
            <DataTable
              rows={list}
              rowKey={(m) => m.id}
              empty="Nobody yet."
              columns={[
                { title: "Name", cell: (m) => <>{m.name}<span className="block text-xs text-muted-foreground">{m.email}</span></> },
                { title: "Role", cell: (m) => word(m.role) + (m.role === "GateStaff" ? `, ${m.eventIds.length} ${m.eventIds.length === 1 ? "event" : "events"}` : "") },
                {
                  title: "",
                  right: true,
                  cell: (m) =>
                    m.userId !== me?.id && (
                      <>
                        <Popup trigger={<Button variant="ghost" size="sm">Change</Button>} title={m.name}>
                          {(close) => (
                            <RoleForm
                              organizerId={current.id}
                              submit="Save"
                              start={m}
                              onSave={(body) => save.mutateAsync({ params: { path: { ...params.path, memberId: m.id } }, body }).then(close)}
                            />
                          )}
                        </Popup>
                        <Confirm
                          trigger={<Button variant="ghost" size="sm">Remove</Button>}
                          title={`Remove ${m.name}?`}
                          text="They lose access right away."
                          yes="Remove"
                          onYes={() => remove.mutateAsync({ params: { path: { ...params.path, memberId: m.id } } })}
                        />
                      </>
                    ),
                },
              ]}
            />
          )}
        </Loaded>
      </Panel>
      {!!invites.data?.length && (
        <Panel title="Waiting for an answer">
          <DataTable
            rows={invites.data}
            rowKey={(i) => i.id}
            empty=""
            columns={[
              { title: "Email", cell: (i) => i.email },
              { title: "Role", cell: (i) => word(i.role) },
              { title: "Link works until", cell: (i) => date(i.expiresAtUtc) },
              {
                title: "",
                right: true,
                cell: (i) => (
                  <ActionButton variant="ghost" size="sm" onAction={() => withdraw.mutateAsync({ params: { path: { ...params.path, inviteId: i.id } } })}>
                    Take back
                  </ActionButton>
                ),
              },
            ]}
          />
        </Panel>
      )}
      <OrganizerDetails key={current.id} organizer={current} />
    </>
  )
}

const roleSchema = z.object({ email: z.string(), role: z.enum(["Owner", "Manager", "Finance", "GateStaff"]), eventIds: z.array(z.string()) })

function RoleForm({ organizerId, start, submit, askEmail, onSave }: { organizerId: string; start?: { role: Role; eventIds: string[] }; submit: string; askEmail?: boolean; onSave: (body: Schemas["InviteRequest"]) => Promise<unknown> }) {
  const events = api.useQuery("get", "/api/v1/organizers/{organizerId}/events", { params: { path: { organizerId }, query: { time: "Upcoming", pageSize: 100 } } })
  const form = useZodForm(askEmail ? roleSchema.extend({ email: z.email("Type an email address.") }) : roleSchema, { email: "", role: start?.role ?? "Manager", eventIds: start?.eventIds ?? [] })
  const isGate = form.watch("role") === "GateStaff"
  return (
    <Form form={form} submit={submit} onSubmit={(v) => onSave({ ...v, eventIds: isGate ? v.eventIds : [] })}>
      {askEmail && <TextField name="email" label="Email" type="email" />}
      <SelectField name="role" label="Role" options={roles} />
      {isGate && <ChecksField name="eventIds" label="Events they can scan" options={(events.data?.items ?? []).map((e) => ({ value: e.id, label: e.name }))} />}
    </Form>
  )
}

const detailsSchema = z.object({ name: z.string().trim().min(1, "Give it a name."), contactEmail: z.email("Type an email address.") })

function OrganizerDetails({ organizer }: { organizer: Schemas["MyOrganizerResponse"] }) {
  const save = api.useMutation("put", "/api/v1/organizers/{organizerId}")
  const form = useZodForm(detailsSchema, { name: organizer.name, contactEmail: organizer.contactEmail })
  return (
    <Panel title="About the organizer">
      <Form form={form} submit="Save" className="max-w-md" onSubmit={(body) => save.mutateAsync({ params: { path: { organizerId: organizer.id } }, body }).then(() => toast.success("Saved."))}>
        <TextField name="name" label="Organizer name" />
        <TextField name="contactEmail" label="Contact email" type="email" />
      </Form>
    </Panel>
  )
}
