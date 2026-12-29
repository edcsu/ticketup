"use client"

import { useRouter, useSearchParams } from "next/navigation"
import { toast } from "sonner"
import { api } from "@/lib/api"
import { ActionButton } from "@/components/bits"

export default function ConfirmEmailPage() {
  const router = useRouter()
  const params = useSearchParams()
  const confirm = api.useMutation("post", "/api/v1/auth/confirm-email")
  // A button, because some email apps open links on their own to check them.
  return (
    <>
      <h1 className="text-2xl font-semibold tracking-tight">Confirm your email</h1>
      <ActionButton
        size="lg"
        onAction={async () => {
          await confirm.mutateAsync({ body: { userId: params.get("userId") ?? "", token: params.get("token") ?? "" } })
          toast.success("Thanks, your email is confirmed.")
          router.push("/tickets")
        }}
      >
        Yes, this is my email
      </ActionButton>
    </>
  )
}
