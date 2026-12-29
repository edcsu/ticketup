"use client"

import { useRouter, useSearchParams } from "next/navigation"
import { toast } from "sonner"
import { z } from "zod"
import { client } from "@/lib/api"
import { Form, TextField, useZodForm } from "@/components/form"

const schema = z.object({ password: z.string().min(10, "Use at least 10 characters.") })

export default function ResetPasswordPage() {
  const router = useRouter()
  const params = useSearchParams()
  const form = useZodForm(schema, { password: "" })
  return (
    <>
      <h1 className="text-2xl font-semibold tracking-tight">Pick a new password</h1>
      <Form
        form={form}
        submit="Save password"
        onSubmit={async ({ password }) => {
          await client.POST("/api/v1/auth/reset-password", { body: { email: params.get("email") ?? "", token: params.get("token") ?? "", password } })
          toast.success("Your password is changed. Please sign in.")
          router.push("/sign-in")
        }}
      >
        <TextField name="password" label="New password" type="password" autoComplete="new-password" hint="At least 10 characters." />
      </Form>
    </>
  )
}
