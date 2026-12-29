import { mkdir, readFile, writeFile } from "node:fs/promises"
import { chromium, expect, test, type Download, type Page } from "@playwright/test"

// One evening in the life of TicketUp, clicked through like people would.

const run = Date.now().toString(36)
const password = "a-long-password"
const shots = process.env.SHOTS
const email = (who: string) => `${who}-${run}@e2e.test`

async function shot(page: Page, name: string) {
  if (!shots) return
  await mkdir(shots, { recursive: true })
  await page.waitForTimeout(400)
  await page.screenshot({ path: `${shots}/${name}.png` })
}

async function signUp(page: Page, name: string, who: string) {
  await page.goto("/register")
  await page.getByLabel("Name").fill(name)
  await page.getByLabel("Email").fill(email(who))
  await page.getByLabel("Password").fill(password)
  await page.getByRole("button", { name: "Create account" }).click()
  await page.waitForURL((url) => url.pathname === "/")
  await expect(page.getByRole("button", { name: "Your menu" })).toBeVisible()
}

/** Reads the test inbox and gives the link for one page. */
async function linkFor(page: Page, who: string, path: string) {
  let link = ""
  await expect(async () => {
    const messages = await (await page.request.get(`/api/v1/dev/messages?to=${email(who)}`)).json()
    const found = (messages as { body: string }[]).map((m) => m.body.match(new RegExp(`href="([^"]*${path}[^"]*)"`))?.[1]).find(Boolean)
    expect(found).toBeTruthy()
    link = found!.replaceAll("&amp;", "&")
  }).toPass()
  const url = new URL(link)
  return url.pathname + url.search
}

/** What someone would type into a date and time box, in East Africa Time. */
const eastAfrica = (time: number) => new Date(time + 3 * 3_600_000).toISOString().slice(0, 16)

async function bytes(download: Download) {
  return readFile((await download.path())!)
}

async function createEvent(page: Page, name: string, starts: number, ends: number) {
  await page.goto("/organizer/events/new")
  await page.getByLabel("Name").fill(name)
  await page.getByLabel("About the event").fill("Made by the browser test.")
  await page.getByLabel("Place").fill("Kampala")
  await page.getByLabel("Starts").fill(eastAfrica(starts))
  await page.getByLabel("Ends").fill(eastAfrica(ends))
  await page.getByRole("button", { name: "Create event" }).click()
  await expect(page.getByRole("heading", { name })).toBeVisible()
  return page.url().split("/").pop()!.split("?")[0]
}

async function addType(page: Page, name: string, price: string, seats: string, salesEnd?: number) {
  await page.getByRole("button", { name: "Add type" }).click()
  const box = page.getByRole("dialog")
  await box.getByLabel("Name").fill(name)
  await box.getByLabel("Price").fill(price)
  await box.getByLabel("Seats").fill(seats)
  if (salesEnd) await box.getByLabel("Sales end").fill(eastAfrica(salesEnd))
  await box.getByRole("button", { name: "Add type" }).click()
  await expect(box).toBeHidden()
  await expect(page.getByRole("cell", { name, exact: true })).toBeVisible()
}

/** Shows a ticket's QR code to a pretend camera. */
async function openCamera(picture: Buffer, file: string) {
  await writeFile(file, picture)
  return chromium.launch({
    executablePath: process.env.CHROMIUM_PATH,
    args: ["--use-fake-ui-for-media-stream", "--use-fake-device-for-media-stream", `--use-file-for-fake-video-capture=${file}`],
  })
}

test("from sign-up to payout", async ({ browser }, info) => {
  const phone = { viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true }
  const owner = await (await browser.newContext({ viewport: { width: 1280, height: 800 } })).newPage()
  const buyer = await (await browser.newContext({ ...phone, permissions: [] })).newPage()
  const now = Date.now()
  const ends = Math.ceil((now + 90_000) / 60_000) * 60_000
  let liveId = ""

  await test.step("sign up, make a team and an event", async () => {
    await signUp(owner, "Olive Owner", "owner")
    await owner.goto("/organizer")
    await owner.getByLabel("Organizer name").fill(`Team ${run}`)
    await owner.getByRole("button", { name: "Create" }).click()
    await expect(owner.getByRole("heading", { name: "Dashboard" })).toBeVisible()
    liveId = await createEvent(owner, `Live ${run}`, now - 3_600_000, ends)
    await addType(owner, "Regular", "50000", "20", ends)
    await addType(owner, "VIP", "150000", "5", ends)
  })

  await test.step("add a promo code and a file, then publish", async () => {
    await owner.getByRole("tab", { name: "Promo codes" }).click()
    await owner.getByRole("button", { name: "Add code" }).click()
    const box = owner.getByRole("dialog")
    await box.getByLabel("Code").fill("SAVE10")
    await box.getByLabel("How much").fill("10")
    await box.getByRole("button", { name: "Add code" }).click()
    await expect(owner.getByRole("cell", { name: "SAVE10", exact: true })).toBeVisible()

    await owner.getByRole("tab", { name: "Files" }).click()
    await owner.getByLabel("Upload a file").setInputFiles({ name: "map.txt", mimeType: "text/plain", buffer: Buffer.from("Turn left at the tree.") })
    await expect(owner.getByRole("button", { name: "map.txt", exact: true })).toBeVisible()
    await owner.getByRole("button", { name: "Publish" }).click()
    await expect(owner.getByText("Published", { exact: true })).toBeVisible()
  })

  await test.step("invite someone to work at the gate", async () => {
    await owner.goto("/organizer/team")
    await owner.getByRole("button", { name: "Invite someone" }).click()
    const box = owner.getByRole("dialog")
    await box.getByLabel("Email").fill(email("gate"))
    await box.getByRole("combobox", { name: "Role" }).click()
    await owner.getByRole("option", { name: /Gate staff/ }).click()
    await box.getByRole("checkbox", { name: `Live ${run}` }).click()
    await box.getByRole("button", { name: "Send invite" }).click()
    await expect(owner.getByRole("cell", { name: email("gate") })).toBeVisible()
  })

  await test.step("buy with a promo code, after one declined payment", async () => {
    await buyer.goto(`/events/${liveId}`)
    await buyer.getByRole("button", { name: "One more Regular" }).click()
    await buyer.getByRole("button", { name: "One more VIP" }).click()
    await buyer.getByRole("button", { name: /Continue/ }).click()
    await buyer.waitForURL(/sign-in/)
    await buyer.getByRole("link", { name: "Create an account" }).click()
    await buyer.getByLabel("Name").fill("Betty Buyer")
    await buyer.getByLabel("Email").fill(email("buyer"))
    await buyer.getByLabel("Password").fill(password)
    await buyer.getByRole("button", { name: "Create account" }).click()
    await buyer.waitForURL(`**/events/${liveId}`)
    await buyer.getByRole("button", { name: "One more Regular" }).click()
    await buyer.getByRole("button", { name: "One more VIP" }).click()
    await shot(buyer, "event-phone")
    await buyer.getByRole("button", { name: /Continue/ }).click()
    await buyer.waitForURL(/checkout/)
    await buyer.getByLabel("Promo code").fill("save10")
    await buyer.getByRole("button", { name: "Use code" }).click()
    await expect(buyer.getByText("UGX 180,000").first()).toBeVisible()
    await shot(buyer, "checkout-phone")

    await buyer.getByRole("button", { name: /^Pay UGX/ }).click()
    await buyer.waitForURL(/mock-pay/)
    await buyer.getByRole("button", { name: "Decline" }).click()
    await buyer.waitForURL(/checkout/)
    await expect(buyer.getByText(/try again/i)).toBeVisible()

    await buyer.getByRole("button", { name: /^Pay UGX/ }).click()
    await buyer.waitForURL(/mock-pay/)
    await buyer.getByRole("button", { name: "Approve", exact: true }).click()
    await buyer.waitForURL(/\/orders\//)
    await expect(buyer.getByRole("heading", { name: "You're going!" })).toBeVisible()
  })

  let code = ""
  let qr: Buffer
  await test.step("see the ticket, download it and the file", async () => {
    const pdf = buyer.waitForEvent("download")
    await buyer.getByRole("button", { name: "Download PDF" }).click()
    expect((await bytes(await pdf)).subarray(0, 5).toString()).toBe("%PDF-")

    await buyer.goto("/tickets")
    const ticket = buyer.locator("li", { hasText: "Regular" }).first()
    code = (await ticket.locator("svg title").textContent())!.replace("Ticket code ", "")
    await shot(buyer, "tickets-phone")
    qr = await ticket.locator("div:has(> svg[role=img])").screenshot({ type: "jpeg", quality: 100 })

    const file = buyer.waitForEvent("download")
    await buyer.getByRole("button", { name: "map.txt" }).click()
    expect((await bytes(await file)).toString()).toBe("Turn left at the tree.")
  })

  await test.step("scan the ticket in with a camera, once", async () => {
    const camera = await openCamera(qr, info.outputPath("ticket.mjpeg"))
    const gate = await (await camera.newContext({ ...phone, baseURL: info.project.use.baseURL, permissions: ["camera"] })).newPage()
    await signUp(gate, "Gary Gate", "gate")
    await gate.goto(await linkFor(gate, "gate", "/invite"))
    await gate.getByRole("button", { name: "Join the team" }).click()
    await gate.waitForURL(/\/gate$/)
    await gate.getByRole("link", { name: `Live ${run}` }).click()
    await gate.getByRole("button", { name: "Scan with the camera" }).click()
    await expect(gate.getByText("Let them in")).toBeVisible()
    await expect(gate.getByLabel("Checked in")).toHaveText("1 of 2 in")
    await shot(gate, "gate-phone")
    await gate.getByRole("button", { name: "Stop the camera" }).click()

    await gate.getByLabel("Ticket code").fill(code)
    await gate.getByRole("button", { name: "Check", exact: true }).click()
    await expect(gate.getByText("Already used").first()).toBeVisible()
    await gate.getByLabel("Ticket code").fill("MADEUPCODE123456")
    await gate.getByRole("button", { name: "Check", exact: true }).click()
    await expect(gate.getByText("Not a real ticket")).toBeVisible()
    // Gate staff can't get into the rest.
    await gate.goto("/organizer/money")
    await gate.waitForURL(/\/gate$/)
    await camera.close()
  })

  await test.step("refund one ticket", async () => {
    await owner.goto(`/organizer/events/${liveId}?tab=orders`)
    await owner.getByRole("link", { name: /^TU-/ }).click()
    await owner.getByRole("button", { name: "Refund" }).click()
    const box = owner.getByRole("dialog")
    await box.getByRole("checkbox", { name: /Regular/ }).click()
    await box.getByLabel("Reason").fill("They can't stay late")
    await box.getByRole("button", { name: "Refund" }).click()
    await expect(owner.getByText("Partly refunded")).toBeVisible()
    await expect(owner.getByRole("cell", { name: "Refunded" })).toBeVisible()
  })

  await test.step("cancel another event and everyone gets their money back", async () => {
    const id = await createEvent(owner, `Wet ${run}`, now + 86_400_000, now + 90_000_000)
    await addType(owner, "Entry", "20000", "10")
    await owner.getByRole("button", { name: "Publish" }).click()
    await expect(owner.getByText("Published", { exact: true })).toBeVisible()

    await buyer.goto(`/events/${id}`)
    await buyer.getByRole("button", { name: "One more Entry" }).click()
    await buyer.getByRole("button", { name: /Continue/ }).click()
    await buyer.waitForURL(/checkout/)
    await buyer.getByRole("radio", { name: /phone/i }).check()
    await buyer.getByLabel("Phone number").fill("+256700123456")
    await buyer.getByRole("button", { name: /^Pay UGX/ }).click()
    await expect(buyer.getByText("Check your phone")).toBeVisible()
    await buyer.getByRole("link", { name: "Open the pretend phone" }).click()
    await buyer.getByRole("button", { name: "Approve", exact: true }).click()
    await buyer.waitForURL(/\/orders\//)

    await owner.getByRole("button", { name: "Cancel event" }).click()
    await owner.getByRole("button", { name: "Cancel the event" }).click()
    await expect(owner.getByText("Cancelled", { exact: true })).toBeVisible()
    await expect(buyer.getByText("Refunded").first()).toBeVisible()
    await buyer.goto(await linkFor(buyer, "buyer", "/orders"))
  })

  await test.step("the owner says where to send the money", async () => {
    await owner.goto("/organizer/money")
    await owner.getByRole("button", { name: "Add" }).click()
    const box = owner.getByRole("dialog")
    await box.getByLabel("Network or bank").fill("MTN")
    await box.getByLabel("Name on the account").fill("Olive Owner")
    await box.getByLabel("Phone or account number").fill("+256700000009")
    await box.getByRole("button", { name: "Save" }).click()
    await expect(owner.getByText("+256700000009")).toBeVisible()
  })

  await test.step("read and download the reports", async () => {
    await owner.goto("/organizer/reports")
    // 45,000 is left from the first event after the discount and the refund. The fee is 1%.
    await expect(owner.getByText("UGX 44,550").first()).toBeVisible()
    await shot(owner, "reports-desktop")
    for (const [label, start] of [["PDF", "%PDF-"], ["Excel", "PK"], ["CSV", ""]]) {
      const file = owner.waitForEvent("download")
      await owner.getByRole("button", { name: "Export" }).last().click()
      await owner.getByRole("menuitem", { name: label }).click()
      const content = await bytes(await file)
      expect(content.subarray(0, start.length).toString()).toBe(start)
      if (label === "CSV") expect(content.toString()).toContain(`Live ${run}`)
    }
  })

  await test.step("the admin pays the organizer once the event is over", async () => {
    await owner.waitForTimeout(Math.max(0, ends - Date.now() + 1000))
    const admin = await (await browser.newContext({ viewport: { width: 1280, height: 800 }, colorScheme: "dark" })).newPage()
    await admin.goto("/sign-in?next=/admin/money")
    await admin.getByLabel("Email").fill(process.env.ADMIN_EMAIL ?? "admin@ticketup.local")
    await admin.getByLabel("Password").fill(process.env.ADMIN_PASSWORD ?? "admin-password")
    await admin.getByRole("button", { name: "Sign in" }).click()
    const row = admin.getByRole("row", { name: `Team ${run}` }).first()
    await row.getByRole("button", { name: "Record payout" }).click()
    const box = admin.getByRole("dialog")
    await expect(box.getByText("+256700000009")).toBeVisible()
    await expect(box.getByLabel("Amount")).toHaveValue("44550")
    await box.getByLabel("Amount").fill("44551")
    await box.getByLabel("Reference").fill(`MTN-${run}`)
    await box.getByRole("button", { name: "Record payout" }).click()
    await expect(box.getByRole("alert")).toBeVisible()
    await box.getByLabel("Amount").fill("44550")
    await box.getByRole("button", { name: "Record payout" }).click()
    await expect(box).toBeHidden()
    await expect(admin.getByRole("cell", { name: `MTN-${run}` })).toBeVisible()
    await admin.goto("/admin/audit")
    await expect(admin.getByRole("cell", { name: "Payout", exact: true }).first()).toBeVisible()

    await owner.goto("/organizer/money")
    await expect(owner.getByRole("cell", { name: `MTN-${run}` })).toBeVisible()
    await expect(owner.getByText("UGX 0", { exact: true }).first()).toBeVisible()
  })
})

test("reset a forgotten password", async ({ page }) => {
  await signUp(page, "Fred Forgets", "fred")
  await page.context().clearCookies()
  await page.goto("/forgot-password")
  await page.getByLabel("Email").fill(email("fred"))
  await page.getByRole("button", { name: "Send me a link" }).click()
  await expect(page.getByText(/link is on its way/)).toBeVisible()
  await page.goto(await linkFor(page, "fred", "/reset-password"))
  await page.getByLabel("New password").fill("another-long-password")
  await page.getByRole("button", { name: "Save password" }).click()
  await page.waitForURL(/sign-in/)
  await page.getByLabel("Email").fill(email("fred"))
  await page.getByLabel("Password").fill(password)
  await page.getByRole("button", { name: "Sign in" }).click()
  await expect(page.getByRole("alert").first()).toBeVisible()
  await page.getByLabel("Password").fill("another-long-password")
  await page.getByRole("button", { name: "Sign in" }).click()
  await page.waitForURL((url) => url.pathname === "/")
})
