// Fills a fresh, local TicketUp with people, events and sales. It only uses the public API.
// Start the API first, then run: node demo/seed.mjs
import { readFile } from "node:fs/promises"

const api = process.env.API_URL ?? "http://localhost:5080"
const password = "demo-password"
const here = new URL(".", import.meta.url)

let people = 0

/** Everyone gets their own address, or they would all share one sign-in limit. */
class Person {
  constructor(name, email) {
    this.name = name
    this.email = email
    this.address = `10.0.0.${++people}`
  }

  async call(method, path, body) {
    const isForm = body instanceof FormData
    const response = await fetch(`${api}/api/v1${path}`, {
      method,
      headers: {
        "X-Forwarded-For": this.address,
        ...(this.token && { Authorization: `Bearer ${this.token}` }),
        ...(body && !isForm && { "Content-Type": "application/json" }),
      },
      body: isForm ? body : body && JSON.stringify(body),
    })
    const text = await response.text()
    if (!response.ok) throw new Error(`${method} ${path} for ${this.email} gave ${response.status}: ${text}`)
    return text ? JSON.parse(text) : null
  }

  get = (path) => this.call("GET", path)
  post = (path, body) => this.call("POST", path, body)
  put = (path, body) => this.call("PUT", path, body)

  async signIn(secret = password) {
    this.token = (await this.post("/auth/token", { email: this.email, password: secret })).accessToken
    return this
  }
}

const sleep = (ms) => new Promise((done) => setTimeout(done, ms))

async function waitFor(what, check) {
  for (let i = 0; i < 150; i++) {
    const found = await check()
    if (found) return found
    await sleep(200)
  }
  throw new Error(`Waited too long for ${what}.`)
}

const visitor = new Person("Visitor", "visitor")

/** Finds a link in the test emails, the way a person would. */
async function linkFor(email, page) {
  const link = await waitFor(`the ${page} email to ${email}`, async () => {
    const messages = await visitor.get(`/dev/messages?to=${encodeURIComponent(email)}`)
    return messages.map((m) => m.body.match(new RegExp(`href="([^"]*${page}[^"]*)"`))?.[1]).find(Boolean)
  })
  return new URL(link.replaceAll("&amp;", "&")).searchParams
}

async function signUp(name, email) {
  const person = new Person(name, email)
  await person.post("/auth/register", { fullName: name, email, password })
  const link = await linkFor(email, "/confirm-email")
  await person.post("/auth/confirm-email", { userId: link.get("userId"), token: link.get("token") })
  return person.signIn()
}

async function join(owner, organizerId, person, role, eventIds = []) {
  await owner.post(`/organizers/${organizerId}/invites`, { email: person.email, role, eventIds })
  await person.post("/invites/accept", { token: (await linkFor(person.email, "/invite")).get("token") })
}

const hour = 3_600_000
const from = (hours) => new Date(Math.ceil(Date.now() / 60_000) * 60_000 + hours * hour).toISOString()

/** A start time on a later day, at a whole hour in East Africa Time. */
function on(daysAhead, hourOfDay) {
  const day = new Date(Date.now() + daysAhead * 24 * hour)
  day.setUTCHours(hourOfDay - 3, 0, 0, 0)
  return day.getTime()
}
const at = (time) => new Date(time).toISOString()

async function makeEvent(owner, organizerId, { types, cover, publish = true, ...details }) {
  const id = await owner.post(`/organizers/${organizerId}/events`, { currency: "UGX", ...details })
  const typeIds = {}
  for (const type of types)
    typeIds[type.name] = await owner.post(`/events/${id}/ticket-types`, { description: null, maxPerOrder: 10, salesStart: null, salesEnd: null, ...type })
  if (cover) await owner.put(`/events/${id}/cover`, await fileForm(cover, "image/jpeg"))
  if (publish) await owner.post(`/events/${id}/publish`)
  return { id, typeIds }
}

async function fileForm(path, type, visibility) {
  const form = new FormData()
  form.set("file", new Blob([await readFile(new URL(path, here))], { type }), path.split("/").pop())
  if (visibility) form.set("visibility", visibility)
  return form
}

/** Holds seats, pays with the mock provider, and waits for the tickets. */
async function buy(buyer, event, wanted, { code, outcome = "Approve" } = {}) {
  const items = Object.entries(wanted).map(([name, quantity]) => ({ ticketTypeId: event.typeIds[name], quantity }))
  const orderId = await buyer.post(`/events/${event.id}/orders`, { items })
  if (code) await buyer.put(`/orders/${orderId}/promo`, { code })
  const order = await buyer.get(`/orders/${orderId}`)
  if (order.total === 0) await buyer.post(`/orders/${orderId}/confirm`)
  else {
    const payment = await buyer.post(`/orders/${orderId}/payment`, { method: "mock", phone: null })
    const reference = new URL(payment.redirectUrl).pathname.split("/").pop()
    await buyer.post(`/dev/mock-payments/${reference}`, { outcome })
  }
  await waitFor(`order ${orderId}`, async () => (await buyer.get(`/orders/${orderId}`)).status === "Completed")
  return orderId
}

// ---------- the story ----------

const admin = await new Person("Admin", "admin@ticketup.local").signIn("admin-password")
if ((await admin.get("/admin/organizers")).items.length > 0) {
  console.log("This TicketUp already has data, so there is nothing to do. Use an empty database to start again.")
  process.exit(0)
}

console.log("Signing people up…")
const [amina, brian, faith, moses, wanjiru] = await Promise.all([
  signUp("Amina Nakato", "amina@demo.test"),
  signUp("Brian Okello", "brian@demo.test"),
  signUp("Faith Auma", "faith@demo.test"),
  signUp("Moses Kato", "moses@demo.test"),
  signUp("Wanjiru Kamau", "wanjiru@demo.test"),
])
const names = ["Sarah Namutebi", "David Ochieng", "Grace Akello", "Peter Mugisha", "Joan Atieno", "Samuel Kiprop", "Esther Nabirye", "Ivan Ssebunya"]
const buyers = await Promise.all(names.map((name) => signUp(name, `${name.split(" ")[0].toLowerCase()}@demo.test`)))
const [sarah, david, grace, peter, joan, samuel, esther, ivan] = buyers

console.log("Creating events…")
const nile = await amina.post("/organizers", { name: "Nile Sounds", contactEmail: "hello@nilesounds.test" })
const rift = await wanjiru.post("/organizers", { name: "Rift Talks", contactEmail: "hello@rifttalks.test" })
await amina.put(`/organizers/${nile}/payout-details`, { method: "MobileMoney", institution: "MTN", accountName: "Amina Nakato", accountNumber: "+256700000001" })

const lakeside = await makeEvent(amina, nile, {
  name: "Lakeside Live",
  description: "An evening of live bands by the water.\n\nGates open two hours before the first band. Bring a jacket, it gets windy after dark. Food and drinks are on sale inside.",
  venue: "Entebbe Botanical Gardens",
  startsAt: at(on(24, 17)),
  endsAt: at(on(24, 23)),
  cover: "covers/lakeside-live.jpg",
  types: [
    { name: "Regular", price: 50_000, quantity: 400 },
    { name: "VIP", price: 150_000, quantity: 60, description: "Seats at the front and a drink on arrival.", maxPerOrder: 4 },
    { name: "Student", price: 25_000, quantity: 100, description: "Bring your student ID.", maxPerOrder: 2 },
  ],
})
// Started a while ago and ends soon, so you can try check-in now and a payout in a few minutes.
const sunset = await makeEvent(amina, nile, {
  name: "Sunset Sessions",
  description: "Slow music and good company until the sun goes down.",
  venue: "Kololo Rooftop, Kampala",
  startsAt: from(-3),
  endsAt: from(0.25),
  cover: "covers/sunset-sessions.jpg",
  types: [{ name: "Entry", price: 30_000, quantity: 80, salesEnd: from(0.25) }],
})
const stories = await makeEvent(amina, nile, {
  name: "Story Night",
  description: "Six people, six true stories, one small room.",
  venue: "The Reading Room, Jinja",
  startsAt: at(on(9, 19)),
  endsAt: at(on(9, 21)),
  types: [{ name: "Seat", price: 20_000, quantity: 6, maxPerOrder: 4 }],
})
const market = await makeEvent(amina, nile, {
  name: "Makers Market",
  description: "Crafts, clothes and food from forty local makers. Free to get in, but we need to know how many people are coming.",
  venue: "Railway Grounds, Kampala",
  startsAt: at(on(12, 10)),
  endsAt: at(on(12, 18)),
  cover: "covers/makers-market.jpg",
  types: [{ name: "Free entry", price: 0, quantity: 500 }],
})
const rained = await makeEvent(amina, nile, {
  name: "Garden Jazz",
  description: "Jazz on the lawn.",
  venue: "Botanical Lawn, Entebbe",
  startsAt: at(on(5, 16)),
  endsAt: at(on(5, 20)),
  types: [{ name: "Entry", price: 40_000, quantity: 100 }],
})
await makeEvent(amina, nile, {
  name: "New Year Picnic",
  description: "Still planning this one.",
  venue: "To be confirmed",
  startsAt: at(on(60, 11)),
  endsAt: at(on(60, 17)),
  publish: false,
  types: [{ name: "Family", price: 80_000, quantity: 50 }],
})
const product = await makeEvent(wanjiru, rift, {
  name: "Nairobi Product Day",
  description: "A day of short talks about building things people want. Lunch is included.",
  venue: "Westlands Hall, Nairobi",
  currency: "KES",
  startsAt: at(on(17, 9)),
  endsAt: at(on(17, 17)),
  types: [
    { name: "Standard", price: 250_000, quantity: 200 },
    { name: "Early bird", price: 180_000, quantity: 30, description: "Same day, lower price." },
  ],
})

console.log("Adding the team, promo codes, guests and files…")
await join(amina, nile, brian, "Manager")
await join(amina, nile, faith, "Finance")
await join(amina, nile, moses, "GateStaff", [sunset.id, lakeside.id])
await amina.post(`/events/${lakeside.id}/promo-codes`, {
  code: "EARLY20", kind: "Percent", value: 20, startsAt: null, endsAt: null, maxUses: 100, maxUsesPerPerson: 1, ticketTypeIds: [], active: true,
})
await amina.post(`/events/${lakeside.id}/documents`, await fileForm("files/getting-there.txt", "text/plain", "TicketHolders"))
await amina.post(`/events/${lakeside.id}/documents`, await fileForm("files/crew-times.csv", "text/csv", "OrganizerOnly"))
await amina.post(`/events/${lakeside.id}/guests`, { name: "Peter Mugisha", email: peter.email, ticketTypeId: lakeside.typeIds.VIP, quantity: 2 })

console.log("Selling tickets…")
// Different buyers go at the same time. One buyer's orders go one after the other.
await Promise.all([
  (async () => {
    await buy(sarah, lakeside, { Regular: 2, VIP: 1 }, { code: "EARLY20" })
    await buy(sarah, sunset, { Entry: 2 })
    await buy(sarah, market, { "Free entry": 3 })
  })(),
  (async () => {
    await buy(david, lakeside, { Regular: 4 })
    await buy(david, product, { "Early bird": 1 })
  })(),
  (async () => {
    await buy(grace, lakeside, { Student: 2 }, { code: "EARLY20" })
    await buy(grace, sunset, { Entry: 3 })
  })(),
  buy(peter, sunset, { Entry: 4 }),
  buy(joan, stories, { Seat: 4 }),
  (async () => {
    await buy(samuel, stories, { Seat: 2 })
    await buy(samuel, product, { Standard: 3 })
  })(),
  buy(esther, rained, { Entry: 2 }),
  // This one's refund will fail on purpose, so the admin has something to sort out.
  buy(ivan, rained, { Entry: 1 }, { outcome: "ApproveButRefundFails" }),
])

console.log("Filling the waiting list, scanning people in and cancelling the wet one…")
await esther.post(`/events/${stories.id}/waiting-list`, { ticketTypeId: stories.typeIds.Seat, quantity: 2 })
await ivan.post(`/events/${stories.id}/waiting-list`, { ticketTypeId: stories.typeIds.Seat, quantity: 1 })
const early = (await peter.get("/me/tickets")).filter((t) => t.eventId === sunset.id)
for (const ticket of early.slice(0, 3)) await moses.post(`/events/${sunset.id}/check-in`, { code: ticket.code, gate: "Main gate" })
await amina.post(`/events/${rained.id}/cancel`)

console.log(`
Done. Everyone's password is "${password}".

  amina@demo.test     owns Nile Sounds
  brian@demo.test     manager
  faith@demo.test     finance
  moses@demo.test     gate staff
  sarah@demo.test     bought tickets
  esther@demo.test    on a waiting list, and got a refund
  admin@ticketup.local with "admin-password" runs the site

Sunset Sessions is on now and ends in about 15 minutes. After that its money can be paid out.`)
