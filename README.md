# TicketUp

Sell event tickets, check people in, and pay organizers. Built for East Africa: UGX by default, with KES and USD.

- **`api/`**: .NET 10, one app split into modules, with Postgres
- **`web/`**: Next.js and shadcn/ui
- **`demo/`**: fills a local copy with people, events and sales

## Try it

You need the .NET SDK 10.0.4xx, Node 22, pnpm, and Docker (or your own Postgres 16).

```bash
docker compose up -d                             # Postgres

cd api                                           # API on http://localhost:5080
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/TicketUp.Web --urls http://localhost:5080

cd web && pnpm install && pnpm dev               # web app on http://localhost:3000, in a second terminal

node demo/seed.mjs                               # demo data, in a third terminal
```

Everyone in the demo has the password `demo-password`:

| Sign in as | To see |
|---|---|
| `sarah@demo.test` | A buyer with tickets |
| `amina@demo.test` | An organizer who owns everything at Nile Sounds |
| `brian@demo.test`, `faith@demo.test`, `moses@demo.test` | Their manager, finance and gate staff |
| `admin@ticketup.local`, password `admin-password` | The site admin |

Handy pages while developing:

- http://localhost:3000/dev/messages shows every email and text. Nothing is really sent.
- http://localhost:5080/scalar has the API docs.
- Paying opens a test page where you choose what happens: approve, decline, no answer, late, or a refund that fails.

## What's inside

| Module | What it does |
|---|---|
| Users | Accounts and sign-in (ASP.NET Identity) |
| Organizers | Organizer accounts, teams, roles and invites |
| Events | Event details, publishing and cancelling |
| Ticketing | Ticket types, holds, waiting list, orders and QR tickets |
| Promotions | Promo codes and guest lists |
| Payments | Checkout, refunds, balances and payouts |
| Documents | Event files and covers |
| CheckIn | Scanning at the gate |
| Notifications | Emails and texts |
| Reporting | Sales reports |
| FeatureFlags | Turning features on and off without a deploy |
| Auditing | Who changed what |

A few rules keep it tidy:

- Modules only talk through their `.Contracts` project, or by sending events. Tests check this.
- Each module has its own database schema and migrations. They run when the API starts.
- Events go through an outbox table in Postgres, so a crash never loses one.
- Money is stored as whole numbers in the smallest unit. Currencies are never added together.
- **MediatR stays at 12.5.0.** Newer versions need a paid licence.

## Settings

Settings live in `api/src/TicketUp.Web/appsettings.json`. Set them with environment variables in production, like `ConnectionStrings__Database`.

| Setting | What it is |
|---|---|
| `ConnectionStrings:Database` | Postgres |
| `Web:BaseUrl` | The web app's address, used in emails |
| `Admin:Email`, `Admin:Password` | The first admin, made on first start |
| `Payments:Providers` | Which providers to load. `Mock` is on in Development and refuses to start in Production |
| `Payments:FeeBasisPoints` | Your fee. 100 is 1% |
| `Storage:Provider` | `Database` (default), `S3` or `Azure` |
| `RateLimits` | Requests allowed per person, or per address when signed out |
| `TrustedProxies` | Networks allowed to say who the caller is, like `10.0.0.0/8` |

The web app has these:

| Variable | What it is |
|---|---|
| `API_URL` | Where the API is. **Set it when you build**, because Next.js fixes it into the build |
| `HOST`, `PORT` | Where to listen. The default is `localhost:3000` |
| `BEHIND_PROXY` | Set to `true` when your own proxy sits in front and sets `X-Forwarded-For` |

### Storing files somewhere else

Files go in the database unless you pick something else. Old files keep opening after you switch, as long as you keep the old settings.

RustFS, AWS S3, Cloudflare R2 and others that speak S3:

```bash
docker compose --profile s3 up -d
export Storage__Provider=S3 Storage__S3__Url=http://localhost:9000 Storage__S3__Bucket=ticketup \
  Storage__S3__AccessKey=ticketup Storage__S3__SecretKey=ticketup-secret Storage__S3__CreateBucket=true
```

Azure Blob Storage:

```bash
docker compose --profile azure up -d
export Storage__Provider=Azure Storage__Azure__ConnectionString="UseDevelopmentStorage=true" Storage__Azure__CreateContainer=true
```

## Tests

```bash
cd api && dotnet test                            # needs Postgres
cd web && pnpm lint && pnpm types
cd web && pnpm e2e                               # needs both apps running. Takes about two minutes
```

`pnpm e2e` clicks through everything from sign-up to payout. It needs a browser: `pnpm exec playwright install chromium`.

If you change the API, start it and run `pnpm api-types` in `web/` to update the types.

## Before you go live

- **Real payments aren't built yet.** Flutterwave, MTN, Airtel, M-Pesa and Stripe come next, along with real email and SMS.
- Holding money for organizers may need a licence. Check the rules where you operate.
- Cookies are protected by keys kept unencrypted in the database. Anyone who can read the database could use them, so guard it, or encrypt the keys.
- Use HTTPS. Phones won't open the camera for scanning without it.
- Run one API server for now. Rate limits and live updates aren't shared between servers yet.
- Uploaded files are checked by type and size, but not scanned for viruses.

## Credits

The look comes from [shadcn-fintech](https://github.com/abderrahimghazali/shadcn-fintech) (MIT, see `web/LICENSE-shadcn-fintech`). The idea comes from [Ticketr](https://github.com/aymanechaaba1/ticketr), and the module layout from [RiverBooks](https://github.com/ardalis/RiverBooks).
