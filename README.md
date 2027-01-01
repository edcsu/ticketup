# TicketUp

Sell event tickets, check people in, and pay organizers. Built for East Africa: UGX by default, with KES and USD.

- **`api/`**: .NET 10, one app split into modules, with Postgres
- **`web/`**: Next.js and shadcn/ui
- **`demo/`**: fills a local copy with people, events and sales

## Try it

You need the .NET SDK 10.0.4xx, Node 22, and Docker (or your own Postgres 16).

```bash
docker compose up -d                             # Postgres

cd api                                           # API on http://localhost:5080
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/TicketUp.Web --urls http://localhost:5080

cd web && npm install && npm run dev             # web app on http://localhost:3000, in a second terminal

node demo/seed.mjs                               # demo data, in a third terminal
```

### Or start it all with Aspire

[Aspire](https://aspire.dev) starts Postgres, the API and the web app with one command. You also get a dashboard with logs, traces and numbers.

```bash
cd api
dotnet tool restore                              # gets the Aspire tool, once
dotnet aspire run                                # shows a link to the dashboard
```

- Stop the other way first. Both use ports 5080 and 3000.
- For demo data, press start next to `demo-data` on the dashboard.
- Aspire's Postgres keeps its own data, apart from the Docker Compose one.
- To use your own Postgres, set `ConnectionStrings__Database` first. Then you don't need Docker.

### Look around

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
| `Payments:Providers` | Which providers to load. `Mock` is on in Development and refuses to start in Production. See below for the real ones |
| `Payments:CallbackBaseUrl` | Where providers send callbacks. Uses `Web:BaseUrl` if you leave it out |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | Where to send logs, traces and numbers. Nothing is sent if you leave it out. Aspire sets it for you |
| `Notifications:Sms:Provider` | `Mock` (default) or `AfricasTalking` |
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

### Taking real payments

The mock is the default and needs no keys. To add a real provider:

1. List it in `Payments:Providers` and set its keys. If one is missing, the app stops and tells you which.
2. Turn on its flag on the admin feature flags page. Buyers don't see it before that.
3. Give the provider your callback address, if it asks for one.

```bash
export Payments__Providers__1=Paystack Payments__Paystack__SecretKey=sk_test_...
```

| Provider | Currencies | Settings under `Payments:<name>` | Callback |
|---|---|---|---|
| `Paystack` | KES, USD | `SecretKey` | `/webhooks/paystack` |
| `Flutterwave` | UGX, KES, USD, XOF | `SecretKey`, `WebhookHash` (this is their v3 API) | `/webhooks/flutterwave` |
| `Stripe` | UGX, KES, USD, XOF | `SecretKey`, `WebhookSecret` | `/webhooks/stripe`. Pick the `checkout.session` events |
| `Wave` | XOF | `ApiKey`, `WebhookSecret` (pick "signing secret"). `SigningSecret` if your key uses request signing, `Currency` | `/webhooks/wave` |
| `Mtn` | UGX | `Collection:SubscriptionKey`, `Collection:ApiUser`, `Collection:ApiKey`. For refunds, the same three under `Disbursement` | sent with each payment |
| `Airtel` | UGX | `ClientId`, `ClientSecret` | `/webhooks/airtel` |
| `Mpesa` | KES, whole shillings | `ConsumerKey`, `ConsumerSecret`, `ShortCode`, `PassKey`, `CallbackKey` (any long random text). `TillNumber` for a till. For refunds, `Initiator` and `SecurityCredential` | sent with each payment |

MTN, Airtel and M-Pesa use their test systems until you set `BaseUrl`. For MTN also set `TargetEnvironment`. Your provider gives you both when you go live. Production refuses test keys and test addresses.

Good to know:

- MTN's test system only takes euros, so UGX 5,000 shows up there as EUR 5000.
- Wave only works when `Web:BaseUrl` starts with `https`.
- Providers can't reach `localhost`. Without callbacks the app still checks payments by itself, but M-Pesa refunds do need them.
- Airtel, Wave and M-Pesa refunds only cover a whole payment. Part refunds go to the admin list, to be paid by hand.
- Stripe only opens accounts in some countries. Check yours at [stripe.com/global](https://stripe.com/global) first.
- Flutterwave needs part refunds switched on in its dashboard.

### Sending real texts

```bash
export Notifications__Sms__Provider=AfricasTalking \
  Notifications__Sms__AfricasTalking__Username=sandbox Notifications__Sms__AfricasTalking__ApiKey=...
```

Add `SenderId` if you have an approved one. Texts cost money, so they also need the `Notifications.Sms` flag on. The sandbox only shows texts in Africa's Talking's simulator.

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
cd web && npm run lint && npm run types
cd web && npm run e2e                            # needs both apps running. Takes about two minutes
```

`npm run e2e` clicks through everything from sign-up to payout. It needs a browser: `npx playwright install chromium`.

If you change the API, start it and run `npm run api-types` in `web/` to update the types.

## Before you go live

- **Try each payment provider on its test system first.** They have only been tested against stand-in servers so far. Take extra care with Airtel: its docs need a login, so that one follows what other published clients do.
- **Emails aren't really sent yet.** They only show on the development page. Password resets and invites need them.
- Holding money for organizers may need a licence. Check the rules where you operate.
- Cookies are protected by keys kept unencrypted in the database. Anyone who can read the database could use them, so guard it, or encrypt the keys.
- Use HTTPS. Phones won't open the camera for scanning without it.
- Run one API server for now. Rate limits and live updates aren't shared between servers yet.
- Uploaded files are checked by type and size, but not scanned for viruses.

## Credits

The look comes from [shadcn-fintech](https://github.com/abderrahimghazali/shadcn-fintech) (MIT, see `web/LICENSE-shadcn-fintech`). The idea comes from [Ticketr](https://github.com/aymanechaaba1/ticketr), and the module layout from [RiverBooks](https://github.com/ardalis/RiverBooks).
