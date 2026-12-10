# Backend operations reference

Demo data, external-service adapters, deployment steps, configuration keys and the shared-server setup. Moved verbatim from the README on 11/11/2026; the README keeps the short how-to.

## Demo data (Docker)

A password you change stays changed: the seed never resets it. The Owner gets `Demo@1234` only while still on the
bootstrap temporary password. To get every demo login back, reset the environment with `docker compose down -v`.

The demo data also holds the cooperative profile (with a logo, a cover photo and two certifications: one Valid, one
expiring within 30 days), a fictional receiving bank account (`000000000001`, made as a Bank account of the cash book and chosen as the receiving one; skipped with a message when `Payments:Provider` does not accept it, as `None` does not), the zones `DEMO-01`/`DEMO-02` (In Use) and `DEMO-03` (Discontinued), zone licenses (`DEMO-01`:
an expired license replaced by one expiring within 30 days; `DEMO-02`: a valid license and an older expired one), about 10 rafts with lanes per zone (the first five of each In Use zone with an Open cultivation cycle, the first three with cultivation logs by the zone manager), 4 job types with hourly rates (one with a rate still
to come, one Discontinued), two versions of the attendance settings, 9 employees (codes NV000001–NV000009; one Left, one without a phone number; the 3 seasonal workers have job types),
payroll headers of the last two months without lines (Finalized: a date up to the end of last month answers `MSG-LABOR-04`),
5 suppliers, 15 farming input items (codes VT001–VT015, every seed item counted in `con`) and 20 purchase receipts of the last 3 months
(16 Completed, 2 Cancelled, 2 Draft): Material lines and two seed receipts name the raft they were bought for, one line has a
fractional quantity (its amount is not a whole thousand), with a return and a return the Owner cancelled (`TH` codes). Payments to the
suppliers (`TT` codes, not linked to
receipts), one amount of money paid back and one payment cancelled feed the supplier debts (`GET /api/supplier-debts`). The Owner's
list holds a MSG-PURCHASE-01 notification for each completed receipt and a MSG-PURCHASE-04 for each transaction.
The demo data also holds 4 products (one Discontinued), 7 customer profiles (2 linked to the trader accounts, 2 the same buyer ready to merge) and
4 purchase requests of `thuonglai1`, one in each state (Awaiting response, Accepted for fewer kg with pay later, Declined, Cancelled).
An answer sends an SMS, so with an SMS sender other than Fake or None the requests stay unanswered and the seed output says so;
such a sender gets no mandatory SMS of the seed either (new purchase requests, water alerts).
`DEMO-01` and `DEMO-02` have water thresholds (pH 7.5–8.5, salinity 18–32 ‰, temperature 15–32 °C) and one water
measurement a day for the 30 days before the seed day, going round the rafts In Use of the zone, each with its temperature
and a placeholder meter photo: three readings outside the thresholds and one voided reading (a measurement is never corrected,
only voided), so the Zone Managers' inboxes hold three sets of water alerts (the demo records as the Owner, who is not told of
their own action). Phone numbers are fake
(`0900 000 0xx`).

Rafts `B1-01`, `B1-02`, `B2-01`, `B2-02` have material usage inside their Open cycles, and `B1-06`, `B2-06` a repair with no cycle, recorded by the zone's manager.
The first three rafts of each In Use zone have seeding sessions by the zone's manager: the first with a re-hung lane and its seeding marked complete (the Owner has a MSG-CYCLE-02), the second with a lane left Not seeded, the third with every lane seeded. The rafts `B1-04`, `B1-05`, `B2-04`, `B2-05` keep a cycle with no record, which can still be cancelled. Receipts with seeded lots can no longer be cancelled.
Rafts `B1-01` and `B2-01` have two harvest lots of the seed day (the second with `-2`), one lane Being harvested and one Harvested; `B1-02` has every seeded lane finished, so `quanlyvung1` has the reminder to close its cycle (MSG-CYCLE-08), and the Owner has a MSG-HARVEST-01 for each lot. Harvest settings are at their first-setup values, 50 kg per cage and 3 days. The demo lots are dated the seed day, so the daily close check leaves them for sale on the first start; three days later it warns the Zone Managers (MSG-HARVEST-05) and the day after it closes them (GFR-05).
`quanlyvung1` sells the first lot of `B1-01` in cash (`HD000001`) and ends the sale with the QR code: that lot is Published (TRACE-01) and the invoice has its QR link (sent to the fake inbox; with a real SMS sender the sale is left unfinished). `quanlyvung2` sells the first lot of `B2-01` part in cash, pay later (`HD000002`), left unfinished so that the end of the sale can be tried. Publish one lot from the Trace lot screen with `GET`/`POST /api/harvest-lots/{id}/publish-check|publish` (a Not published lot on an invoice; a Withdrawn lot, Owner only).

Dates are set relative to the day of the first seed and are not moved afterwards:
- After a few weeks the "expiring" license and certification have expired. `docker compose down -v` gives fresh dates.
- Receipt codes follow one sequence in the order they were seeded (`PN000001`…`PN000020`), not the receipt date, and so do
  payment codes (`TT000001`…) and return codes (`TH000001`…).
- The debt age and the current-month statement of a supplier move with the calendar; pass `from`/`to` to the statement.
- 
- The receipt list shows the current month by default (PURCHASE-03): pass `from`/`to` to see the older demo receipts.

### External services (development)

Email, SMS, push, OCR and file storage are adapters picked by configuration, so switching provider needs no code change.
In Development the fakes keep what they "send" in memory; read it at `GET /api/dev/sms?phoneNumber=`,
`GET /api/dev/email?to=`, `GET /api/dev/push?accountId=` (clear with `DELETE`). Every push is kept, per recipient account: app push devices
were dropped on 06/12/2026, notifications go through Zalo ZNS (`Push:Provider` = `Zns`). These endpoints answer 404 outside
Development; they are anonymous, so never expose a Development environment publicly. Local storage writes under `src/OMTS.Api/App_Data/files` (git-ignored); for Azurite set
`Storage:Provider=AzureBlob` and `Storage:AzureBlob:ConnectionString=UseDevelopmentStorage=true`.
#### Photos of farming steps: local now, cloud later (OMTS-132, 12/11/2026)

Photos of the steps (nursery, cycle plan, seeding, harvest, lane incident) go through `StepPhotoService` (1 to 3 JPEG or PNG photos per record, at most 10 MB each, a refusal is a 400 on field `Photos`), which stores every file with `IFileStorage`; nothing writes to a disk path directly. For now they stay on the API's disk:
`Storage:Provider=Local`, files under `Storage:Local:RootPath` (default `App_Data/files`; Docker keeps them in the `files` volume, so `docker compose down -v` removes them) and read through signed, expiring links served by `/api/files/local/...`. A key is `{category}/{yyyy}/{MM}/{guid}.{jpg|png}`, one category per photo table (see `FileCategories`); which cooperative and record a photo belongs to is in its database row, not in the key, so the orphan file clean-up and the read permission checks keep working.
Moving to the cloud later is configuration only: set `Storage:Provider=AzureBlob`, `Storage:AzureBlob:ConnectionString` (secret) and `Storage:AzureBlob:Container`, then copy the files of the old folder into the container under the same keys (the rows keep the keys, so no row changes). Cloudflare R2 works the same way with `Storage:Provider=R2` (S3-compatible, private bucket, pre-signed read links): see [deployment-cloudflare-r2.md](deployment-cloudflare-r2.md).

The demo seed also adds one more Accepted request of `thuonglai1` for 5 `Hàu béo` cages, harvest still open (`DemoOpenHarvestRequestStep`, found again by a fixed operation id, so a rerun adds nothing and an older database gets it on the next `seed --bootstrap --demo`). Record a new harvest lot for it with `POST /api/rafts/{raftId}/harvest-lots` on a raft with a usable lane; it asks for no pay later and moves no stock. The same step adds ten more Accepted test requests (operation ids `0d132a00-...-000000000140` to `...149`, notes `Đơn thử thu hoạch — <seed type>`): three or four each for `Hàu béo`, `Hàu sữa` and `Hàu sống loại nhỏ`, from the offline customers and `thuonglai1`, due today or tomorrow, so a harvest can be tried for every product; `DemoCycleProductStep` keeps two open demo cycles with a seeded lane farming `Hàu sống loại nhỏ`.

Fake OCR for water meter photos (WATER-01): the fake answers with
`Ocr:Fake` (default pH 7.8, salinity 25.5, temperature 28.5), unless the photo bytes contain a marker such as
`ph9.1_sal20_tmp28.5`, `conf0.6`, `at2026-10-20T08:00`, `ocr-fail` or `ocr-timeout` (used by the tests).
Payment Notification Service (API-12): interface `IPaymentNotificationService` and a fake that works in Development: it accepts every receiving bank account except the numbers of
`Payments:Fake:RejectAccounts` (default `999999999999`) and `Payments:Fake:TimeoutAccounts` (default `888888888888`, never answers).
The incoming notifications (API-13) go through `IBankNotificationParser`, the provider's adapter, which checks the signature and
reads the transfers; the fake one reads the generic format below. `POST /api/dev/payment-notifications`
(`{ invoiceCode, amount, bankReference?, content?, accountNumber?, occurredAt?, outgoing? }`, anonymous, 404 outside Development)
fires a transfer to the receiving bank account through the same rules, so a VietQR sale can be finished without a bank; send the

## Deployment

There is no System Administrator inside the cooperative app: the cooperative and its first Cooperative Owner are
created by a one-time command run on the server by the deployment operator (not reachable over HTTP).

1. Set the secrets (environment variables or the hosting secret store; `__` replaces `:` in variable names):
   `ConnectionStrings:OmtsDb`, `Jwt:SigningKey`, `Provenance:PublicBaseUrl` (the absolute URL of the web app; the API does
   not start without it), the provider keys below, and the bootstrap keys
   `Bootstrap:Cooperative:FullName`, `Bootstrap:Owner:DisplayName`, `Bootstrap:Owner:Username`,
   `Bootstrap:Owner:PhoneNumber`, `Bootstrap:Owner:Email` (optional), `Bootstrap:Owner:TemporaryPassword`.
2. Run `dotnet OMTS.Api.dll seed --bootstrap` at handover time: it applies migrations, checks the status catalog, creates
   the rows of the two fixed roles (Zone Manager `ZONE_MANAGER`, Accountant `ACCOUNTANT`; their permissions are the
   static §I.4.4 matrix, never stored) and, if no cooperative exists, the cooperative (full name only) and the
   Owner with this first password. It must be changed at first login and does not expire. At that login the Owner first
   verifies the phone number by SMS (BR-ACCOUNT-03), so `Sms:Provider` must work before the handover. Running it again creates nothing that already exists ("already initialized", exit code 0); the roles are found by
   code. Missing secrets give exit code 1 and the
   names of the missing keys. Outside Development a database where any account holds the local demo password is refused
   (exit code 1, nothing written). `--demo` also seeds the demo data of "Run with Docker" (in Development, or in Staging as
   described in [Demo on a shared server](#demo-on-a-shared-server); refused in Production and any other environment).
   An Owner who cannot log in (for example after losing the first password) is recovered with
   `dotnet OMTS.Api.dll seed --reset-owner-password`. It sets `Bootstrap:Owner:TemporaryPassword` (from configuration, never
   from the command line, so it never lands in shell history) as a new password that must be changed at first login and
   does not expire, ends every session of the Owner and writes an audit row. Set a new value first: the Owner's current
   password is refused. With several Owners, `Bootstrap:Owner:Username`
   chooses one. Without an Owner, or without a valid password, it changes nothing and exits with code 1.
3. Start the API and check `GET /health/ready`: 200 when the database, migrations, status catalog, the two fixed role
   rows (by code), cooperative and an active Owner are all in place, else 503 listing the failing checks. This is a
   post-deployment verification, **not** a platform probe: it depends on business data (locking the only Owner turns it
   503). Point App Service / Kubernetes readiness and load-balancer probes at `GET /health/db`
   (database reachable and migrated). `GET /health` is liveness only. When Redis is configured but unreachable or empty,
   `/health/ready` still answers 200 and lists `session-revocation` as Degraded.


## Configuration keys

| Area | Keys |
|---|---|
| Email (`Email:Provider` = `Smtp` or `Fake`; `Email:Smtp:Security` = `StartTls` (587), `SslOnConnect` (465) or `None`, which is refused outside Development) | `Email:Smtp:Host`, `Port`, `Security`, `Username`, `Password`, `FromAddress`, `FromName`, `TimeoutSeconds`, `Email:Fake:FailFor` |
| SMS (`Sms:Provider` = `None`, the default: nothing is sent, phone verification cannot complete and each save with mandatory SMS writes one warning; `Fake` keeps messages in the dev inbox and is set in Development only) | `Sms:Fake:FailFor` (test numbers that fail), `Sms:MandatoryTimeoutSeconds` (default 5, from 1 to 60 or the host does not start: the longest the answer of an action waits for the SMS of its mandatory notifications) |
| Push (`Push:Provider` = `None` by default, `Fake` in Development, `Zns` rings phones through Zalo, see "ZNS notifications" below) | `Push:Fake:FailFor` |
| OCR (`Ocr:Provider` unset by default: photos are not read and the values are entered by hand (MSG-WATER-01); `Gemini` reads meter photos, licence maps and raft forms with Google Gemini, see [ocr-gemini.md](ocr-gemini.md); `Ocr:Fallback=Qwen` reads a photo once more with Alibaba Cloud Qwen when the Gemini read failed, and `Qwen` can be the provider itself, see [ocr-qwen.md](ocr-qwen.md); `Fake` invents readings, so it is set in Development only and stops the host elsewhere) | `Ocr:Gemini:ApiKey` (required with Gemini, from the environment or user-secrets only), `Ocr:Gemini:BaseUrl` (https, default the Google v1beta endpoint), `Ocr:Gemini:Readers:{Meter,ZoneMap,RaftForm}:Model` / `TimeoutSeconds` / `ThinkingBudget`, `Ocr:Fallback`, `Ocr:Qwen:ApiKey` (required with the Qwen fallback or provider), `Ocr:ReadBudgetSeconds` (115), `Ocr:Scans:QueueCapacity` / `MaxConcurrent` / `ResultMinutes` / `MaxQueueWaitSeconds` (4 / 2 / 15 / 120), `Ocr:UncertainBelow` (default 0.8), `Ocr:TimeoutSeconds` (15; with Gemini it is the meter reader timeout + 2 s), `Ocr:Fake:Mode` (`Success`, `Fail`, `Timeout`), `Ocr:Fake:Ph`, `Ocr:Fake:Salinity`, `Ocr:Fake:Confidence`, `RateLimits:WaterRecognitionsPerHour` / `ZoneMapScansPerHour` / `RaftFormScansPerHour` (60 / 20 / 30) |
| Payment notifications, API-12 and API-13 (`Payments:Provider` = `None`, the default: no provider is chosen, so no receiving bank account can be accepted and the Owner gets MSG-DEBT-02, and every bank notification answers 401; `Fake` works in Development only and elsewhere acts as `None`; `PayOS` locks the receiving bank account to the account of the payOS channel, `Checkout:PayOsBankBin` + `Checkout:PayOsAccountNumber`, and refuses any other with MSG-DEBT-02; staging sets `PayOS`) | `Payments:TimeoutSeconds` (default 15; 1 to 300, anything else stops the host at startup), `Payments:Fake:RejectAccounts`, `Payments:Fake:TimeoutAccounts`, `Payments:Fake:WebhookSecret` (a secret: user-secrets or `Payments__Fake__WebhookSecret`, empty by default, which accepts no notification) |
| Trader payments of the Zalo Mini App: Checkout SDK + payOS (`api/me/invoices/{id}/checkout`, `api/me/checkouts/{id}`, webhook `POST api/integrations/payos`; decision of 21/11/2026, Mini App only, the web keeps VietQR). `Checkout:Provider` unset by default: every checkout answers MSG04 and no money is taken; `PayOS` calls payOS and Zalo and needs every key; `Fake` (Development only, the default there) makes up the payOS links, keeps the Zalo reports in memory and needs no key. The payments are recorded into the cash book Bank account of the account linked to the payOS channel (`Checkout:PayOsBankBin`, `Checkout:PayOsAccountNumber`; unset: the receiving bank account), so the Owner adds that account to the cash book; the payOS webhook URL is set to `https://<api host>/api/integrations/payos` (my.payos.vn). In Mini App Center → Checkout SDK, declare the custom payment method (its id is `ZaloCustomMethodId`). The report to Zalo goes through `Zalo:ProxyUrl` | `Checkout:Provider`, `Checkout:ZaloMiniAppId`, `Checkout:ZaloPrivateKey`, `Checkout:ZaloCustomMethodId`, `Checkout:PayOsClientId`, `Checkout:PayOsApiKey`, `Checkout:PayOsChecksumKey` (the keys and the private key are secrets: user-secrets / `Checkout__…`; on staging `CHECKOUT_PROVIDER`, `ZALO_MINI_APP_ID`, `ZALO_CHECKOUT_PRIVATE_KEY`, `ZALO_CUSTOM_METHOD_ID`, `PAYOS_CLIENT_ID`, `PAYOS_API_KEY`, `PAYOS_CHECKSUM_KEY` in `.env`), `Checkout:TimeoutSeconds` (default 15; 1 to 120, anything else stops the host), `Checkout:ReportRetrySeconds` (default 60), `Checkout:PayOsBankBin`, `Checkout:PayOsAccountNumber` (staging `PAYOS_BANK_BIN`, `PAYOS_ACCOUNT_NUMBER`), `Checkout:ReturnUrl` (payOS requires one; empty: the Mini App deeplink) |
| File storage (`Storage:Provider` = `Local`, `AzureBlob` or `R2`; `Storage:Local:SigningKey` is required outside Development; one container or folder per environment, see Background jobs) | `Storage:Local:RootPath`, `Storage:Local:SigningKey`, `Storage:AzureBlob:ConnectionString`, `Storage:AzureBlob:Container`, `Storage:R2:AccountId`, `Storage:R2:AccessKeyId`, `Storage:R2:SecretAccessKey`, `Storage:R2:Bucket`, `Storage:R2:ServiceUrl` |
| Zalo Mini App "Liên kết tài khoản" (`POST api/auth/zalo/link`, `zalo/login`, `DELETE api/me/zalo-link`; "Đăng nhập bằng Zalo" on the web, `POST api/auth/zalo/web-login`, exchanges the Social API v4 authorization code and PKCE verifier at `https://oauth.zaloapp.com/v4/access_token` with `Zalo:AppId` and the App secret, then signs in the account the Mini App linked to that Zalo user (404 ZALO_NOT_LINKED otherwise); the web callback URL must be registered on the Zalo App; a trader without an account sends `zalo/trader-requests`, which the Cooperative Owner approves or refuses at `api/trader-requests`). `Zalo:Provider` unset by default: linking answers MSG04; `Graph` calls graph.zalo.me and needs the Zalo App secret (developers.zalo.me), the host does not start without it; `Fake` (Development only) accepts `fake:<zalo user id>` access tokens and `fake:<phone number>` phone tokens. Zalo refuses user data to a caller whose IP is outside Vietnam (error -501, "IP address not inside Vietnam"; it checks the caller, not where the data is kept), so a server abroad sends the Zalo calls, and only those, through a forward proxy with a Vietnamese IP: `Zalo:ProxyUrl` = `http://<user>:<password>@<host>:<port>` or `socks5://...` (user and password percent-encoded). Empty keeps the host's default proxy settings (none unless the host sets `HTTPS_PROXY`). With `Zalo:Provider` = `Graph`, a value that is not an absolute `http`/`socks5` URL with a host (and a port, required for `socks5`) stops the host. An `http` proxy receives its login in clear text (TLS to Zalo stays end to end), so restrict the proxy to this server's IP and to `CONNECT` on port 443 of the Zalo hosts. A proxy that is down makes the Zalo endpoints answer MSG04 and nothing else | `Zalo:Provider`, `Zalo:AppSecret` (user-secrets / `Zalo__AppSecret`), `Zalo:AppId` (the Mini App's Zalo App; empty = web Zalo login answers MSG04), `Zalo:OAuthBaseUrl` (default `https://oauth.zaloapp.com/`), `Zalo:ProxyUrl` (holds the proxy password: user-secrets / `Zalo__ProxyUrl`; on the shared staging server `ZALO_PROXY_URL` in `.env`), `Zalo:TimeoutSeconds` (default 10) |
| Bootstrap (see Deployment) | `Bootstrap:Cooperative:FullName`, `Bootstrap:Owner:*` |
| Rate limits per client IP (an IPv6 client per /64) and minute | `RateLimits:CodeRequestsPerMinute` (default 10: every endpoint that sends or checks a code), `RateLimits:LoginsPerMinute` (default 30), `RateLimits:ProvenancePagesPerMinute` (default 60: the public provenance page), `RateLimits:PaymentNotificationsPerMinute` (default 600: the bank notification webhook) |
| Address and tax code lookups of the customer and supplier forms (public services, no key; only a province code or a tax code is sent; the seed step `AddressCodeBackfill` matches old province and ward names to the list and never fails the seed when the list is out of reach) | `AddressLookup:AdministrativeUnitsBaseUrl` (default https://provinces.open-api.vn/api/v2/), `AddressLookup:TaxRegistryBaseUrl` (default https://api.vietqr.io/v2/), `AddressLookup:TimeoutSeconds` (8), `AddressLookup:MaxResponseBytes`; `RateLimits:TaxLookupsPerMinute` (default 30, per signed-in account) |
| CORS: the web app and the Zalo Mini App call the API from the browser. Set their origins in every deployed environment; empty means no CORS. Development allows `http://localhost:3000` and `https://h5.zdn.vn`. | `Cors:AllowedOrigins` (array, e.g. `Cors__AllowedOrigins__0=https://<web host>`, `Cors__AllowedOrigins__1=https://h5.zdn.vn`) |
| Provenance link: the QR code of a sales invoice and its SMS (MSG-SALE-15) link to `{PublicBaseUrl}/origin/{qrToken}`, the public page of the web app. **Required** in every environment: without an absolute `http`/`https` URL the host does not start (QR codes are permanent, so a relative link is never made). Development uses `http://localhost:3000`. | `Provenance:PublicBaseUrl` (e.g. `Provenance__PublicBaseUrl=https://<web host>`) |
| Reverse proxy: X-Forwarded-For is trusted only from these addresses (and loopback), so the limits see the real client | `ForwardedHeaders:KnownProxies` (e.g. `10.0.0.4`), `ForwardedHeaders:KnownNetworks` (e.g. `10.0.0.0/24`) |
| Next.js server (BFF) in front of the API: it sends the end user's address and browser so the per-IP limits and the session list see the user, not the BFF. Off by default. Requests carrying `X-Bff-Secret` equal to the shared secret (constant-time compare) may set `X-Client-Ip` and `X-Client-User-Agent`; without a valid secret both are ignored, so an address cannot be chosen by the caller. The secret is **required, at least 32 characters, outside Development** when `Enabled` is true (the host does not start otherwise); in Development an empty secret leaves the feature inactive. The supplied address wins over `X-Forwarded-For`. | `BffClient:Enabled` (default `false`), `BffClient:SharedSecret` (a secret: user-secrets or an environment variable) |
| Refresh grace period: how long the refresh token a rotation replaced still gets an access token (see Authentication) | `Jwt:RefreshGracePeriod` (default `00:00:30`) |
| Revoked-session lookup in Redis instead of SQL on every request (see [Session revocation store](api-behaviour-reference.md#session-revocation-store-redis)). Optional: unset means SQL. Run Redis with a password, no persistence and `noeviction`; a lock done outside the application must also revoke the account's sessions | `ConnectionStrings:Redis` (a secret), `Revocation:Mode` (`Auto`, `Redis`, `Sql`), `Revocation:CommandTimeout` (default `00:00:00.250`), `Revocation:SweepInterval` (default `00:00:10`, 1 to 30 seconds) |
| Verification codes: SMS sent system-wide per 24 hours; beyond it SMS codes answer MSG-ACCOUNT-13 and a critical log entry is written (BR-ACCOUNT-09: one purpose and one number or address get at most 3 codes per hour, at least 60 seconds apart; over all purposes one number or address gets at most 10) | `Verification:DailySmsLimit` (default 500) |
| Expiry reminder of zone licenses and certifications (GFR-03, daily, business time zone UTC+7) | `Jobs:ZoneLicenseReminder:RunAt` (default `07:00`), `Jobs:ZoneLicenseReminder:CatchUpOnStart` (default `true`: a host started after the run time runs once at start) |
| Overdue water measurement reminder (GFR-04, daily, business time zone UTC+7) | `Jobs:WaterMeasurementOverdue:RunAt` (default `06:00`), `Jobs:WaterMeasurementOverdue:CatchUpOnStart` (default `true`) |
| Gates of the work-day plans: check-in of a field job needs a plan that is not cancelled, and a harvest lot, seeding session or nursery batch is recorded only from one; a plan short of people is a warning, never a block. Off = the old behaviour (a restart applies it) | `WorkPlans:RequirePlan` (env `WorkPlans__RequirePlan`, default `true`) |
| ZNS "Lời mời làm việc": the Zalo message that rings the phone of an invited employee who has an account and a phone number (the Mini App cannot push by itself; the notice in the Mini App stays). The Official Account needs a balance and the approved template (parameters `employee_name`, `plan_code`, `job`, `place`, `start_time`, `deadline`, `link`). No template id = no message and no error. The server keeps the Official Account signed in: `Zalo:Zns:RefreshToken` (secret; once) and `Zalo:Zns:AppId` start it, the server asks Zalo (`POST https://oauth.zaloapp.com/v4/oa/access_token`, header `secret_key` = `Zalo:Zns:SecretKey`, default `Zalo:AppSecret`) for a new access token about three hours before the old one runs out, and keeps every new pair in the table `ZnsCredentials`, protected with ASP.NET Data Protection (purpose `OMTS.Zns.Credentials.v1`; its key ring must outlive the server, so set `DataProtection:KeysPath` to a folder that stays, e.g. a container volume; a stored token that cannot be read is ignored and the configuration is used) (Zalo gives a new refresh token each time and the old one stops working, so after the first start the table, not the configuration, holds the refresh token; one server only). When Zalo refuses the credentials and a renewal does not help, the Owners get one notice (`ZALO_ZNS_AUTH_FAILED`) until a send works again; a refresh token Zalo rejects is forgotten and remembered by its hash, so putting a new one in the configuration is enough: it is used at the next check (every ten minutes) or send. The shape of the refresh call is written from Zalo's documentation and has not been run against Zalo: check it on the first deployment. `Zalo:Zns:AccessToken` alone is a fixed token that is never renewed (about 25 hours). The messages are queued in memory after the save and sent by a background service; a message still queued when the server stops is lost. With `Zalo:Provider` = `Fake` the message is only logged. The call goes through `Zalo:ProxyUrl` like the other Zalo calls | `Zalo:Zns:WorkInvitationTemplateId` and `Zalo:Zns:WorkOrderTemplateId` (empty = off; the second rings the person in charge when someone else locks their plan), `Zalo:Zns:MiniAppUrl` (`https://zalo.me/s/<app id>`, the base of `link`), `Zalo:Zns:RefreshToken`, `Zalo:Zns:AccessToken`, `Zalo:Zns:SecretKey` (secrets: user-secrets / `Zalo__Zns__…`), `Zalo:Zns:AppId`, `DataProtection:KeysPath`, `Zalo:Zns:BaseUrl` (default `https://business.openapi.zalo.me/`), `Zalo:Zns:OAuthBaseUrl` (default `https://oauth.zaloapp.com/`), `Zalo:Zns:TestMode` (development mode of ZNS, testers only) |
| ZNS OTP (06/12/2026): the verification codes (password recovery, phone verification, contact change) go through the approved OTP template of the same Official Account, with the code in one parameter; SMS stays the fallback when no template is set or Zalo does not take the message (no Zalo on the number, OA not ready). The daily SMS ceiling counts these codes too. Recovery still sends a code only to a verified phone | `Zalo:Zns:VerificationCodeTemplateId` (empty = codes by SMS as before), `Zalo:Zns:VerificationCodeParameter` (default `otp`) |
| ZNS origin of a purchase (10/12/2026, template 680052): the end of a sale that gives the invoice a QR code, and its Resend, tell the trader where the oysters come from, to the phone of the customer profile. It is read from the public provenance page of the invoice; with several lots it shows the first Published one. Parameters `customer_name`, `lot_code`, `product_name`, `zone_name`, `raft_code`, `seed_name`, `harvest_date`, `farming_time`, `water_status` (the last measurement before the harvest), `qr_token` (the button opens `{Provenance:PublicBaseUrl}/origin/{qr_token}`, set in the template). It is not the invoice message (SALE-06) and does not change its delivery status | `Zalo:Zns:OriginTemplateId` (empty = off) |
| ZNS notifications (10/12/2026): with `Push:Provider` = `Zns` every notification that is pushed (see "Preferences" in [api-behaviour-reference.md](api-behaviour-reference.md)) also rings the phone of the account: traders by template 679694 (`customer_name`, `customer_code`, `notification_type`, `sent_time`), staff by template 679687 (the same without `customer_code`). The Cooperative Owner has no template and gets none. `notification_type` is the Vietnamese name in `NotificationZnsLabels`. `WORK_DAY_PLAN_INVITED` and `WORK_DAY_PLAN_ORDER` are left to their own templates when those are set. Zalo refuses messages at night (22:00 to the morning, error -133); they are not sent again | `Push:Provider`, `Zalo:Zns:TraderNotificationTemplateId`, `Zalo:Zns:StaffNotificationTemplateId` (empty = off) |
| Daily close check of harvest lots (GFR-05, daily, business time zone UTC+7); the same run first stops the VietQR sales still awaiting their transfer from an earlier day | `Jobs:HarvestLotAutoClose:RunAt` (default `00:05`), `Jobs:HarvestLotAutoClose:CatchUpOnStart` (default `true`) |
| Employment end: an employee is Left from the day after the last working day (LABOR-01, daily, business time zone UTC+7) | `Jobs:EmploymentEnd:RunAt` (default `00:01`), `Jobs:EmploymentEnd:CatchUpOnStart` (default `true`) |
| Login session clean-up: sessions that expired or were revoked more than `Retention` ago, with the device key, address and browser they hold (daily, UTC+7) | `Jobs:LoginSessionCleanup:Enabled` (default `true`), `RunAt` (default `03:30`), `CatchUpOnStart` (default `false`), `Retention` (default `30.00:00:00`, at least `1.00:00:00` or the host does not start) |
| Orphan file clean-up: raft photos, license files, cover photos, certificate files, cultivation log photos, meter photos (daily, UTC+7) | `Jobs:OrphanFileCleanup:Enabled` (default `true`), `RunAt` (default `03:00`), `GracePeriod` (default `1.00:00:00`, at least `01:00:00` or the host does not start) |

## Demo on a shared server

A server several people reach runs in **Staging**. **Never use `docker-compose.yml` as the shared server:** it runs in
Development and binds `0.0.0.0:8080`, so anyone on that network can read every verification code in the anonymous dev
inbox, open Swagger and log in with the password printed in this README.

`seed --bootstrap --demo` is decided before anything is written (`DemoSeedGate`), so run it first, on the empty database,
not after a plain `seed --bootstrap`:

| Environment | Demo data | Password of the demo accounts |
|---|---|---|
| Development | always | `Demo@1234`, as in "Run with Docker"; the two keys below are ignored |
| Staging | only with `Demo:AllowOutsideDevelopment=true` | the secret `Demo:Password` |
| Production, any other name | never, whatever the configuration says | – |

`Demo:Password` comes from the secret store of that server, never from a file in the repository. `appsettings.Staging.json`
and `appsettings.Production.json` are ignored by git and left out of the image for this reason; a settings file put beside
the program by hand is still read. The password is refused when it is empty, starts or ends with whitespace, is the
well-known password in any letter case, or breaks the password rule (8 to 128 characters with a letter and a digit). A
refusal gives exit code 1 and names the key, never the value.

To set up the server:
1. Set `ASPNETCORE_ENVIRONMENT=Staging` (and not a different `DOTNET_ENVIRONMENT`: when both are set and differ, the seed
   and the API refuse to start), the secrets of "Deployment" step 1 for an **empty** database, one storage folder or
   container of its own, `Demo__AllowOutsideDevelopment=true` and `Demo__Password`. Use fake data in `Bootstrap:*`.
2. Run `dotnet OMTS.Api.dll seed --bootstrap --demo`, start the API and check `GET /health/ready`.
3. Give the password to the testers privately. The eleven logins of "Run with Docker" all use it, the Owner included, and
   land in the same branches. Put the server behind HTTPS: the image itself listens on plain HTTP.

**Which database.** The demo only runs on a database with no accounts, or on one it seeded itself: the first run writes a
`Demo.Seeded` audit row. Any other database with accounts, such as a copy of real data, one behind the migrations or a
mistaken connection string, is refused: exit code 1, nothing written, no migration applied. **Never run the demo seed on a
copy of real data: start from an empty database.** Refused too, by the demo seed and also by a plain `seed --bootstrap`
in any environment but Development: a database where any account holds `Demo@1234` (first seeded in Development, or
restored from such a copy). The message names the accounts, never a password. Starting the API does not check this, so a
copy restored onto the server and started without a seed still answers to the printed password.

**Reruns.** A rerun on the demo's own database adds only what is missing. It never touches the Owner's password, forced
change or verified phone, so `seed --reset-owner-password` stays as it was left, and the seed never changes a password it
has already set. So:
- A new `Demo:Password` changes no account: to change it, start again from an empty database.
- After a run that crashed half way, rerun with the same secret, or start from an empty database. A rerun with a rotated
  secret exits 0 and can leave two passwords: the accounts seeded before the crash stay on the old one.
- A tester who sets any account's password to `Demo@1234` makes the next seed refuse the whole server. The password rule
  does not forbid that value, and the printed password then logs in to that account: start again from an empty database.

**What stays off.** The dev inbox (`/api/dev/sms`, `/email`, `/push`) answers 404 outside Development; no setting
opens it. Swagger answers 404 too, unless `Swagger:Enabled=true` (staging `.env`: `SWAGGER_ENABLED=true`,
`SWAGGER_USERNAME`, `SWAGGER_PASSWORD` of 16+ characters, e.g. `openssl rand -hex 16`): every `/swagger` address then
asks for that HTTP Basic login first (answers `Cache-Control: no-store`), and the host refuses to start when the setting
is on without one, so after editing `.env` check `docker compose logs api`: a missing or short password stops the API,
and a rollback image that checks it too cannot replace it. The login opens the documentation only; the API still wants
its bearer token (Swagger's Authorize button). Rotate the password by changing `.env` and redeploying.

**SMS, email, push, OCR.** No real SMS or push provider exists yet, so a code cannot reach anyone on this server:
- Signing in needs no SMS: since 06/12/2026 an unverified phone blocks nothing (`nhanvien.chuaxacthuc` and staff accounts
  created on the server log in and work; a temporary password must still be changed first).
- Out of reach: trader registration, password recovery by SMS, and verifying a phone (optional). The Owner can still reset a staff password, and the forced password change of
  `nhanvien.doimk` works.
- Leave `Sms:Provider` at `None`; `Push:Provider` is `None`, or `Zns` to ring phones through Zalo (`PUSH_PROVIDER` in `.env`). `Ocr:Provider` stays unset unless a Gemini key is set ([ocr-gemini.md](ocr-gemini.md); a billed key for real photos). A code request then answers 503
  MSG-ACCOUNT-13, so nobody waits for a message that will never come.
- `Fake` is not refused for SMS, email or push: the host only logs a warning, the client is told the code was sent, and
  nobody can read it because the inbox answers 404. `Ocr:Provider=Fake` stops the host.
- `Email:Provider` defaults to `Smtp`. Without `Email:Smtp:Host` the host starts with no warning and each send fails
  (503). The demo accounts have no email address, so the demo does not need it.
- When a real SMS provider arrives, do not point it at this data as it is: the demo phone numbers (`0900 000 0xx`) are
  made up and may belong to someone.

**No real bank account or payment-service key.** This is a rule for the deployer, not a check: the code has no payment
service, so there is no key to configure, store or refuse. The seed reads only `Bootstrap:*` and `Demo:*`; the bank
numbers of its employees are placeholders in `DemoEmployeePlans`, and it stores no cooperative bank account. Never enter
a real bank account on this server, in an employee record or anywhere else. Whoever adds a payment provider also adds
the refusal to `DemoSeedGate`.

## Staging deploy (CD)

The shared staging server (a VPS in Ho Chi Minh City since 17/11/2026, `/opt/omts`, deploy user `omts-deploy`, public
URL `https://d2zray6os5wptx.cloudfront.net`) runs the API, Redis, the origin `front` and the database (`mssql`,
`COMPOSE_PROFILES=origin-front,localdb`). Being in Vietnam, it calls Zalo directly (no `Zalo:ProxyUrl`). It is
deployed by `.github/workflows/cd-staging.yml`:

1. A push to `develop` runs CI. When CI passes, CD builds the image once and pushes it to GHCR as
   `ghcr.io/thaideptrai218/omts-backend:sha-<7 chars>` (and the moving tag `staging`).
2. Over SSH it copies `deploy/staging/compose.yml` and `deploy/staging/deploy.sh` to the host and runs
   `deploy.sh <image>`: it sets `OMTS_IMAGE` in `/opt/omts/.env`, pulls, applies migrations with a plain
   `seed --bootstrap` (retried while the database starts or, on Azure SQL serverless, resumes), restarts the API and waits for
   `/health/db`. A failure, or the run being cancelled or cut off, brings back the last compose file that passed and
   the image that ran before, checks the API again, and the run turns red. Seed and API output go to
   `/opt/omts/deploy.log` on the host, not to the public Actions log.
3. A last check calls `/health/db` through CloudFront.

A CI run that is no longer the tip of `develop` (a newer push, or a re-run of an old run) deploys nothing.

- **Roll back or redeploy:** Actions → "CD staging" → Run workflow on `develop` with `tag` = an earlier
  `sha-xxxxxxx` (a commit of `develop`). An empty `tag` builds and deploys `develop` as it is. A rollback restores the
  image only: **migrations are forward-only**, so a migration the newer image applied stays.
  An image older than the `OnePhotosTable` migration **cannot run after it**: it starts and passes the health check, but every page that
  reads a photo fails, because the eleven old photo tables are gone. This also applies to the automatic rollback of a failed deploy. Back up the database right before that
  deploy, run it at a quiet hour, and to go back past it revert the migration first (`dotnet ef database update HarvestSheetWeighingClosing`, which copies the photos back) or restore the backup.
  The same holds for `OneLegalDocumentsTable` (the certifications of the cooperative and the zone licenses in one table, `LegalDocuments`): an older image fails on the cooperative profile, the zone licenses and the daily expiry reminders.
  To go back past it run `dotnet ef database update OnePhotosTable` first (it copies the certifications back) or restore the backup.
  The same holds for `LaneIncidentMaterialsIntoUsages`: an older image fails on the lane history and on recording a repair, because
  `LaneIncidentMaterials` is gone. To go back past it, first run `dotnet ef database update <the migration listed just before it>`
  (`dotnet ef migrations list`), which writes the repair materials back, or restore the backup.
  The same holds for `OneJobTypeRatesTable`: an older image fails on the job types, the rate screens and the payroll, because `PayRates` and `ShiftRates` are gone. To go back past it,
  first run `dotnet ef database update <the migration listed just before it>` (`dotnet ef migrations list`), which copies the hourly rates back, or restore the backup.
  The same holds for `OneRecordEmployeesTable`: an older image fails on the crew lists of seeding, nursery and harvest records, because `SeedingRecordEmployees`, `NurseryRecordEmployees` and `HarvestRecordEmployees` are gone. To go back past it,
  first run `dotnet ef database update <the migration listed just before it>` (`dotnet ef migrations list`), which writes the crews back, or restore the backup.
  The same holds for `OneCategoriesTable`: an older image fails on the product and supply item groups, because `ProductCategories` and `InputItemGroups` are gone. To go back
  past it, first run `dotnet ef database update <the migration listed just before it>` (`dotnet ef migrations list`), which copies the item groups back, or restore the backup.
  The same holds for `DropPushDevices`: an older image fails on session refresh, on pushed notifications, on the notification settings and on the session cleanup, because `PushDevices` is gone. To go back past it,
  first run `dotnet ef database update <the migration listed just before it>` (`dotnet ef migrations list`), which gives back an empty table (the device rows are not restored), or restore the backup.
  The same holds for `OneHarvestCagesTable`, and worse: an older image fails on the trader's weighing because `HarvestLotTraderCages` is gone, cannot save a cage (no `Side`),
  and reads the trader's cages as the cooperative's, so the kg of the sheets and lots it shows are wrong. To go back past it,
  first run `dotnet ef database update <the migration listed just before it>` (`dotnet ef migrations list`), which copies the trader's cages back, or restore the backup.
- **Configuration:** edit `deploy/staging/compose.yml` here, through a pull request. Each deploy overwrites the copy on
  the server. Secrets stay in the server's `.env` (never in the repository); the API listens on `127.0.0.1:8080` only,
  behind nginx.
- **CloudFront origin:** CloudFront adds a secret `X-Origin-Verify` header and the origin proxies to the API only the
  requests that carry it. A host with its own nginx on port 80 can do that check itself (the former EC2 host did). On
  a host whose ports 80/443 belong to another project (the Vietnamese VPS), set `COMPOSE_PROFILES=origin-front`, `ORIGIN_VERIFY_SECRET` (32+ letters and digits,
  e.g. `openssl rand -hex 32`, the same value as the CloudFront origin header) and optionally `ORIGIN_PORT` (default
  8088) in `.env`: the `front` service (nginx) then publishes that port and answers 403 without the header. Docker-
  published ports bypass ufw, so the header is the only guard of that port: rotate it in `.env` and in CloudFront
  together, then `docker compose up -d --force-recreate front`. A bad secret makes `front` exit in a loop while the
  deploy still passes (it checks the API directly): `docker compose logs front` says why.
- **Memory:** every long-running staging service has a memory cap with no extra swap (`api` 512 MB, `redis` 160 MB,
  `front` 64 MB, `mssql` 2200 MB), a raised `oom_score_adj` (500; `mssql` 300) and rotated logs (3 × 10 MB), so on a
  shared host the kernel stops OMTS before the other project and OMTS logs cannot fill the disk.
- **Database on the host (profile `localdb`):** add `localdb` to `COMPOSE_PROFILES` and set `MSSQL_SA_PASSWORD`
  (unquoted, no `$`, 3 of upper/lower/digit/symbol, e.g. `openssl rand -base64 24`); the `mssql` service (SQL Server
  2022 Express, same collation as Azure) then runs next to the API, which waits for it, and `OMTS_DB_CONNECTION` names
  `Server=mssql;Database=OMTS;...;TrustServerCertificate=True`. Its port is bound to `127.0.0.1:1433` only (reach it
  through an SSH tunnel). The container needs a 2 GB memory limit to start; `MSSQL_MEMORY_LIMIT_MB` (default 1024) is
  what SQL Server really uses. Express caps a database at 10 GB. A new database must be filled before the first
  deploy (a bacpac import, or `docker compose --profile bootstrap run --rm seed`): a plain `seed --bootstrap` applies
  the migrations and then refuses an empty database without the bootstrap secrets. The backup sets the database to
  SIMPLE recovery (only full backups are taken; a FULL-recovery log would grow until the disk is full).
- **Nightly backup (`deploy/staging/backup-db.sh`, copied by every deploy):** full `BACKUP ... WITH CHECKSUM`, gzip,
  upload to `BACKUP_S3_URI` with the `BACKUP_AWS_*` key from `.env` (values unquoted), the newest 3 kept in
  `/opt/omts/backups`. Give that key `s3:PutObject` on the prefix only; bucket versioning keeps an overwritten object,
  and lifecycle rules expire old copies and abort unfinished uploads. Run by the host cron
  (`/etc/cron.d/omts-db-backup`); a failure leaves `/opt/omts/backup.failed` (the next deploy warns about it) and the
  error in `/opt/omts/backup.log`. Restore check: gunzip, `docker cp` into any SQL Server 2022 container,
  `RESTORE VERIFYONLY ... WITH CHECKSUM`, `RESTORE FILELISTONLY` for the logical names, then
  `RESTORE DATABASE ... WITH MOVE '<data>' TO ..., MOVE '<log>' TO ...`.
- **Secrets of the `staging` environment** (repository admin; only `develop` may use them): `STAGING_SSH_HOST`,
  `STAGING_SSH_USER`, `STAGING_SSH_KEY` (a key used for deploys only) and `STAGING_SSH_KNOWN_HOSTS` (the host key line).
- The GHCR package must be public: the host pulls without logging in. GHCR makes a new package private, so the very
  first run fails at the pull (and keeps the old API): make `omts-backend` public in the package settings, then re-run
  the failed job.
