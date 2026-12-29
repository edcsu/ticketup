"use client"

import Link from "next/link"
import { useSearchParams } from "next/navigation"
import { z } from "zod"
import { client } from "@/lib/api"
import { goFresh, safePath } from "@/lib/session"
import { Form, TextField, useZodForm } from "@/components/form"

const schema = z.object({ email: z.email("Type your email address."), password: z.string().min(1, "Type your password.") })

export default function SignInPage() {
  const next = useSearchParams().get("next")
  const form = useZodForm(schema, { email: "", password: "" })
  return (
    <>
      <h1 className="text-2xl font-semibold tracking-tight">Sign in</h1>
      <Form
        form={form}
        submit="Sign in"
        onSubmit={async (body) => {
          await client.POST("/api/v1/auth/login", { body })
          goFresh(safePath(next))
        }}
      >
        <TextField name="email" label="Email" type="email" autoComplete="email" />
        <TextField name="password" label="Password" type="password" autoComplete="current-password" />
      </Form>
      <p className="flex justify-between text-sm text-muted-foreground">
        <Link href="/forgot-password" className="underline underline-offset-4">
          Forgot your password?
        </Link>
        <Link href={`/register${next ? `?next=${encodeURIComponent(next)}` : ""}`} className="underline underline-offset-4">
          Create an account
        </Link>
      </p>
    </>
  )
}
