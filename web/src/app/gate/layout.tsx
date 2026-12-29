import { SiteHeader } from "@/components/site-header"
import { SignedIn } from "@/components/bits"

export default function GateLayout({ children }: { children: React.ReactNode }) {
  return (
    <>
      <SiteHeader />
      <main className="mx-auto w-full max-w-lg flex-1 px-4 py-6">
        <SignedIn>{children}</SignedIn>
      </main>
    </>
  )
}
