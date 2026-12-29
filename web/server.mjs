// Runs Next.js and tells the API who is really calling.
// Next.js doesn't pass the visitor's address on, so without this everyone would share one rate limit.
import { createServer } from "node:http"
import next from "next"

const dev = process.env.NODE_ENV !== "production"
const port = Number(process.env.PORT ?? 3000)
const hostname = process.env.HOST ?? "localhost"
// Set this only when your own proxy (nginx, a load balancer) sits in front and sets the header itself.
const hasProxyInFront = process.env.BEHIND_PROXY === "true"

const app = next({ dev, hostname, port })
await app.prepare()
const handle = app.getRequestHandler()
const upgrade = app.getUpgradeHandler()

function setCaller(request) {
  if (hasProxyInFront) return
  // Overwrite it, so visitors can't make up an address.
  request.headers["x-forwarded-for"] = request.socket.remoteAddress
  request.headers["x-forwarded-proto"] = "http"
}

createServer((request, response) => {
  setCaller(request)
  handle(request, response)
})
  .on("upgrade", (request, socket, head) => {
    setCaller(request)
    upgrade(request, socket, head)
  })
  .listen(port, () => console.log(`TicketUp is on http://${hostname}:${port}`))
