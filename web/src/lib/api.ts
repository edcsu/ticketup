import createClient from "openapi-fetch"
import createQueries from "openapi-react-query"
import type { components, paths } from "./api-types"

export type Schemas = components["schemas"]
export type Permission = Schemas["Permission"]

/** Any answer from the API that isn't a success. `fields` has one message per form field. */
export class ApiError extends Error {
  constructor(
    message: string,
    readonly status: number,
    readonly fields: Record<string, string> = {}
  ) {
    super(message)
  }
}

export async function toApiError(response: Response) {
  const problem = await response.json().catch(() => null)
  const fields = Object.fromEntries(
    Object.entries((problem?.errors ?? {}) as Record<string, string[]>).map(([name, messages]) => [name, messages[0]])
  )
  const message =
    response.status === 429
      ? "That was a bit fast. Please wait a moment and try again."
      : (problem?.detail ?? Object.values(fields)[0] ?? "Something went wrong. Please try again.")
  return new ApiError(message, response.status, fields)
}

/** The API asks for this header on every change. Other sites can't send it, so they can't act as you. */
export const ourHeader = { "X-TicketUp": "1" }

export const client = createClient<paths>({ baseUrl: "", headers: ourHeader })
client.use({
  onResponse: async ({ response }) => {
    if (!response.ok) throw await toApiError(response)
  },
})

/** Typed hooks: `api.useQuery("get", path, …)` and `api.useMutation("post", path)`. */
export const api = createQueries(client)

export async function upload(method: "POST" | "PUT", url: string, form: FormData) {
  const response = await fetch(url, { method, body: form, headers: ourHeader })
  if (!response.ok) throw await toApiError(response)
}

/** Saves a file from the API. Unlike a plain link, it can show an error. */
export async function download(url: string) {
  const response = await fetch(url)
  if (!response.ok) throw await toApiError(response)
  const header = response.headers.get("Content-Disposition") ?? ""
  const encoded = header.match(/filename\*=UTF-8''([^;]+)/i)?.[1]
  const link = document.createElement("a")
  link.href = URL.createObjectURL(await response.blob())
  link.download = encoded ? decodeURIComponent(encoded) : (header.match(/filename="?([^";]+)/i)?.[1] ?? "download")
  link.click()
  URL.revokeObjectURL(link.href)
}
