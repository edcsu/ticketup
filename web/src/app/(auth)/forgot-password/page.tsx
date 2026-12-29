"use client"

import { useState } from "react"
import { z } from "zod"
import { client } from "@/lib/api"
import { Form, TextField, useZodForm } from "@/components/form"

const schema = z.object({ email: z.email("Type your email address.") })

export default function ForgotPasswordPage() {
  const form = useZodForm(schema, { email: "" })
  const [sent, setSent] = useState(false)
  return (
    <>
      <h1 className="text-2xl font-semibold tracking-tight">Forgot your password?</h1>
      {sent ? (
        <p className="text-sm text-muted-foreground">If that address has an account, a link is on its way. Check your email.</p>
      ) : (
        <Form form={form} submit="Send me a link" onSubmit={(body) => client.POST("/api/v1/auth/forgot-password", { body }).then(() => setSent(true))}>
          <TextField name="email" label="Email" type="email" autoComplete="email" />
        </Form>
      )}
    </>
  )
}
