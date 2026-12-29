"use client"

import Link from "next/link"
import { useSearchParams } from "next/navigation"
import { z } from "zod"
import { ApiError, client } from "@/lib/api"
import { goFresh, safePath } from "@/lib/session"
import { Form, TextField, useZodForm } from "@/components/form"

const schema = z.object({
  fullName: z.string().trim().min(1, "Tell us your name."),
  email: z.email("Type your email address."),
  password: z.string().min(10, "Use at least 10 characters."),
})

export default function RegisterPage() {
  const next = useSearchParams().get("next")
  const form = useZodForm(schema, { fullName: "", email: "", password: "" })
  return (
    <>
      <h1 className="text-2xl font-semibold tracking-tight">Create your account</h1>
      <Form
        form={form}
        submit="Create account"
        onSubmit={async (body) => {
          await client.POST("/api/v1/auth/register", { body })
          try {
            await client.POST("/api/v1/auth/login", { body: { email: body.email, password: body.password } })
          } catch (error) {
            // The API doesn't say so directly, but this means the address already had an account.
            if (error instanceof ApiError && error.status === 401) throw new ApiError("This address may already have an account. Try signing in, or reset your password.", 401)
            throw error
          }
          goFresh(safePath(next))
        }}
      >
        <TextField name="fullName" label="Name" autoComplete="name" />
        <TextField name="email" label="Email" type="email" autoComplete="email" />
        <TextField name="password" label="Password" type="password" autoComplete="new-password" hint="At least 10 characters." />
      </Form>
      <p className="text-sm text-muted-foreground">
        Already have an account?{" "}
        <Link href={`/sign-in${next ? `?next=${encodeURIComponent(next)}` : ""}`} className="underline underline-offset-4">
          Sign in
        </Link>
      </p>
    </>
  )
}
