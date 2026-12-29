"use client"

import { useSearchParams } from "next/navigation"
import { api } from "@/lib/api"
import { chooseOrganizer, goFresh, useMe } from "@/lib/session"
import { ActionButton, ButtonLink, Loaded, word } from "@/components/bits"
import { signOut } from "@/components/site-header"
import { Button } from "@/components/ui/button"

export default function InvitePage() {
  const token = useSearchParams().get("token") ?? ""
  const { me, isPending } = useMe()
  const invite = api.useQuery("get", "/api/v1/invites/{token}", { params: { path: { token } } })
  const accept = api.useMutation("post", "/api/v1/invites/accept")
  const here = encodeURIComponent(`/invite?token=${token}`)

  return (
    <Loaded query={invite}>
      {(i) => (
        <>
          <div>
            <h1 className="text-2xl font-semibold tracking-tight text-balance">Join {i.organizerName}</h1>
            <p className="mt-2 text-sm text-muted-foreground">
              They invited {i.email} as {word(i.role).toLowerCase()}.
            </p>
          </div>
          {!isPending && !me && (
            <div className="grid gap-2">
              <ButtonLink size="lg" href={`/sign-in?next=${here}`}>
                Sign in to join
              </ButtonLink>
              <ButtonLink size="lg" variant="outline" href={`/register?next=${here}`}>
                Create an account
              </ButtonLink>
            </div>
          )}
          {me && me.email.toLowerCase() === i.email.toLowerCase() && (
            <ActionButton
              size="lg"
              onAction={async () => {
                chooseOrganizer(await accept.mutateAsync({ body: { token } }))
                goFresh(i.role === "GateStaff" ? "/gate" : "/organizer")
              }}
            >
              Join the team
            </ActionButton>
          )}
          {me && me.email.toLowerCase() !== i.email.toLowerCase() && (
            <div className="grid gap-3">
              <p className="text-sm">You are signed in as {me.email}. This invite is for another address.</p>
              <Button variant="outline" size="lg" onClick={signOut}>
                Sign out
              </Button>
            </div>
          )}
        </>
      )}
    </Loaded>
  )
}
