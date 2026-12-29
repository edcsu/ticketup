"use client"

import { toast } from "sonner"
import { z } from "zod"
import { api, type Schemas } from "@/lib/api"
import { useFeature, useMe } from "@/lib/session"
import { ActionButton, PageTitle, Panel, SignedIn } from "@/components/bits"
import { CheckField, Form, TextField, useZodForm } from "@/components/form"

export default function SettingsPage() {
  const { me } = useMe()
  return <SignedIn>{me && <Settings me={me} />}</SignedIn>
}

const profileSchema = z.object({ fullName: z.string().trim().min(1, "Tell us your name."), phone: z.string(), smsEnabled: z.boolean() })
const passwordSchema = z.object({ currentPassword: z.string().min(1, "Type your current password."), password: z.string().min(10, "Use at least 10 characters.") })

function Settings({ me }: { me: Schemas["MeResponse"] }) {
  const smsOn = useFeature("Notifications.Sms")
  const save = api.useMutation("put", "/api/v1/me")
  const change = api.useMutation("post", "/api/v1/me/password")
  const resend = api.useMutation("post", "/api/v1/auth/resend-confirmation")
  const profile = useZodForm(profileSchema, { fullName: me.fullName, phone: me.phone ?? "", smsEnabled: me.smsEnabled })
  const password = useZodForm(passwordSchema, { currentPassword: "", password: "" })

  return (
    <div className="mx-auto grid max-w-xl gap-6">
      <PageTitle title="Settings" note={me.email} />
      {!me.emailConfirmed && (
        <Panel title="Confirm your email">
          <p className="text-sm text-muted-foreground">Use the link we sent you. Guest tickets for this address wait until you do.</p>
          <ActionButton variant="outline" className="justify-self-start" onAction={() => resend.mutateAsync({}).then(() => toast.success("Sent. Check your email."))}>
            Send it again
          </ActionButton>
        </Panel>
      )}
      <Panel title="About you">
        <Form
          form={profile}
          submit="Save"
          onSubmit={(v) => save.mutateAsync({ body: { ...v, phone: v.phone.trim() || null } }).then(() => toast.success("Saved."))}
        >
          <TextField name="fullName" label="Name" autoComplete="name" />
          <TextField name="phone" label="Phone" type="tel" autoComplete="tel" hint="With country code, like +256700123456." />
          {smsOn && <CheckField name="smsEnabled" label="Text me about my tickets" />}
        </Form>
      </Panel>
      <Panel title="Password">
        <Form
          form={password}
          submit="Change password"
          onSubmit={(v) =>
            change.mutateAsync({ body: v }).then(() => {
              password.reset()
              toast.success("Your password is changed.")
            })
          }
        >
          <TextField name="currentPassword" label="Current password" type="password" autoComplete="current-password" />
          <TextField name="password" label="New password" type="password" autoComplete="new-password" hint="At least 10 characters." />
        </Form>
      </Panel>
    </div>
  )
}
