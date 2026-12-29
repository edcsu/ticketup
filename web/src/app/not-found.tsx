import Link from "next/link"

export default function NotFound() {
  return (
    <main className="m-auto grid gap-2 p-6 text-center">
      <h1 className="text-2xl font-semibold">We can&apos;t find that page</h1>
      <Link href="/" className="text-sm underline underline-offset-4">
        See what&apos;s on
      </Link>
    </main>
  )
}
