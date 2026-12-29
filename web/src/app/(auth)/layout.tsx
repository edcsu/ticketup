import { Suspense } from "react"
import { Logo } from "@/components/site-header"

export default function AuthLayout({ children }: { children: React.ReactNode }) {
  return (
    <div className="grid min-h-svh lg:grid-cols-2">
      <div className="dark hidden flex-col justify-between bg-zinc-950 p-8 text-zinc-50 lg:flex">
        <Logo />
        <p className="max-w-md text-4xl leading-tight font-semibold tracking-tight text-balance">Your seat, your ticket, on your phone.</p>
        <p className="text-sm text-zinc-400">Buy in a minute. Get your money back if it&apos;s cancelled.</p>
      </div>
      <main className="flex flex-col items-center justify-center gap-8 px-6 py-12">
        <div className="lg:hidden">
          <Logo />
        </div>
        <div className="grid w-full max-w-sm gap-6">
          <Suspense>{children}</Suspense>
        </div>
      </main>
    </div>
  )
}
