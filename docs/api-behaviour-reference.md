# Backend behaviour reference

Detailed rules of the API modules: authentication and sessions, roles, notifications, public provenance, sales invoices, quality claims, workforce, audit log, VietQR sales and background jobs. Moved verbatim from the README on 11/11/2026; the README keeps setup and how-to only. Change notes against SRS v8 are in the Web repository `docs/SRS_DEVIATIONS.md`.

### Authentication

`POST /api/auth/login` (a phone number or a username, and the password) returns a 15-minute access token and a
refresh token (7 days web / 30 days mobile, rotated on every `POST /api/auth/refresh`); `POST /api/auth/logout`
revokes the session. Every `AuthTokens` response (login, refresh, `zalo/login`; also the `tokens` object of a password
change) has the field `refreshTokenRotated`. Normally it is `true`: `refreshToken` is a new token, and after a refresh
the old one stops working. If the client sends the token that its previous refresh just
replaced (the response was lost, or two requests carried the same token), it gets, for 30 seconds (`Jwt:RefreshGracePeriod`),
a new access token and the token it sent, echoed back with the session's current `refreshTokenExpiresAt`, and
`refreshTokenRotated` is `false`: no new refresh token is issued, the session is not rotated again, and the client keeps
the token it already holds (a web server must not write cookies for such a response). The session, the account status and
the effective grants are checked as for a rotation. Any other old token, or the replaced one after the grace period, is
replay and revokes the session. A refresh response that never arrives is not repaired: the client that kept the old token
ends the session when it uses it after the grace period and must sign in again. An access token never outlives its
session: its `exp` is the earlier of the 15-minute lifetime and the session's absolute expiry. Token validation accepts
30 seconds of clock skew, so a token can be accepted up to 30 seconds after its `exp`, and the session's absolute expiry
can be overrun by up to 30 seconds. Locking an account
revokes all its sessions in the same save, and a login that races the lock revokes the session it just stored.

**Login identifier.** A phone number or a username; an email address is never an identifier, so logging in with one fails
like any unknown identifier. A phone number logs in whether or not it is verified (the password proves who the person is);
an unverified phone then meets the phone-verification gate (`AccountStateGateFilter`, MSG-ACCOUNT-04): every business call
is refused until the phone is verified. Email is not an identifier for sign-in, password recovery or registration. See the Web repository `docs/SRS_DEVIATIONS.md` (section Đăng nhập và tài khoản).

**Devices and sessions.** `POST /api/auth/login`, `zalo/login` and `zalo/link` accept an optional `deviceId`: a random id
the browser or app install keeps, base64url, at most 128 characters; missing, empty or `unknown` means no device. The server stores only
a keyed hash of it (`DeviceKey`, derived from the signing key), never the id, and never uses it to authenticate. Sessions
without a device are never grouped. A session also records how it was opened (`AuthMethod`: `Password` or `ZaloMiniApp`) and why it
ended (`RevokeCause`: `Revoked` or `TokenReuse`). Under `/api/me`, for the caller's own account only (another account's session answers 404):

| Request | Answer |
|---|---|
| `GET sessions` | Open sessions, newest first: `id, clientType, authMethod, deviceKey, deviceName, userAgent, maskedIpAddress` (`203.0.*.*`), `signedInAt, lastActiveAt, expiresAt, isCurrent` |
| `DELETE sessions/{id}` | 204, also when the session had already ended; the current session may be ended (the next request is 401) |
| `POST sessions/revoke-others` | 200 `{ "count": n }`: every open session except the current one |
| `GET devices` | Open sessions grouped by `deviceKey` (`deviceKey, clientType, authMethod, deviceName, userAgent, maskedIpAddress, firstSignedInAt, lastActiveAt, isCurrent, sessionIds`); a session without a device is its own entry with a null `deviceKey` |
| `DELETE devices/{deviceKey}` | 204 always (idempotent): ends the caller's sessions on that device. `deviceKey` is 43 base64url characters; the route shares its prefix with `DELETE devices/{token}` (push token), which keeps any other shape |

Revoking goes through the same path as logout, so the next request of an ended session is 401 (through Redis when configured). A
password change keeps the device and sign-in method of the session it replaces. `DELETE /api/me/zalo-link` ends every `ZaloMiniApp`
session of the account, on every device, and the current session.

**Refusing a refresh.** A refused `POST /api/auth/refresh` keeps its status and problem shape (401 MSG19; 403 when the account may no
longer log in) and adds the problem extension `reason`: `expired` (the lifetime ended, or the session no longer exists),
`reuse` (a replaced token was presented again, so the session is revoked) or `revoked` (a user or an administrator ended it: logout
elsewhere, a session or device revoked, a lock, a password change). A Mini App signs in again by itself after `expired` or `reuse` only.
`POST /api/auth/zalo/login` with a `deviceId` whose newest session of that account was revoked by a user or an administrator answers
403 `ZALO_DEVICE_REVOKED`; only `POST /api/auth/zalo/link`, which creates a newer session, lets the device in again.
A session revoked for reuse does not block silent login. Sessions are deleted 30 days after they expired or were revoked
(`Jobs:LoginSessionCleanup`), and from then on a device that was signed out is no longer remembered as such.

`GET /api/me` and `GET /api/me/permissions` return the caller and their effective
zone-scoped permissions. `GET /api/me` also carries `mustChangePassword` and `phoneVerificationRequired`, the same
account state the gate behind the 403 `PASSWORD_CHANGE_REQUIRED` / MSG-ACCOUNT-04 answers uses, and stays reachable while
either is true, so the web can route onboarding without waiting for a 403. Both can be true at once; the phone step
comes first. Errors are RFC 7807 problem details whose `title` and `code` are the message code of
the SRS 27/10/2026 catalogue (`MSG-GEN-01`, `MSG-ACCOUNT-05`…) and whose `detail` is the SRS English text.   Success responses that carry a text carry its code next to it (`messageCode`,
`noticeCode`).

Dates and times are ISO 8601. A time sent without a UTC offset (`2026-10-20T08:00:00`, in JSON or a multipart field)
is Vietnam time (UTC+7), never the server's time zone or UTC; `Z` or an offset such as `+07:00` is kept. Responses always
carry the offset. Business dates (`from`/`to` filters, receipt dates) are Vietnam dates.

#### Session revocation store (Redis)

Every authenticated request checks that its session is not revoked. With Redis configured, this is a lookup of
`omts:auth:rev:s:{sessionId}` instead of a database query. The database stays the source of truth:
- A saved revocation (logout, password change or reset, lock, refresh token reuse) is written to Redis right after the
  commit, with a time to live of the access token lifetime plus one minute (about 16 minutes). Keys hold session ids only.
- Every instance also copies the sessions revoked in that window from the database every 10 seconds
  (`Revocation:SweepInterval`) and then renews the marker `omts:auth:ready` (60 seconds). A write that failed after the
  commit is repaired by the next sweep, which is started at once; a revocation can therefore reach Redis up to about 10
  seconds late when Redis was unreachable at that moment.
- A request is answered from Redis only while the marker exists. When Redis is unreachable, slow (`Revocation:CommandTimeout`,
  250 ms; three failures within 5 seconds stop all Redis calls for 10 seconds), empty after a restart or flush, or the
  marker has expired, the request is checked against the database as before: a revoked session is still refused, a valid
  one still accepted. `/health/ready` lists `session-revocation` as Degraded (still 200) in that state; it is not part of
  `/health` or `/health/db`.
- **A lock performed outside the application** (a trader account locked by a direct database change, any other script)
  **must also set `RevokedAt` on that account's `LoginSessions`**. The Redis path no longer reads the account status, so
  without it the account keeps working for up to 15 minutes (until the access token expires; a refresh is refused at
  once). Locking in the application does both in one save.
- Revocations must be saved through EF Core entities. A bulk `ExecuteUpdate` on `LoginSessions` bypasses the write after
  commit and would be seen only by the next sweep.

Configuration: `ConnectionStrings:Redis` (a secret, e.g. `redis:6379,password=...`; empty by default), `Revocation:Mode`
(`Auto`, the default: Redis when the connection string is set, otherwise the database; `Redis`: the host does not
start without the connection string; `Sql`: the database always), `Revocation:CommandTimeout`, `Revocation:SweepInterval`
(1 to 30 seconds). Without a connection string nothing changes compared with before. Run Redis without persistence and
without eviction (`maxmemory-policy noeviction`): evicting a key would silently drop a revocation until the next sweep
notices, and a restart is harmless because the sweep refills it. `docker-compose.yml` does this.

### Employee app login (LABOR-03, LABOR-06)

An employee has no account. The employee app is a second kind of caller with tables of its own (`EmployeeLoginCodes`,
`EmployeeDevices`, `EmployeeSessions`), a token of its own and an authentication scheme of its own, `EmployeeApp`.

**Login code (LABOR-03).** `POST /api/employees/{id}/login-codes` (no body): the Cooperative Owner, or a Zone Manager who maintains the
employee (a working zone among the zones of their pairs; `LABOR_WORKERS` Create). Another caller is 403 MSG-GEN-08, an unknown employee 404.
201 `{ code, expiresAt, phoneNumber, employeeName, message, messageCode }` (MSG-LABOR-08); a Left employee, or one without a phone number, is
409 MSG-LABOR-09 with `reason` `Left` or `NoPhone`. A code has 6 digits, works once, expires after 5 minutes and is cancelled by the 5th
wrong entry; a new code cancels the earlier one (a filtered unique index keeps one open code per employee, also under parallel issuers).
Only a keyed hash of it is stored (`IVerificationCodeHasher`, keyed by the row id with a key derived from `Jwt:SigningKey`), and it is never
written to the audit log (`Employee.LoginCodeIssued` holds the expiry only) or to the logs. It is shown in this answer and sent to the
issuer's own account as the notification `EMPLOYEE_LOGIN_CODE` (kept in their list, pushed unless they turn it off; its text holds the code,
as MSG-LABOR-08 asks and for those 5 minutes); it is never sent to the employee. The answer is `Cache-Control: no-store` (and `Pragma: no-cache`),
like the login and refresh answers that carry tokens. Rate limited per signed-in account, not per IP and apart from the anonymous code endpoints:
`RateLimits:EmployeeLoginCodesPerMinute` (default 60, so a Zone Manager can issue a code for a whole crew; 429 `TOO_MANY_REQUESTS`). The limiter
runs after authentication for this reason; a caller without an accepted token falls back to a per-IP bucket (and gets 401 anyway).
When the 5th wrong entry cancels the open code, one audit row `Employee.LoginCodeCancelled` is written (the expiry and the number of tries, no
code) and the account that issued the code gets a notification of type `EMPLOYEE_LOGIN_CODE` (message code MSG-LABOR-19, as the SRS has no
message of its own for it; the text names the employee and holds no code). A phone number change or an end of employment also cancels the open
codes. A per-employee limit on wrong entries across codes is not applied: a gap between wrong entries would have to skip the check of the code
to stop a guess and would also lock out a real employee typing right after an attacker's wrong entry; the audit row and the notice are the
countermeasure, and 5 tries over 10^6 codes keeps guessing hopeless.

**Login (LABOR-06).** `POST /api/employee-app/login`, anonymous, `RateLimits:EmployeeAppLoginsPerMinute` per client IP (default 30, a policy of its
own, not shared with the staff and Zalo logins; 429 `TOO_MANY_REQUESTS`); the answer is `Cache-Control: no-store`.
Body `{ phoneNumber, deviceId?, deviceSecret?, loginCode?, platform?, deviceName? }`; the phone number is normalised like every other one.
1. No employee who is Employed today has the number: 401 MSG-LABOR-18 (an unparsable number is 400 MSG-GEN-01).
2. `deviceId` and `deviceSecret` of the employee's linked device: logged in with no code (LABOR-06.1). The secret is **rotated at every such
   login**: the answer carries the new `deviceSecret`, which the app must store in place of the old one. Only one session per device stays open
   (the login ends the earlier ones). The secret the last login replaced is kept as a hash; if it comes back (an app copied to another phone, or a
   login whose answer was lost and then repeated), the device is unlinked with all its sessions, `Employee.DeviceUnlinked` is audited with the
   reason "copied", and the answer is 401 MSG-LABOR-17: a new login code is the way back. A secret older than that is just wrong (also 401 MSG-LABOR-17).
3. No `loginCode`: 401 MSG-LABOR-17 with `loginCodeRequired: true`.
4. A code that is wrong, expired, spent or cancelled: 401 MSG-LABOR-19 (all the same answer; a wrong entry counts one of the 5 tries, an
   expired code counts none). `platform` (`ios` or `android`) is checked first, 400, so a request that cannot link a device uses no try; so is
   the format: an entry that is not exactly 6 digits is 400 MSG-GEN-01 and counts no try.
5. A correct code is spent, the device linked before (if any) is unlinked with all its sessions, and this device becomes the linked one.

Answer: `{ accessToken, accessTokenExpiresAt, refreshToken, refreshTokenExpiresAt, refreshTokenRotated, employee { id, fullName, type },
deviceId, deviceSecret, qrKey, qrStepSeconds, serverTime }`. `deviceSecret` (256 random bits, stored only as a SHA-256 hash) is in the answer
that linked the device and in the answer of each code-less login (which replaces it), nowhere else: the app keeps the latest with `deviceId` to log in again without a code. A refresh does not rotate it. `qrKey` is derived from the
signing key and the device id, the same at every login of that device; the app signs its attendance QR code with it (LABOR-07, `qrStepSeconds`
60), and `serverTime` lets it keep its clock in step offline. Linking audits `Employee.DeviceLinked` with the employee as the person (GBR-02).

**Session.** The access token lasts 15 minutes. The refresh token (`POST /api/employee-app/refresh`, anonymous) lasts 30 days, sliding, 90 days
at most (`Jwt:EmployeeRefreshTokenLifetime`, `Jwt:EmployeeSessionMaxLifetime`) and follows the rules of a staff refresh token: rotated on every
refresh, the one it replaced is answered for `Jwt:RefreshGracePeriod` with `refreshTokenRotated: false`, any other old token is replay and ends
the session; a refusal is 401 MSG19 with `reason` `expired`, `reuse` or `revoked`. `POST /api/employee-app/logout` ends the current session and
keeps the device linked, so the next login on it needs no code. `PUT /api/employee-app/device/push-token` `{ pushToken, pushPermissionGranted }`
sets the push token of the caller's device (empty clears it; at most 500 characters). Every request of the employee app asks the database
whether the session is open, its device is still linked and the employee is Employed today (the day after the last working day, before the daily
job has run, already counts as Left); employee sessions are not in the Redis revocation store.

| Event | Sessions | Device |
|---|---|---|
| Logout | the current one | kept |
| A code-less login on the linked device | the earlier ones (one session per device) | kept; secret rotated |
| The replaced device secret presented again (a copy of the app) | all | unlinked (`CloneSuspected`) |
| A code entered on another device | all | unlinked (`NewDevice`) |
| The phone number of the profile changed or cleared (`PUT /api/employees/{id}`) | all; open login codes cancelled | unlinked (`PhoneChanged`) |
| End of employment: a last working day before today, or the day after it (`EmploymentEndJob`) | all; open login codes cancelled | unlinked (`EmploymentEnded`) |
| Resume | none (already unlinked) | a new code is needed |

Each unlink is one audit row `Employee.DeviceUnlinked` (the person is the caller, the employee, or the system for the job).

**Token isolation (BR-LABOR-02).** An employee token has the audience `Jwt:EmployeeAudience` (`omts-employee-app`, never equal to `Jwt:Audience`:
the host does not start otherwise), is signed with a key derived from `Jwt:SigningKey` with a label of its own, and carries `employee_id`,
`employee_session_id`, `employee_device_id` and `subject_type = Employee` but no `sub` and no `sid`. The default scheme (every plain
`[Authorize]`, so every staff endpoint) refuses it, and only the endpoints that name the scheme
(`[Authorize(AuthenticationSchemes = EmployeeAppAuthentication.Scheme)]`, today the `EmployeeAppController`) accept it and refuse a staff token. `ICurrentUser.AccountId`
is null for an employee request, `ICurrentEmployee` (employee, session, device) is null for every other one. Tests sweep every endpoint in both directions.

**Push to employees (BR-LABOR-04).** `IEmployeeNotifier` queues a push for the employee's linked device while one of its sessions is open and
the device allows notifications; it keeps nothing (no account, no list). The development inbox lists it with `GET /api/dev/push?employeeId=`.

### Roles and zone access

OMTS has three fixed roles (BR-FARM-07): Cooperative Owner, Zone Manager and Accountant, and a fourth fixed role `EMPLOYEE` with no function, with no function, the role of seasonal workers and of employees signing in to the mobile app (see Seasonal workers below). They are not created, edited or
discontinued: `GET /api/roles` lists the staff roles with their `code` (`ZONE_MANAGER`, `ACCOUNTANT`, `EMPLOYEE`) and their
permissions, the static matrix of SRS §I.4.4 in `FixedRoles`. The Owner grants a staff account zone–role pairs
(`POST /api/accounts/{id}/grants` with `role` (code) or `roleId`, and a `zoneId` or none for All zones). A pair is Effective
until it is revoked with a reason; there are no validity dates. On records with a zone a role works only in the zones of
its pairs; records with no zone (suppliers, supplier payments and debts, customers,
payroll…) follow the role only, so an Accountant pair for one zone opens them (BR-FARM-08); purchase receipts and returns are not zone-limited: the warehouse is shared, so a Zone Manager of any zone does the same as the Owner there (see Purchasing of a Zone Manager below). The rafts a Zone Manager names on
a purchase receipt line are still those of the zones of their Zone Manager pairs. A staff account without an Effective pair
cannot log in.

Selling is not the Zone Manager's (owner decision of 20/11/2026, reversing 27/10 and 02/11): `ZONE_MANAGER` holds no `SALES_ORDERS`, `SALES_INVOICES`, `SALES_RETURNS`, `CUSTOMERS`, `QUALITY_CLAIMS` or `PURCHASE_REQUESTS`. It keeps cultivation, water,
harvest (`HARVESTS`, `HARVEST_LOTS`, `HARVEST_PLANS` View), `LOT_TRACING`, `PROVENANCE`, `PURCHASE_RECEIPTS`, `SUPPLIERS`, input and product disposals, employees, work assignment and attendance. Wherever this reference below says the Zone Manager sells,
views or answers sales records (invoices, resend, sales returns, quality claims, customers, orders, purchase requests, the sale at the port), read it as Owner only (Accountant unchanged: view and export of invoices, orders and customers as listed). `GET /api/me/permissions` of a Zone Manager no
longer lists those functions. The lot trace and the reverse trace by seed lot still show the invoices that sold a lot (code, kg) to a Zone Manager but no price, amount or trader (those follow `SALES_INVOICES` View).

### Farming zones and licenses

- Zones (FARM-02): `GET /api/zones/next-code` (Owner) proposes the next code `KV01`, `KV02`… (GBR-03: the highest `KVnn` in
  use, discontinued zones included, plus one); the Owner may save another code. A Discontinued zone is read-only: its
  edit answers MSG-GEN-09 until `POST /api/zones/{id}/reactivate`.
  The water measurement point is optional. Create and edit answer `{ zone, message, messageCode }` (MSG-GEN-05).
- Zone save (`POST /api/zones`, `PUT /api/zones/{id}`, 26/11/2026): only `code` (up to 50) and `name` (up to 200) are required.
  `location` (up to 500 characters, blank is null), `area` (hectares, above 0 when sent) and the pin `latitude` + `longitude` are
  optional and still checked when sent: the pin is both numbers or none, (0, 0) and a swapped pair are refused, a pin outside
  Vietnam only warns (`COORDINATES_OUTSIDE_VIETNAM`). Once a zone has a boundary its pin belongs to the server (see below): an edit
  never moves or wipes it, whatever `latitude` and `longitude` it sends or omits. An edit of a zone without a boundary that omits
  the pin keeps the stored pin (the apps have no pin field any more); sending both numbers moves it.
- Zone boundary (PM decision 25/11/2026, warn, never block): `PUT /api/zones/{id}/boundary` (Owner, In Use zone, `rowVersion`
  as the edit) with `{ boundary, rowVersion }` saves the licensed sea area the app read from the photographed map, as RFC 7946
  GeoJSON in WGS84 (positions `[longitude, latitude]`): a `FeatureCollection` of 1 to 10 `Feature`s, each a `Polygon` of one
  ring (no holes) of 3 to 100 distinct corners, inside Vietnam; `properties` `{ name, corners }` is optional (name up to 100
  characters, one label of up to 20 per corner). The server rounds to 6 decimals, drops an altitude, closes an open ring and
  keeps the ring order; `boundary: null` clears it. A saved boundary also sets the zone `latitude` and `longitude` to its centroid
  (the centroid of all areas, each weighted by its own area, rounded to 6 decimals): the map marker and `RAFT_FAR_FROM_ZONE` follow
  it. Clearing the boundary keeps the last pin. A zone without a pin never makes a raft `RAFT_FAR_FROM_ZONE`.
  A refusal is MSG-GEN-01 naming `Boundary`, `Boundary coordinates`,
  `Boundary name` or `Boundary corners`. The answer is `{ zone, message, messageCode, warnings }`; `zone.boundary`, also in
  `GET /api/zones/{id}` and `GET /api/zones/map`, is the saved GeoJSON or null. `RAFTS_OUTSIDE_ZONE_BOUNDARY`
  (`details: { count, raftCodes }`) names the In Use rafts pinned outside the new boundary. A raft create or edit pinned more
  than 1 m outside every area answers `RAFT_OUTSIDE_ZONE_BOUNDARY` (`details: { distanceM }`, whole metres to the nearest
  edge), besides `RAFT_FAR_FROM_ZONE`.
- Licence map scan (26/11/2026, [ocr-gemini.md](ocr-gemini.md)): `POST /api/zones/{id}/boundary-scans` (Owner, zone In Use else 409
  MSG-GEN-09; multipart `photo`, JPEG/PNG, 10 MB) answers 202 `{ scanId }`; `GET /api/zones/{id}/boundary-scans/{scanId}` answers
  `{ status: Pending|Done|Failed, errorCode, reading }`. The same pair exists without a zone, for the create-zone form:
  `POST /api/zones/boundary-scans` (Owner, same photo rules, no zone check) and `GET /api/zones/boundary-scans/{scanId}`; both
  routes share the queue, the one-pending-scan-per-account rule, the 20 scans an hour, the 15-minute retention and the owner-only
  read, and a scan is found only on the route that started it (a zone-less scan on a zone route, or the reverse, is 404). Only the
  corner-coordinate tables and the info table are read, never the drawing. `reading` is `{ centralMeridian, coordinateSystem,
  location, writtenTotalAreaHa, zones: [{ name, writtenAreaHa, gridAreaHa, areaMatches, corners: [{ label, x, y, lat, lon }] }] }`:
  `location` is the "Địa điểm" row as written (trimmed, up to 300 characters) and `writtenTotalAreaHa` the "Diện tích đề nghị" row
  in hectares (above 0, up to 100 000), both null when unread and both only a prefill for the zone form; `x` (northing) and `y` (easting) are VN-2000 grid metres, null when unreadable or outside
  2.0e6…2.7e6 / 3.0e5…7.0e5; `lat`/`lon` are copied as written when the table has them; `gridAreaHa` is the shoelace area (null
  under 3 corners); `areaMatches` is |grid − written| ≤ max(2 % of written, 0.05 ha), a warning for the review and never a save
  block. The server does not convert to WGS84: the app does, and saves with `PUT …/boundary`. A scan is kept 15 minutes and only
  the account that started it reads it (anyone else, another zone or another route: 404). A full queue is 503 `OCR_BUSY`
  ("Máy chủ đang bận đọc ảnh, vui lòng thử lại sau ít phút."); over 20 scans an hour per account is 429.
- Raft form scan (26/11/2026): `POST /api/rafts/form-scans` (Owner, like creating a raft) and `GET /api/rafts/form-scans/{scanId}`
  work the same way; `reading` is `{ code, size, laneCount, location, notes, latitude, longitude }`, each a string copied as
  written (trimmed, blank as null) or null, validated by the app as for a form typed by hand. 30 scans an hour per account.
- Raft list (26/11/2026): `GET /api/rafts?zoneId&statusId&search&page&pageSize` answers `{ items, page, pageSize, total }`, rafts by
  code, newest code first (code descending, then id), `search` a part of the code, `zoneId` optional (without it every zone the
  caller may read; a zone the caller may not read is 403, an unknown one 404, a caller who reads no raft at all 403), `pageSize`
  at most 100. An item is `{ id, zoneId, code, latitude, longitude, size, laneCount, statusId, status, lengthM, widthM, areaM2,
  damagedLaneCount, outOfServiceLaneCount, currentCycle }`; `currentCycle` is `{ id, startDate }` of the raft's Open cultivation cycle
  or null, read in the same SQL statement as the page (a left join on the Open cycles, at most one per raft
  by `UX_CultivationCycles_RaftId_Open`; no query per raft). `GET /api/zones/{zoneId}/rafts?statusId` (a plain array by code) has the
  same items.
- Raft lane summary (27/11/2026): every list item (both lists above) also has `laneSummary` `{ farming, notSeeded, harvested, damaged,
  outOfService }` (integers) or null when the raft has no lane In Use. It counts the lanes In Use as the cycle progress of today shows
  them (`LaneStateReader`, the same percentages and corrections): each lane once, as `outOfService` when it was put out of service,
  else `damaged` when it is damaged, else by its state: Growing and Being harvested are `farming`, `harvested`, `notSeeded` (also every
  lane of a raft with no cycle open today). The five add up to `laneCount`, so "x/y lanes farming, z not seeded" is `farming`/sum and
  `notSeeded`. The summaries of a page are read together after the page (the rafts with their lanes, then one read each of the open
  cycles, seedings, harvest lots and progress corrections of the whole page): the number of reads does not grow with the page size.
  `GET /api/rafts/{id}` (the raft detail only, not the answer of a save) also has `currentCycle` `{ id, startDate, daysFarming,
  seedNames, laneSummary }` of the Open cycle or null: `daysFarming` counts from the start date to today (Vietnam date), both days;
  `seedNames` are the distinct seed names the cycle farms (the seed of its nursery batch, or the distinct seed items of its seeding
  records, the one with most seed first; empty while it has no seed); `laneSummary` is the same object as in the list.
- Licenses (FARM-03): a license belongs to one zone (`zoneId`) and is added, edited or replaced only while that zone is In Use (MSG-GEN-09). The expiry date is required;
  the type, holder, legal scope and the scan file are optional (on create, edit and replace). A license is Replaced from the day the license replacing it is recorded,
  whatever its dates (BR-FARM-06); a Replaced license cannot be edited or replaced again (MSG-GEN-09).
- `DELETE /api/zone-licenses/{id}?rowVersion=...` (Owner, like editing a license) answers 204 and deletes the license and its stored scan file;
  the audit log keeps a `ZoneLicense.Deleted` row with the values it had (`before`). 404 for an unknown id; 409 MSG-GEN-09 while the license is
  Replaced (the answer carries `replacementId`) or is itself the renewal of another license (the renewal chain is never cut), and while its zone is
  not In Use; 409 MSG06 for a stale `rowVersion`, 400 for a missing one. A refused delete changes nothing and removes no file.

### Water measurements: voided, never corrected (owner decision of 26/11/2026)

A water measurement is never corrected: `POST /api/water-measurements/{id}/corrections` was removed (404) and only
`POST /api/water-measurements/{id}/void` (`{ reason }`, WATER-02) remains: a wrong measurement is voided and recorded again. The
corrections already made stay in the audit log as `WaterMeasurement.Corrected` rows and are shown in the record history as before;
MSG-WATER-03 keeps its `corrected` parameter (false for every new alert) so earlier notifications still render.

### Water threshold texts are Vietnamese

The texts a user reads for a value outside its thresholds are Vietnamese, built by `WaterValueOutside.Describe()`: `{name} {value}[ unit] {cao hơn|thấp hơn} mức cho phép {limit}[ unit]`, with the limit that was crossed only (the maximum for "cao hơn", the minimum for "thấp hơn"). Names are "pH", "Độ mặn", "Nhiệt độ"; units "‰" and "°C" (none for pH); numbers have a decimal comma and no trailing zeros ("pH 14 cao hơn mức cho phép 8,5; Độ mặn 10 ‰ thấp hơn mức cho phép 18 ‰; Nhiệt độ 40 °C cao hơn mức cho phép 32 °C"). This text is `violatedValues` of the measurement (list, detail, export, audit; the web shows it after "Vượt ngưỡng:"), the `thresholdWarning` text of MSG-WATER-02 and the body of MSG-WATER-03 ("Cảnh báo nước: vùng …, bè …, đo lúc …. … Vui lòng kiểm tra nước."; title "Cảnh báo chất lượng nước"). The SMS of MSG-WATER-03 is the same without marks, and its shorter wording drops "mức cho phép" ("pH 14 cao hon 8,5"). Machine fields did not change: the `valuesOutside` items (`indicator` `PH` | `SALINITY` | `TEMPERATURE`, `value`, `unit`, `direction` `High` | `Low`, `min`, `max`) and the parameters of MSG-WATER-03 stay as they were. A measurement saved before this change keeps its earlier English `violatedValues`.

### Notifications

Every notification a module sends is kept in the list of its recipient account, whatever the preferences and even when
it could not be pushed (BR-ACCOUNT-12). Each type of `NotificationTypes.All` has a push policy and the roles it is sent
to (BR-ACCOUNT-11); a module that sends a new type registers it there, and the dispatcher refuses unregistered types.

| Type | Content | Push | Roles |
|---|---|---|---|
| `WATER_ALERT` | MSG-WATER-03 | always (mandatory) | Owner, Zone Manager |
| `WATER_ALERT_WITHDRAWN` | MSG-WATER-04 | always (mandatory) | Owner, Zone Manager |
| `WATER_MEASUREMENT_OVERDUE` | MSG-WATER-06 | unless turned off | Zone Manager; Owner when the zone has none |
| `ZONE_LICENSE_EXPIRY` | MSG-FARM-01 / MSG-FARM-02 | always (mandatory) | Owner |
| `COOPERATIVE_CERTIFICATION_EXPIRY` | MSG-FARM-01 / MSG-FARM-02 | always (mandatory) | Owner |
| `STAFF_ACCOUNT_LOCK_REMINDER` | MSG-LABOR-02 (LABOR-01.3) | never: list only | Owner |
| `EMPLOYEE_LOGIN_CODE` | MSG-LABOR-08, the login code of the employee app (LABOR-03), only to the account that issued it | unless turned off | Owner, Zone Manager |
| `EMPLOYEE_REQUEST_NEW` | MSG-LABOR-23 (LABOR-10), when an employee sends a request (leave, missed check-in or check-out) | unless turned off | Owner |
| `CULTIVATION_LOG_RECORDED` | MSG-CYCLE-04, when a cultivation log is saved, not on a correction, not to the Owner who recorded it | unless turned off | Owner |
| `CYCLE_SEEDING_COMPLETED` | MSG-CYCLE-02, when the seeding of a raft is marked complete (once per cycle), not to the Owner who marked it | unless turned off | Owner |
| `HARVEST_LOT_RECORDED` | MSG-HARVEST-01, when a harvest lot is recorded, not on a correction, not to the Owner who recorded it | unless turned off | Owner |
| `HARVEST_PLAN_HANDED_OVER` | a Zone Manager handed a harvest plan over ("Bàn giao", 24/11/2026), not to an Owner who did it; message code `MINI_APP_NOTIFICATION`; opens the plan | unless turned off | Owner |
| `PURCHASE_SHIFT_ASSIGNED` | no longer sent since 25/11/2026: only requests staffed on 24-25/11 have it (their shift was a work assignment at once); employees are invited again with `PURCHASE_SHIFT_INVITED`; message code `MINI_APP_NOTIFICATION`; opens the request | unless turned off | Employee |
| `LANE_DAMAGED` | a lane of a raft is reported damaged (12/11/2026), not to the Owner who reported it; message code `MINI_APP_NOTIFICATION` (no SRS message exists); opens the raft | unless turned off | Owner |
| `LANE_OUT_OF_SERVICE` | a lane is put out of service (12/11/2026), not to the Owner who did it; message code `MINI_APP_NOTIFICATION`; opens the raft | unless turned off | Owner |
| `LANE_PROGRESS_CHANGED` | the seeded or harvested percentage of a lane is changed by hand, `PUT /api/rafts/{raftId}/lanes/{n}/progress` (12/11/2026), not to the Owner who did it; message code `MINI_APP_NOTIFICATION`; opens the raft | unless turned off | Owner |
| `NURSERY_RECORDED` | a nursery batch (ươm giống) is started, edited, cancelled, completed or its survivors or shares corrected (12/11/2026), not to the Owner who did it; message code `MINI_APP_NOTIFICATION`; opens the batch | unless turned off | Owner |
| `HARVEST_LOT_AUTO_CLOSE_WARNING` | MSG-HARVEST-05, from the daily close check (GFR-05), once for each close date of a lot still for sale that the next check closes: to the Zone Managers of the zone (All zones too), or to the Owners when it has none | unless turned off | Owner, Zone Manager |
| `CYCLE_CLOSE_REMINDER` | MSG-CYCLE-08, once per cycle, when a harvest makes every seeded lane Harvested: to the Zone Managers of the zone (All zones too), or to the Owners when it has none, not to the Owner who recorded it | always (mandatory) | Owner, Zone Manager |
| `PURCHASE_RECEIPT_COMPLETED` | MSG-PURCHASE-01, when a receipt is completed (never for a draft), also when the Owner completed it | unless turned off | Owner |
| `PURCHASE_RECEIPT_CANCELLED_ADVANCE` | MSG-PURCHASE-08, when a cancelled receipt leaves the supplier debt below zero | unless turned off | Owner, Accountant |
| `SUPPLIER_TRANSACTION` | MSG-PURCHASE-04, for a supplier payment, money paid back or a cancelled one, also when the Owner did it | always (mandatory) | Owner |
| `CUSTOMER_PAYMENT_TRANSACTION` | MSG-DEBT-03, for a customer payment, money paid back or a cancellation saved in DEBT-02, and one notice per list of confirmations (no related record when the list holds several payments), also when the Owner did it. A cancellation of a payment found Confirmed, with no `rowVersion` sent (it may have lost a race with a confirmation), is allowed and writes a second audit row `CustomerPayment.CancelledAfterConfirm` (payment code, reason, who confirmed it and when) beside `CustomerPayment.Cancelled` | always (mandatory) | Owner |
| `PROVENANCE_WITHDRAWN` | MSG-TRACE-05, when the Owner withdraws the origin information of a lot the trader bought (TRACE-04); the row opens nothing | unless turned off | Trader |
| `WORK_DAY_PLAN_INVITED` | an employee is invited to a work-day plan (also rung by ZNS); opens the invitations in the Mini App | unless turned off | Employee |
| `WORK_DAY_PLAN_UNSUCCESSFUL` | an invitation did not succeed: the plan became full, was locked, or the answer was too late | unless turned off | Employee |
| `WORK_DAY_PLAN_CHANGED` | a plan the employee is on was cancelled, the employee was taken off, its day, time or place changed, it was locked or opened again | unless turned off | Employee |
| `WORK_DAY_PLAN_ORDER` | the plan was locked by someone other than its person in charge: "Lệnh làm việc {code}" with job, place, day and start, crew | unless turned off | Owner, Zone Manager |
| `ZALO_ZNS_AUTH_FAILED` | Zalo refused the credentials of the Official Account that sends ZNS and they could not be renewed; once until a send works again | unless turned off | Owner |
| `EMPLOYEE_ACCOUNT_CREATED_VIA_ZALO` | an employee account was made by a Zalo link ("Tài khoản nhân viên được tạo qua Zalo: {name}, SĐT {masked phone}"); opens the employee | unless turned off | Owner |
| `WORK_DAY_PLAN_STAFFING` | the staffing of a plan moved: full, short again, invitations expired, someone answered, a short plan was locked, handed out or left short | unless turned off | Owner, Zone Manager |
| `TRADER_ACCESS_REQUESTED` | a trader asked for an account from the Zalo Mini App (`POST /api/auth/zalo/trader-requests`) | unless turned off | Owner |
| `TRADER_ACCESS_APPROVED` | the Owner approved the request (`POST /api/trader-requests/{id}/approve`) | unless turned off | Trader |
| `QUALITY_CLAIM_NEW` | MSG-CLAIM-01, a new quality claim (CLAIM-01) | unless turned off | Owner |
| `SALES_RETURN_RECORDED` | MSG-CLAIM-05, a new sales return (CLAIM-03); to the Accountants, only when money is owed back, the same message goes as `CUSTOMER_MONEY_OWED_BACK` | unless turned off | Owner |
| `QUALITY_CLAIM_RESPONSE` | MSG-CLAIM-02, the Owner's response (CLAIM-02); also sent as an SMS to the phone number of the profile | unless turned off | Trader |

- Preferences (ACCOUNT-07): `GET`/`PUT /api/me/notification-preferences` list the types of the roles the account
  holds with `push` on or off (`items: [{ type, push }]`). Mandatory types are shown as always pushed and cannot be
  turned off; list-only types are not offered. `pushAllowedOnDevice` is false when no device registered by a logged-in
  session allows notifications; turning push on then still saves the choice and answers MSG-ACCOUNT-21 in `notice`.
- List (ACCOUNT-08): `GET /api/me/notifications?unreadOnly=&page=&pageSize=` (newest first, `unreadCount` of the whole
  list), `POST /api/me/notifications/{id}/read`, `POST /api/me/notifications/read-all`. A row keeps its English
  `title`/`body` and the `messageCode` with `messageParams`, a JSON object of atomic values (never an English phrase) from
  which the apps build the text in Vietnamese or English; a push carries the same code and parameters. Dates are ISO
  dates, times ISO 8601 with the Vietnam offset:

  | Code | `messageParams` |
  |---|---|
  | MSG-WATER-03 | `corrected` (bool), `zone_name`, `raft_code` (null: no raft yet, "–"), `measurement_time`, `values_outside`: `[{ indicator: PH \| SALINITY, value, unit: "‰" \| null, direction: High \| Low, min, max }]` |
  | MSG-WATER-06 | `zone_name`, `last_date` |
  | MSG-FARM-01 / MSG-FARM-02 (`ZONE_LICENSE_EXPIRY`) | `document_type` (license type code, null when none), `document_number`, `zone_codes` (list holding the license's one zone), `expiry_date`, `days` (MSG-FARM-01 only) |
  | MSG-FARM-01 / MSG-FARM-02 (`COOPERATIVE_CERTIFICATION_EXPIRY`) | `certification_name`, `certification_number` (null when none), `expiry_date`, `days` (MSG-FARM-01 only) |
  | MSG-CYCLE-02 | `raft_code`, `seeded_count`, `lane_count` (lanes In Use) |
  | MSG-CYCLE-04 | `raft_code`, `visit_date` |
  | MSG-HARVEST-05 | `lot_code`, `raft_code`, `close_date` (the day of the check that closes the lot, at its start) |
  | MSG-PURCHASE-01 | `user_name`, `receipt_code`, `supplier_name`, `line_count`, `total_amount` (whole VND: the sum of the lines, each rounded half up to the dong) |
  | MSG-PURCHASE-04 | `user_name`, `transaction_kind` (`Payment`, `PaidBack`, `PaymentCancelled`, `PaidBackCancelled`), `payment_code`, `amount`, `supplier_name`, `debt_amount` (the debt after it; below zero: paid in advance) |
  | MSG-PURCHASE-08 | `user_name`, `receipt_code`, `supplier_name`, `advance_amount` (VND paid in advance, positive) |
  | MSG-DEBT-03 | one transaction: `user_name`, `transaction_kind` (`Payment`, `PaidBack`, `PaymentCancelled`, `PaidBackCancelled`), `payment_code`, `amount`, `customer_name` (null: no customer profile), `debt_amount` (the debt after it; below zero: money owed back; null without a profile); a list of confirmations: `user_name`, `transaction_kind` = `Confirmations`, `confirmed_codes` (the first 10), `confirmed_count`, `confirmed_more_count`, `confirmed_amount`, `cancelled_codes` (the first 10), `cancelled_count`, `cancelled_more_count`, `cancelled_amount`, `amount` (both together), `debts`: `[{ customer_name, debt_amount }]` after the cancellations (the first 5), `debts_more_count`; the text names the same ("PT000001, …, PT000010 and 189 more"), so a list of 200 fits the notification row |
  | MSG-TRACE-05 | `cooperative_short_name`, `lot_code`, `invoice_codes` (list), `cooperative_phone` (null: none set up yet, the text says "the cooperative") |
- `GET /api/me/notifications/{id}/open` checks the access again (GFR-02): 403 MSG-GEN-08 when the user may no longer
  open the record (e.g. a revoked zone–role pair), 404 MSG-ACCOUNT-22 when the record was removed. A push carries the
  notification id.
- The same table keeps SMS and Zalo OA sendings to traders (`channel`, phone, delivery status Sending / Sent / Not
  sent, provider message id or error code); they are never in a list. The response to a purchase request (SALE-03) uses
  them through `ITraderMessageSender`, whose only route is SMS (`Sms:Provider`, Fake or None) until the Zalo OA templates
  are approved. The sales invoice (SALE-06, MSG-SALE-15) uses them too: `POST /api/sales-invoices/{id}/finish`
  (`{ wantsQrCode }`, once, after the save: with a Yes, TRACE-01 first publishes the lots that are Not published and have all
  their origin information, `GET /api/sales-invoices/{id}/publish-check` shows them beforehand; the QR code only when a lot is
  Published; called again it answers the current
  result and sends nothing) and `POST /api/sales-invoices/{id}/resend` (only after `finish`, not while the latest sending
  is Sending; a Sending row older than 2 minutes reads Not sent); a profile without a trader account gets a row with no
  recipient, and a walk-in customer or a profile without a phone gets a Not sent row with no phone (error code
  `NO_CUSTOMER_PROFILE` / `NO_PHONE_NUMBER`, MSG-SALE-16). The withdrawal of a lot's origin information (TRACE-04, Owner
  only: `GET /api/harvest-lots/{id}/withdraw-preview`, `POST /api/harvest-lots/{id}/withdraw` with `{ reason }`) uses them
  too: one MSG-TRACE-05 per trader of the current invoices of the lot, listing their invoices, kept with the lot as its
  record; a profile without a phone gets a Not sent row (`NO_PHONE_NUMBER`), a walk-in invoice nothing. The notices are
  sent at the same time after the save (the answer waits about one send). The answer lists each notice with its delivery
  status; a failed send undoes nothing and is marked `toCall`; `GET /api/harvest-lots/{id}/withdrawal-notices` reads the
  notices of the latest withdrawal again. There is no resend. Texts and parameters longer than their columns (2000) are
  cut / left out, as for list rows.
- Mandatory types also go out as one SMS (PM decision OMTS-216, 03/11): to the Owners among the recipients and, for the
  water alert and its withdrawal, to the Zone Managers of the zone among them. The rule is data on the type
  (`NotificationSmsRule`, `NotificationTypes.All`). The SMS shares the queue of the push: sent once, only after the save
  commits, never for a failed save, never retried, and not kept as a row. A failed or slow SMS changes nothing; a
  recipient without a verified phone number gets none and a log line. The text is the MSG text without Vietnamese marks,
  at most 160 GSM 7-bit characters; a money type (`MoneyToOwner`) carries only its name, document code and amount, so
  never a bank account number. The SMS of a list of confirmations and cancellations (`CUSTOMER_PAYMENT_TRANSACTION`,
  `MoneyToOwnerSplit`, PM answer of 12/11/2026) shows the two totals apart, "Customer payment transaction: thu 5,000,000 VND,
  huy 300,000 VND." (a part of 0 is left out); the `amount` of the push and the list stays their sum. Operational texts read as their fields do, digits included. At 160 the values, allowed
  ranges, time, expiry date and, for a new purchase request, kg and pickup date stay; in order the free text gives way to
  a short minimum (zone name or list, raft code or license type name, license number; note, customer, product), then the
  closing sentence, then the longer wording of the water alert, then the free text below its minimum. Logs hold the type
  and the account id only, never what a provider answered.

### Public provenance page

`GET /api/public/provenance/{qrToken}?lang=vi|en` (ORIGIN-01, SCR-ORIGIN-01) is what the web page `/origin/{qrToken}` of the
invoice QR code loads. It needs no login and a logged-in user gets the same answer (BR-ORIGIN-01); it is limited per client IP
(`RateLimits:ProvenancePagesPerMinute`, 429 `TOO_MANY_REQUESTS`) and sent with `Cache-Control: no-store`, so each opening shows the
current data (BR-TRACE-05: a TRACE-03 correction or a new publish shows at once). The token is the 128-bit random base64url code
SALE-05 gave the invoice (22 characters); only the exact code opens the page.

- `lang`: `vi` by default (BR-ORIGIN-02, anything but `en` is Vietnamese). The messages (`message`) and the cooperative
  introduction follow it (the Vietnamese introduction when the English one is empty); every message also carries `messageCode` and
  `messageParams` (atomic values: `cooperative_short_name`, `lot_code`, `withdrawal_date`, `cooperative_phone`). 
- 200 `{ language, status, message, messageCode, messageParams, invoice: { code, date } | null, cooperative, lots[] }`:
  - `status` `Ok`: `lots` holds the lots of the invoice that are Published or Withdrawn, in line order, each `{ lotCode, products
    (names sold from the lot on this invoice), originState, withdrawalDate, message, messageCode, messageParams, origin }`. A
    Published lot has `origin { harvestDate, raftCode, zoneName, map { latitude, longitude, source: Raft | Zone } | null,
    seedings[{ seedingDate, seedItemName }], daysOfFarming, harvestPhotoUrls[], raftPhotoUrls[] }` (signed URLs, 1 hour); a
    Withdrawn lot has `withdrawalDate` and MSG-ORIGIN-01, never the reason, and `origin: null`. Not published lots are not listed.
  - `NoLots`: no lot is Published or Withdrawn, MSG-ORIGIN-02. `Cancelled`: the cooperative block only (`invoice: null`), MSG-ORIGIN-04.
  - `cooperative` is the FARM-01 public block (BR-FARM-09): `fullName, shortName, yearEstablished, officeAddress, phoneNumber, email,
    website, socialLink, logoUrl, coverPhotoUrl, introduction, certifications[{ name, number, issuer, expiryDate, state, fileUrl }]`
    (not Expired).
- 404 MSG-ORIGIN-03 (in `lang`) for a code no invoice has, also for a link that is no code at all.
- Never in the answer (BR-ORIGIN-04, NFR-03; a test fixes the exact set of properties): the customer, prices, amounts, payments,
  debts, any kg, returns, claims, suppliers, seed lot or receipt codes, the tax code, the bank account, the withdrawal reason or any
  internal id. 

### Sales invoices

SALE-09 (`SALES_INVOICES`, zones of the caller's pairs, BR-SALE-08): the Owner, the Zone Manager of the zone and the Accountant view; the three also print and export (the Accountant holds Export on `SALES_INVOICES` since the PM answer of 12/11/2026, OMTS-224 [5.1]). Any other zone answers 403 MSG-GEN-08.

- `GET /api/sales-invoices`: newest first, paged (`page`, `pageSize` up to 100). Filters: `from`/`to` (Vietnam dates, both included; today when neither is given, only `to` is that one day, only `from` runs to today, at most 5 years, else MSG-GEN-01), `zoneId`, `customerId`, `harvestLotId`, `raftId` (a line of a lot of the raft), `statusId`, `code` (part of the code, `%`, `_`, `[` are plain text), `orderCode` (part of the code DH of the purchase request the invoice fulfils, read like `code`; a sale without a request never matches; each row has `orderCode`, null without a request), `paid` (true/false; a Cancelled invoice matches neither) and `cashCollectedByMe=true` (cash this caller collected that is Awaiting confirmation; each row then has `cashAwaitingConfirmation`). No match: 200 with an empty page and MSG-GEN-10 in `message`. A row has `code`, `invoicedAt`, `zone`, `customer` (null for a walk-in), `total`, `status`, `paymentTerm`, `isPaid` (null for a Cancelled invoice), `unpaidAmount` and `deliveryStatus`. `completedTotal` is the total of every Completed match, not of the page; `isPaid` comes from the debt allocation (BR-DEBT-05), a walk-in invoice from its own payments.
- `GET /api/sales-invoices/{id}`: the invoice with `lines`, `payments`, `sendings`, `priceCuts`, `debtEffect` (`isPaid`, `covered`, `unpaid`, `countsInCustomerDebt`, `customerDebt`) and `allowedActions` (SALE-09.1 step 3). The same fields are in the answers of `POST` create, `finish` and `resend`.
- `GET /api/sales-invoices/export` (the filters above, every page) and `GET /api/sales-invoices/{id}/print`: an `.xlsx` file for download and print, Export right in the zone of the invoice (403 MSG-GEN-08 elsewhere). Text is never a formula. An empty list is a header and a zero total. The list file holds at most 5,000 invoices (the list sheet has an `Order` column): a larger selection is 400 MSG-GEN-01 naming the field `Filters` (narrow the period or the filters) and nothing is written; at most 5,001 matches are read. The limit counts the matches before the `paid` filter narrows them.

`allowedActions`, on the rules of the SRS:

| Value | Offered to | When | Endpoint today |
|---|---|---|---|
| `Resend` | Zone Manager of the zone, Owner | not Cancelled, the sale is finished, the latest sending is not Sending | `POST /api/sales-invoices/{id}/resend` |
| `CreateReturn` | Zone Manager of the zone, Owner | not Cancelled, no sales return that is not cancelled | `POST /api/sales-invoices/{id}/sales-return` |
| `CancelReturn` | Owner | a sales return that is not cancelled | `POST /api/sales-returns/{id}/cancel` |
| `Edit` | `SALES_INVOICES` Edit in the zone (the Owner; no other role has it until it is given) | Completed, no sales return that is not cancelled | `PUT /api/sales-invoices/{id}` |
| `Correct` | `SALES_INVOICES` Edit in the zone (the Owner) | Completed, no sales return that is not cancelled | `PUT /api/sales-invoices/{id}/correction` (a price cut only) |
| `Cancel` | `SALES_INVOICES` Delete in the zone (the Owner) | Completed, no sales return that is not cancelled | `POST /api/sales-invoices/{id}/cancel` |
| `Print` | Whoever has Export in the zone | always | `GET /api/sales-invoices/{id}/print` |

The endpoints refuse exactly what this table does not offer (`SalesInvoiceAllowedActions.ChangeRefusal`): 403 MSG-GEN-08, 409 MSG-GEN-09 for a Cancelled invoice, 409 MSG-SALE-20 with a sales return. The detail also has `corrections` (kind, date, reason, total before and after, from the audit log) and `lastCorrectionKind`, `lastCorrectedAt`, `lastCorrectionReason`; a Cancelled invoice has `cancelledAt` and `cancelReason`. The statement of a customer shows the corrections, price cuts and cancellation under each invoice (BR-DEBT-04).

Every sales invoice is made from an order (DH, see Sales orders below). Who may change one is a permission of the zone of the invoice, not a role: `SALES_INVOICES` Edit for an edit and a price cut, `SALES_INVOICES` Delete for a cancellation. Only the Owner holds them (the Zone Manager has View, Create and Export) until the cooperative gives them to another role.

- `GET /api/sales-orders/{id}/invoice-draft` ("Xử lý đặt hàng", `SALES_INVOICES` Create in some zone, 409 MSG-ORDER-05 when the order is not Draft or Delivering): the invoice the order proposes; `zone` is the zone of the first lot it proposes, null without one. `lines[]` are the order lines with `orderedQuantity`, `deliveredQuantity`, `quantity` (what is still to deliver, never below 0; a line already delivered in full stays with 0 so it can be added to), the price and unit of the order line, and `suggestedLotId` (a lot recorded from a harvest plan that serves the order first, then another open lot of any zone the caller may invoice in with the product; `GET /api/harvest-lots/for-sale?salesOrderId=` lists the lots with the same order). Also `subtotal`, `orderDiscount`, `discountShare` (the order discount in proportion to the goods of this invoice, rounded half up, never more than the earlier invoices left of it), `advanceLeft`, `advanceUse` and `nextCode`. Nothing is saved.
- `POST /api/sales-invoices`: `salesOrderId` is required (400 field `Sales order`; the old request link is refused for a new invoice). The customer is the order's: `customerId` and `walkInCustomer` may be sent but must match (400 MSG-ORDER-06). The order has no zone: the invoice takes the zone of its first lot and a `zoneId` sent is ignored. A line names `harvestLotId`, `kg` (always weighed: the stock ledger counts kg), `salesOrderLineId?`, `unitId?` (the kg unit of the product when left out) and `quantity` (required for a unit other than kg; for kg it is the kg). The price is that of the order line (the unit sale price for a line outside the order); a Zone Manager who enters another price is asked MSG-SALE-10, the Owner is not. The money of a line is `quantity × unitPrice` in its unit, rounded half up; the kg ledger takes the kg and, for a unit other than kg, the amount over the kg as its price. `code?` (1–30 of `A-Za-z0-9._-`, unique regardless of case, at most 25 with VietQR), `note?`. The discount is entered (the draft proposes the share of the order discount): a Zone Manager is not asked about a discount that is within that share. The advance the customer paid on the order pays first (parts set against the invoice in the same save), then the cash, Pay later and VietQR rules apply to what is left. An order has one invoice at a time: a second create while one of the order is not cancelled is 409 MSG-ORDER-07 naming it. Every lot must be weighed and hold kg: 409 MSG-SALE-25 (no kg left, or fewer than the kg taken from a lot recorded before products) or the lot-not-weighed refusal. 201 adds `order` (`id`, `code`, `statusId`, `status`, `canFinish`) and `orderCanFinish`, both always false/absent of meaning: making the invoice completes the order (there is no Delivering step and no "Kết thúc" question; order lines show `deliveredQuantity` against `quantity`). A VietQR sale carries the order in its snapshot; when the transfer arrives it is saved whatever the order's status has become (the audit log notes an order that was ended meanwhile).
- `PUT /api/sales-invoices/{id}` (Edit; the `rowVersion` read is required, a stale one answers 409 MSG06): changes a Completed invoice like a purchase receipt: `code?`, `lines` (all of them, same fields as above), `notSoldWholeLotIds`, `discount`, `otherCharges`, `note` (left out, kept). The customer and the zone stay. The debt moves by the difference of the totals (it is never stored). A line that changed is posted again on the product ledger (the old rows reversed), an unchanged line writes nothing; a lot's "sold the whole lot" tick closes or reopens it only when the tick changed. The invoice cannot hold more of the advance of its order than it now needs: its newest parts are cut, the earlier advance is kept. The order's delivered quantities are read again (it completes when everything is delivered; it never reopens because an invoice got smaller). A total under what was paid leaves a debt below zero: 409 MSG-SALE-17 until `confirmOwedBack` is sent (the advance returned to its open order is held, not owed back). The code cannot change once a VietQR transfer paid the invoice (400 `Code`); a taken code answers 409 MSG-GEN-02. Audit: one `SalesInvoice.Corrected` event with the values before and after; the invoice is sent again (`(corrected)`).
- `GET /api/sales-invoices/next-code` offers the next code. The list takes `salesOrderId`; a row and the detail have `salesOrder` `{id, code}` (null for an invoice saved before invoices came from orders); a line has `unit` `{id, code, name, factor}`, `quantity` and `salesOrderLineId`; the detail has `note`.

SALE-07 `PUT /api/sales-invoices/{id}/correction` and SALE-08 `POST /api/sales-invoices/{id}/cancel` (`reason` and the `rowVersion` read are required; a stale version answers 409 MSG06, so two parallel changes apply once). Questions are answered by sending again the field named in `confirmationField`.

- Correction `kind` `PriceCutAfterClaim` only: `priceCutAmount` above 0 and at most the total; the lines stay, and price cuts add up (AC-08). A walk-in invoice given money back needs `customerId` (MSG-SALE-19); a price cut takes `customerId` only then, otherwise MSG-GEN-01. `kind` `DataEntryError` answers 400 with a hint: use `PUT /api/sales-invoices/{id}`.
- A walk-in invoice cannot have its total raised (MSG-SALE-21), also when the same correction attaches a profile. A debt below zero after the change answers MSG-SALE-17 until `confirmOwedBack` is sent, then notifies the Owners and the Accountants (MSG-SALE-18, type `CUSTOMER_MONEY_OWED_BACK`).
- The correction is sent again after its commit (`(corrected)`); before the end of the sale nothing is sent, the end of the sale does.
- Cancel (also taking the advance back): the Sale rows of the product ledger are reversed, the parts of the order's advance set against the invoice are removed (the advance is the order's again and is never cancelled with the invoice), a Completed order is Delivering again, and the other statuses stay. Each cash payment Awaiting confirmation is asked (MSG-SALE-23, `cashGivenBack: [{paymentId, givenBack}]`); only a Yes cancels it. A walk-in invoice with payments kept needs `customerId` (MSG-SALE-19). Only the lots this invoice closed reopen; a request it took in full is no longer Fulfilled, and every figure ignores it from its status. The trader gets MSG-SALE-22 (type `SALES_INVOICE_CANCELLED_MESSAGE`, not a sending of the invoice message) when the profile has a phone; failing to send never undoes the save (GFR-06).

Migration `20261109053538_SalesInvoiceCorrectionAndCancellation` only adds nullable columns.

- `GET /api/origin/{qrToken}` was removed (19/11/2026): it exposed the suppliers, the kg and the water measurements. The QR code of an invoice opens the provenance page `GET /api/public/provenance/{qrToken}` only.
- There is no port weighing slip apart from the lot (decision of 17/11/2026): weighing at the port is the weighing of the harvest lot, cage by cage since 24/11/2026 (see the cage weighing entry below). The trader confirms in person, and an invoice is made from an order (DH), never from a weighing. The `/api/port-weighings` and `/api/me/port-weighings` endpoints, the weighing tables and the `portWeighingId`, `cageKgs`, `cageCount`, `deliveredCages` and `weighedCages` fields were removed.
- `GET /api/me/invoices` (`page`, `pageSize` up to 100, newest first; MSG-GEN-11 in `message` when empty) and `GET /api/me/invoices/{id}`: the logged-in trader's own invoices with their lines, the money, the payments and `qrUrl`, without the staff data. Staff get 403 MSG-GEN-08; an invoice of another profile is 404.



### Sales orders (Đặt hàng, DH)

An order of goods (`DH000001`, the code can be typed, unique regardless of case) is what every sales invoice is made from. Statuses: Phiếu tạm (`Draft` 4401) → Đang giao (`Delivering` 4402) → Hoàn thành (`Completed` 4403) or Đã hủy (`Cancelled` 4404). An order has no zone (`SalesOrders.ZoneId` is null for a new order; old orders keep theirs, unused): the harvest plan decides which zones harvest for it, and `SALES_ORDERS` is cooperative-wide. The Owner saves any order; a Zone Manager (`SALES_ORDERS` View/Create/Edit) takes the buyers at the port (`source` `AtPort`) and changes and finishes every order, but never cancels one (Delete is the Owner's); the Accountant has View/Export and may add an advance (`CUSTOMER_PAYMENTS` Create).

- `GET /api/sales-orders`: paged (`page`, `pageSize` up to 100), newest code first. Filters: `search` (order code, customer code, name or phone), `statusIds` (repeat), `from`/`to` (order day), `pickupFrom`/`pickupTo`, `customerId`, `source`, `createdById`, `receivedById`; `sortBy` `code`|`orderedAt`|`pickupAt`|`total`, `sortDir`. `summary` adds up `total`, `invoiced` and `customerPaid` of the matches that are not cancelled. `GET /api/sales-orders/export` (same filters, Export right) is an `.xlsx`; `GET /api/sales-orders/{id}/print` one order as `.xlsx`.
- `GET /api/sales-orders/{id}` and `GET /api/sales-orders/by-code/{code}`: the order with `lines` (unit, quantity, price, `listPrice`, `deliveredQuantity`), `progress` per unit, `advances`, `invoices` (code, time, total, status, creator; cancelled ones too), `invoicedTotal`, `customerPaid`, `purchaseRequest`, `allowedActions` (`Edit`, `Finish`, `Cancel`, `AddAdvance`, `Process`, `PlanHarvest`, `Print`) and `rowVersion`. `GET /api/sales-orders/next-code` offers the next code without spending it.
- `POST /api/sales-orders` (201): `customerId` or `walkInCustomer: true`, `source` (`App`|`Phone`|`AtPort`), `lines[{productId, unitId, quantity, unitPrice?, priceDecidedByOwner, note?}]` (the unit is one of the units of the product; the price defaults to the list price of the unit), `discount`, `pickupAt`, `receivedById`, `note`, `code?`, `advance?`, `deduplicationKey`. A price other than the list price, or a discount, asked by a Zone Manager answers the 409 question MSG-SALE-10 (send the flag named in `confirmationField` with the same request). A repeated `deduplicationKey` returns the first order. A taken code answers 409 MSG-GEN-02 with `field` `Code`.
- `advance` `{amount, method: Cash|OtherTransfer|VietQr, cashAccountId?, bankReference?, collectedById?, paidAt?, note?}` is saved with the order and is a customer payment that names it: cash is Awaiting confirmation until the Accountant confirms it, a transfer needs its bank reference, VietQr makes a code that waits for the transfer (`advanceQr`). The total of the advances stays at most the total of the order, and a walk-in buyer pays none (400 field `Advance`). `POST /api/sales-orders/{id}/advances` adds one later (same body, 201 with the order, the advance and `qr`); `PUT /api/sales-orders/{id}` takes the same block as a new advance in the same save. The view lists every advance payment under `advances`, whatever its status.
- An advance is reserved for its order while the order is Draft or Delivering: it lowers the customer debt (the customer has paid) but no oldest-first or other allocation uses it for another invoice, and the debt screens list it apart as `reservedAdvances` ("Tiền ứng của DH…"). When the order is Completed or Cancelled what is left is general credit and the normal allocation applies. Money paid back and the limit of a payment above the debt read the debt apart from the reserved advances.
- `POST /api/sales-orders` with `purchaseRequestId` (Owner only, the profile of the request, `source` `App`): the request becomes Ordered (3206) in the same save and its trader is told (MSG-ORDER-04, the channel of the response to a request). `GET /api/sales-orders/request-draft/{requestId}` prefills the form. A request that has its order answers 409 MSG-ORDER-02 with `existingId`; a Declined, Cancelled or Fulfilled one answers 409 MSG-GEN-09; a request accepted before orders existed (not Fulfilled) can be ordered. A request placed by a trader in the Mini App (`POST /api/me/purchase-requests`) makes its own Draft order at once (customer of the request, `source` `App`, one line in the Lồng unit of the product, or in kg at the average kg per cage when it has none, priced at the sale price of the unit, "Người nhận đặt" the first active Owner) and is Ordered in the same save, so the Owner does not enter it again; the answer keeps its shape and adds `salesOrderCode`, and the trader cannot cancel an Ordered request. A product with no unit leaves the request as it was.
- `PUT /api/sales-orders/{id}`: replaces the header and the lines of a Draft or Delivering order (`rowVersion` required; lines of the same product and unit keep their id; an `advance` block adds a new advance in the same save; the answer is the saved order with `advanceQr`, as for a new order). `POST /api/sales-orders/{id}/finish` (Delivering → Completed) and `POST /api/sales-orders/{id}/cancel` (`reason` required, Owner) answer the order and `creditLeft`. Cancelling an order that has an invoice that is not cancelled answers 409 MSG-ORDER-01 (finish it instead).

### Harvest plans (KHT)

The Owner plans a harvest of the rafts of any zones (`KHT000001`, a code the user types is kept; taken in any letter case answers 409 MSG-GEN-02 with `field` `Code`). A plan has a planned time (date and time), lines (`raftId`, `laneNumbers`, `expectedCageCount?`, `note?`; the zone of a line is the zone of its raft, its product that of the raft's cultivation cycle) and may serve any open orders (one plan many orders, one order many plans). A plan has no zone of its own: the view lists `zones` and each line its `zone`. Statuses (owner decision of 24/11/2026, migration `HarvestPlanReceiveHandOverAndPurchaseStaffingWithoutWaiting`): Draft 4201, Assigned 4202 ("Giao QLV", the Zone Managers of every zone of the plan are told, MSG-PLAN-05), Received 4206 ("Đã nhận": a Zone Manager pressed "Nhận", there is no refusal), Harvesting 4203 (the first lot or the first lane left out), HandedOver 4207 ("Đã bàn giao": a Zone Manager pressed "Bàn giao" once every line has its lot or all its lanes left out), Completed 4204 (the Owner alone, only from HandedOver), Cancelled 4205 (from Draft, Assigned or Received while no lot exists). The system never completes a plan by itself: when every line is done the plan stays Harvesting until the hand-over. A Zone Manager sees only the plans handed over that have a line in its zones, and only those lines, and receives, harvests and hands over; it never makes or changes one (`HARVEST_PLANS` View only). Lots and lanes left out are accepted only while the plan is Received or Harvesting (409 MSG-GEN-09 otherwise). `allowedActions` adds `Receive` and `HandOver` (`Finish` is the Owner's "Hoàn thành", only on a HandedOver plan). A plan spanning several zones has one status: one Zone Manager of any zone of the plan receives it for all, and `HandOver` shows (to a Zone Manager that may harvest in a zone of the plan) only when every line of the whole plan, also of other zones, is done.

**Harvest photos are optional (owner decision of 26/11/2026).** `POST /api/rafts/{raftId}/harvest-lots` and the correction `PUT /api/harvest-lots/{id}` (also the Closed-cycle correction of TRACE-03.2) take 0 to 3 `photos` parts: none is saved without a photo and a correction may remove them all. The maximum of 3, the JPEG/PNG content check, 10 MB each and the part name `photos` are unchanged (400 on `Photos` otherwise). Seeding, nursery, cycle plan and lane incident photos stay 1 to 3.

**Executor of a plan (owner decision of 25/11/2026, migration `HarvestPlanExecutor`).** The plan is still made from the orders by the Owner. When he assigns it (`POST /api/harvest-plans/{id}/assign`, body `{ "rowVersion"?, "executor"? }`) he picks who harvests it: `ZoneManager` (the default, also for a body `{}` and for every plan made before the choice; the flow above) or `Owner`. Any other value is 400 MSG-GEN-01 `Executor` and nothing changes. The plan view (`HarvestPlanView`) and the list item carry `executor` (`"ZoneManager"` or `"Owner"`; a Draft shows `ZoneManager` until it is assigned); the choice is audited (`HarvestPlan.ExecutorSet`) and cannot be changed after the assignment. A plan the Owner harvests himself goes **Assigned (4202), Harvesting (4203), Completed (4204)**: there is no Received (4206) and no HandedOver (4207). Status ids are unchanged and the transition table of old no longer exists, so the code of `HarvestPlanRules` is the only place of the moves. For an Owner plan:
- `allowedActions` (for the Owner): `Edit`, `Cancel` (while no lot), `Harvest` and `SkipLane` from **Assigned** on (Assigned is ready; `POST /api/rafts/{raftId}/harvest-lots` with `harvestPlanLineId` and `skip-lanes` / `unskip-lanes` accept Assigned and Harvesting), and `Finish` ("Hoàn thành") from **Harvesting** once every line has its lot or all its lanes left out (`POST .../finish`, 409 MSG-GEN-09 before that). `Receive` and `HandOver` never appear and `POST .../receive`, `.../hand-over` answer 409 MSG-GEN-09. The first lot or lane left out moves Assigned to Harvesting; the system still never completes a plan; a Completed plan whose line is opened again (lot removed, lane put back) becomes Harvesting again.
- Zone Managers are **not notified** (no `HARVEST_PLAN_ASSIGNED`, also when a later edit adds a zone) and **cannot see or act** on it: the plan is missing (404) from `GET /api/harvest-plans`, `/{id}`, `/by-code`, `/assigned`, the staffing routes and the lane routes, and recording a lot from one of its lines with a Zone Manager token is 400 MSG-GEN-01 `Harvest plan line`. The Owner sees it in `/assigned` with its lines.

- `GET /api/harvest-plans` (filters `search` = plan, raft or order code, `statusIds`, `from`/`to`, `zoneId`, `salesOrderId`, paging), `GET /api/harvest-plans/{id}`, `/by-code/{code}`, `/next-code`, `/assigned` (Assigned and Harvesting plans with a line in the zones the caller harvests), `/eligible-rafts?zoneId=` (Owner: the rafts In Use with an Open cycle and a harvestable lane, with zone, product and lanes `Free`, `InAnotherPlan` or `Harvested`), `/order-draft/{orderId}` (Owner: pickup time and products of an order, with the cages worked out from a Lồng unit).
- `POST /api/harvest-plans`, `PUT /api/harvest-plans/{id}` (`rowVersion`, lines carry their `id`; allowed until the plan is HandedOver), `POST .../assign`, `.../receive` and `.../hand-over` (`HARVESTS` Create in a zone of the plan: a Zone Manager, the Owner too; body `{}` or `{ "rowVersion" }`; 404 for a plan with no line in the caller's zones, 409 MSG-GEN-09 for another status, and for `hand-over` also while a line is still open), `.../finish` (the Owner alone, `HandedOver` only, 403 for anyone else), `.../cancel` (`reason`). All answer `{ plan, message, messageCode }`. `hand-over` tells the Owners (type `HARVEST_PLAN_HANDED_OVER`). A lane may wait in one open plan only (409 MSG-PLAN-02); after the assignment a line with its lot or a lane left out must come back unchanged (409 MSG-PLAN-03); a plan that has started (Harvesting or HandedOver) cannot be cancelled (409 MSG-PLAN-04). The crew of a line is chosen while the plan is Draft, Assigned, Received or Harvesting.
- A line of `POST`/`PUT /api/harvest-plans` may carry `requiredPeople` and `responsibleAccountId`: the people needed and the person in charge of the line's work-day plan (an active Owner or a Zone Manager of the raft's zone, else 400 MSG-GEN-01 `Line n responsible`). Empty keeps the line's own (a new line starts with 1 person and the Zone Manager of the zone, the Owner when it has none). The person survives the confirmation. `lines[].workPlan.responsible` `{ id, name }` shows who is in charge.
- `POST /api/harvest-plans/{id}/lines/{lineId}/skip-lanes` (`laneNumbers`, `reason`; "Không thu", the Owners are told, MSG-PLAN-06) and `.../unskip-lanes` while the line has no lot.
- Nhân công of a plan (PM decision of 17/11/2026). `GET /api/harvest-plans/{id}/staffing` (`HARVEST_PLANS` View) answers `{ planId, planCode, rowVersion, canEdit, lines: [{ lineId, raftId, raftCode, zoneId, zoneCode, laneNumbers, plannedDate, canEdit, employees: [{ employeeId, code, name, assignmentId, checkedIn }] }] }` for the lines the caller sees. `PUT /api/harvest-plans/{id}/lines/{lineId}/staffing` `{ employeeIds, moveExisting?, rowVersion? }` (`WORK_ASSIGNMENTS` Create in the zone) sets the whole crew of the line in one save and answers the line: each new employee gets a work assignment (job type `Thu hoạch`, the raft of the line, the day of the plan, first period of the day) by the rules of `POST /api/workforce/assignments` (an employee on another raft that day: 409 MSG-LABOR-06 unless `moveExisting`), each employee left out loses the assignment, and one already checked in cannot be taken off (409 MSG-LABOR-07). The Owner chooses while the plan is Draft or Assigned, the Zone Manager of the zone of the line (and the Owner) while it is Assigned or Harvesting; 409 MSG-GEN-09 once it is Completed or Cancelled, after its day (`plannedDate` before today) or when no job type `Thu hoạch` is In Use. The assignments carry `harvestPlanLineId`; `GET /api/rafts/{raftId}/crew-suggestions` reads them. A plan that moves to another day moves the assignments of its lines with it (an employee who checked in stays on the old day, without the link; 409 MSG-GEN-09 when the new day has passed, is in a closed pay period or the employee has other work that day). A line taken out of the plan or moved to another raft, and a cancelled plan, remove the assignments of today or later that no one checked in on and keep the others as a record. Each change is audited as `HarvestPlan.StaffingChanged` besides the `WorkAssignment` events.
- `POST /api/rafts/{raftId}/harvest-lots` takes the form field `harvestPlanLineId`: the raft is the line's and the lot takes the `laneNumbers` and `finishedLaneNumbers` the form sends, by the rules of a lot without a plan (lanes seeded and not yet harvested; 400 MSG-GEN-01 `Lanes` / `Finished lanes`); a line that holds a lane list keeps the lot to its lanes not left out (409 MSG-PLAN-01), the lot carries `harvestPlan {id, code}` and the plan moves on; one line makes one lot (409 MSG-PLAN-03). Removing the lot opens the line again (a HandedOver or Completed plan becomes Harvesting again). A correction keeps to the lanes of the line (409 MSG-PLAN-01). `GET /api/harvest-lots/for-sale?salesOrderId=` lists the lots of the plans that serve the order first (`suggested`), each with `harvestPlanCode`. The order view lists its plans under `harvestPlans`.
- Cage weighing (owner decision of 24/11/2026, OMTS-227): every harvest trip of an order is weighed at the port cage by cage, then the weighing is completed; typing the kg of a lot is gone. `GET /api/harvest-lots/{id}/cages` (`Harvests` View, zone-scoped) answers the weighing sheet `{ lotId, lotCode, statusId, status, rowVersion, harvestedCages, estimatedKg, cages [{ id, number, productId, kg, weighedAt }], products [{ lineNumber, productId, productCode, productName, harvestedCages, weighedCages, cagesKg, weighedKg }], cagesKg, weighedKg, weighedAt, needsCompleting, canEdit }`. `POST /api/harvest-lots/{id}/cages` `{ kg, productId?, clientOperationId? }` weighs one more cage (the next number; `productId` left out is the product of the lot's only line, as a lot holds one; a `clientOperationId` already saved answers the sheet unchanged), `PUT /api/harvest-lots/{id}/cages/{cageId}` `{ kg, productId? }` corrects one and `DELETE /api/harvest-lots/{id}/cages/{cageId}` removes one (its number is not given again); each answers the sheet. They need `HarvestLots` Edit in the zone (the Owner and its Zone Managers) and a lot that is not Closed (409 MSG-GEN-09); `kg` above 0 with at most 3 decimals (400 MSG-GEN-01 `Kg`), a product of the lot (`Product`). A cage saved changes neither the lot's kg nor the ledger: `needsCompleting` tells that the cages differ from the last completed weighing. `POST /api/harvest-lots/{id}/weigh` `{ rowVersion, weighedAt? }` completes the weighing ("Hoàn tất"): the kg of each product line is the sum of its cages (of the lot, the sum of every cage when it has no lines), with the rest of the weighing entry below; 400 MSG-GEN-01 names `Cages` (none weighed), `Line {n} cages` (a line with no cage) and `Cage {number} product` (a cage whose product is no longer on the lot). The body `lines` / `weighedKg` of the typed weighing is gone.
- Trader weighing and agreement (owner decision of 24/11/2026, OMTS-227): the trader of a lot weighs every cage beside the cooperative and agrees to the weighing before the lot is invoiced. The trader of a lot is the one trader account among the customers of the orders (not Cancelled) its harvest plan serves; a lot outside a plan, of walk-in orders only, or of orders of several traders has none and needs no agreement. The weighing sheet (both `GET /api/harvest-lots/{id}/cages` and the trader's) adds `orderCodes`, `traderName` (null: no trader), `traderCages [{ id, number, kg, weighedAt }]`, `traderCagesKg`, `agreement { agreedAt, agreedKg }` (null when none, or when the weighing was completed again since with another kg or time), `needsAgreement` and `canAgree` (trader only: completed, nothing waiting for completing again, not agreed, lot not Closed); the two cage lists are compared by position. Trader routes (`[RequireTrader]`, another lot answers 404): `GET /api/me/weighings?page&pageSize` (`Paged` of `{ lotId, lotCode, harvestedAt, orderCodes, productName, cageCount, cagesKg, traderCageCount, traderCagesKg, weighedKg, weighedAt, statusId, status, agreed, needsAgreement }`, latest harvest first), `GET /api/me/weighings/{lotId}`, `POST /api/me/weighings/{lotId}/cages` `{ kg, clientOperationId? }`, `PUT …/cages/{cageId}` `{ kg }`, `DELETE …/cages/{cageId}` (400 MSG-GEN-01 `Kg`; 409 MSG-GEN-09 once the lot is Closed) and `POST /api/me/weighings/{lotId}/agree` `{ rowVersion }`: the agreement is to the cooperative's weighed kg whatever the trader's cages say; 409 MSG-GEN-09 while not completed or a cage waits for completing again, MSG06 on a stale version, and agreeing again to the same weighing answers the sheet unchanged. Creating an invoice, or adding a lot to one, with a lot whose trader has not agreed answers 409 MSG-GEN-09 with `reasonCode` `WEIGHING_NOT_AGREED` and `lotCode`.
- Harvest lot weighing and close ledger (PM decisions of 17/11/2026). A new lot is `AwaitingWeighing` (2904, "Chờ cân"): not for sale, no rows on the product ledger, no automatic close; it can still be corrected or removed. `POST /api/harvest-lots/{id}/weigh` `{ rowVersion, weighedAt?, lines: [{ lineNumber, weighedKg }], weighedKg? }` (`HarvestLots` Edit in the zone: the Owner and the Zone Managers of it) takes one weighed kg per product line (above 0, at most 3 decimals; a lot with no lines takes `weighedKg`), moves the lot to Open, writes the Harvest rows at the weighed kg, and answers `{ lot, message, messageCode }`; on an Open or Reopened lot it weighs again (the Harvest rows are undone and written again, nothing else on the ledger changes). `weighedAt` defaults to now, is not before the harvest and not in the future. The lot view adds `weighedKg`, `weighedAt`, `weighedByName`, `canWeigh`, `canReopen` and `weighedKg` on each product line; the figures (remaining, difference) count from `weighedKg ?? estimatedKg`, and the days before automatic close from `reopenedOn ?? weighedOn ?? harvestDate`. A weighed lot's product lines cannot be corrected (400 MSG-GEN-01 on `Product lines`): the kg change by weighing again. Every close (by hand, sold whole lot, time limit, sales return) writes a `LotClose` ledger row per product with what is left of it on the lot (none when 0); every reopen undoes those rows. `POST /api/harvest-lots/{id}/reopen` `{ rowVersion, reason }` (same access) reopens a lot closed Unsold, Spoiled, by the time limit or with nothing left; a lot closed by an invoice reopens only through it (409 MSG-GEN-09). `GET /api/harvest-lots` (`Harvests` View, zone-scoped) lists every lot: `from`, `to`, `zoneId`, `raftId`, `productId`, `statusId`, `weighed`, `closeReason`, `hasPlan`, `search` (lot or plan code), `page`, `pageSize`, `sort` (`code` default, `harvestedAt`, `remainingKg`), `sortDir` (`desc` default); it answers `{ items, total, page, pageSize, totals }` with `products`, `figures`, `harvestPlan` and `recordedByName` on each item. `GET /api/harvest-lots/{id}/movements` lists the ledger rows of the lot, oldest first (kinds Harvest, Sale, Disposal, Return, Reversal, LotClose); a Sale row has `salesOrderCode` (the order of its invoice). The lot view adds `references { seedLots [{ receiptId, receiptCode, lineNumber, seedLotCode, itemCode, itemName }], nurseryBatch {id, code}?, salesOrders [{id, code}] (the orders its harvest plan serves), closedByInvoice {id, code}? }` and `productStocks [{ productId, productCode, productName, harvestedKg, soldKg, remainingKg, returnedKg }]` (the ledger of the lot per product, in line order). The migration treats every lot there is as weighed (`weighedKg = estimatedKg`) and writes LotClose rows for the Closed lots that still have kg on the ledger.
- A purchase request from the Mini App makes its Draft order at once and stays `AwaitingResponse` (the Owner still accepts or declines it); the trader cancelling it cancels the Draft order too. A request for a product whose unit has no price is refused with 400 MSG-GEN-01 on `Product`. A cancelled sales invoice sends its order back to Draft when no other invoice of the order stands, else to Delivering (from Completed).

### Employee scope of a Zone Manager (owner decision of 24/11/2026)

An account whose access is limited to some zones (a Zone Manager, or an Accountant granted a zone) sees only the employees who have at least one working zone among the zones of its `LABOR_WORKERS` View grants; the Owner and a caller granted all zones see everyone. The filter is in the query (`EmployeeSearchFilter.VisibleZoneIds`), not after loading: `GET /api/employees` (list, search, `total`, export), `GET /api/employees/{id}` (404 for an employee out of scope; `PUT`, `end-employment`, `resume`, `working-zones` answer 404 too), `GET /api/workforce/leave-requests` (only the requests of employees working in the caller's `WORK_ASSIGNMENTS` zones), and the employees offered to staff a purchase request (`GET /api/purchase-requests/staffing-employees`, `GET /api/work-plans/{id}/employees`; choosing one outside the scope answers 400 field `Employee`). `GET /api/workforce/lookups` and the staff attendance list already followed the working zones. An employee of several zones is seen through the zone in scope, and the view shows only the working zones the caller sees (`workingZones`); the Owner sees all. A Zone Manager can no longer add its zone to an employee it does not see (`POST /api/employees/{id}/working-zones`: 404): the Owner, or a caller granted all zones, brings an employee into a zone. Not changed: the crew validation of a nursery, seeding or harvest record (`Crew` field) still accepts any employee of the cooperative who still works here; the screens offer only the in-scope ones.

### Work-day plans (Kế hoạch ngày làm, KNL, owner decision of 28/11/2026)

`api/work-day-plans`: the people who do one kind of field work in one place on one day. One plan per kind: `Harvest` (Thu hoạch, one raft, made only with a line of a harvest plan), `Nursery` (Ươm, one zone, optionally the Nursing batch of a care day) and `Seeding` (Thả giống, one raft). The kind decides the job type and so the shift rate: a plan stores `jobTypeId` when it is made, the job type In Use whose `planKind` is the kind of the plan (409 MSG-GEN-09, `reasonCode` `JOB_TYPE_MISSING`, when there is none; a plan of a harvest plan line is still made and staffing answers MSG-GEN-09 until there is one; the plan made for a purchase request stores none). A job type is read as field work by its `planKind`, never by its name, so renaming one changes nothing. Code `KNL000001`, editable, unique regardless of case. `requiredPeople` (1 to 500, the person in charge does not count) is required on every plan.

- **Status** (`Staffing` "Chưa đủ người", `Ready` "Đủ người", `Locked` "Đã chốt", `InProgress` "Đang làm", `Completed`, `Cancelled`; stored as text, `CK_WorkDayPlan_Status` allows `Locked` since the migration `WorkDayPlanLockedStatus`): `Ready` when the confirmed members (`Accepted`, `ConfirmedOnBehalf`) plus the people of the outsider lines reach `requiredPeople`; it is recomputed on every staffing change and goes back to `Staffing` for a removal or a higher number, but not once `Locked` or `InProgress` (the first check-in on an assignment of the plan). A plan that becomes full ends its pending invitations as `Unsuccessful`; a late accept is `Unsuccessful` too.
- **Chốt lịch / Mở lại lịch** (owner decision of 01/12/2026). `POST /api/work-day-plans/{id}/lock` `{ confirmShort?, rowVersion? }` (the person in charge or the Owner, a plan `Staffing` or `Ready` on or before its day) fixes the team: the status becomes `Locked`, the invitations still waiting end as `Unsuccessful` (their people get `WORK_DAY_PLAN_UNSUCCESSFUL`), the people who accepted or were confirmed for get `WORK_DAY_PLAN_CHANGED` "Lịch đã chốt", and nobody is invited or confirmed until the plan is opened again (409 `PLAN_LOCKED` on `invite`, `members/{id}/confirm`, `members/confirm-employee`). A plan short of people is locked only with `confirmShort: true`; without it 409 MSG-GEN-09 `CONFIRM_SHORT` (`missing`, `required`, `present`) is the question to ask, and the person in charge is told when someone else locks a short plan. Locking a locked plan returns it unchanged; 409 `PLAN_STARTED` once `InProgress`, `PAST_DAY`, `PLAN_CLOSED`; 403 for anyone else. `POST /api/work-day-plans/{id}/unlock` `{ rowVersion? }` returns a locked plan (not started) to `Ready` when it is full, else `Staffing`, and tells the team `WORK_DAY_PLAN_CHANGED` "Lịch được mở lại" (409 `PLAN_NOT_LOCKED` for a plan that is not locked). `allowed.canLock` and `allowed.canUnlock` say when the buttons show. Removing a person from a locked or running plan keeps its status and tells the person in charge it is short. Changing the day, time or place of a locked plan moves its assignments as before and tells the team.
- **Nothing starts a plan that is not locked** (owner decision of 01/12/2026). A check-in that would start a plan still `Staffing` or `Ready` is 409 MSG-GEN-09 `PLAN_NOT_LOCKED` ("Kế hoạch {code} chưa chốt lịch. Hãy chốt lịch trước.", with `planId` and `planCode` so a screen can offer "Chốt lịch ngay") on every live path (a day before today cannot be locked, so a time typed on the attendance sheet for a past day, or moving a person to another plan on a past day, still starts the plan as before): the generic check-in `assignments/{id}/check-in`, the crew start `crew-start`, a time typed on the attendance sheet (`PUT /api/attendance/cards`, bulk), a scan of the plan code and the times the person in charge records by hand. Only `Locked` becomes `InProgress` at the first live check-in. A check-in that names no plan starts the plan of the assignment that covers its time (else the first assignment of the day), not the latest one. Moving a person to another plan on the attendance sheet follows the same rule (today and later need a locked plan). This holds with `WorkPlans:RequirePlan` off too.
- **The work order.** When the plan is locked by someone other than its person in charge (the Owner locking a plan of a Zone Manager), the person in charge gets `WORK_DAY_PLAN_ORDER` "Lệnh làm việc {code}": the job, the raft or zone, the day and start, the crew (names of the accepted and confirmed) and "Tới nơi thì mở điểm danh vào ca"; and a ZNS message when `Zalo:Zns:WorkOrderTemplateId` is set and their account has a phone (parameters `responsible_name`, `plan_code`, `job`, `place`, `start_time`, `crew_count`, `link`). The team still gets `WORK_DAY_PLAN_CHANGED` "Lịch đã chốt".
- **Short of people is a warning** (owner decision of 01/12/2026). `staffing.warning` is "Thiếu n người" while an open plan is short. A short plan is no longer refused: check-in, crew start, recording a harvest lot, a seeding session or a nursery batch, and the confirmation of a harvest plan do not answer `PLAN_SHORT_OF_PEOPLE` any more (the code is gone). The person in charge is told (`WORK_DAY_PLAN_STAFFING` "Thiếu người") when a plan is locked, handed out or left short by a removal while locked or running; a scan answers `warning`; the confirmation of a harvest plan asks first (`CONFIRM_SHORT`) and, with `confirmShort`, answers `warnings` (the rafts still short).
- **Members and assignments.** A person is invited with a deadline of 15, 30 (default) or 60 minutes, and confirmed on behalf by the Owner or the Zone Manager of the zone with a reason. A confirmed member has the first assignment of the day on the plan's raft (the zone for a nursery plan) with the job type of the kind, made by the rules of `WorkAssignmentService` (open pay period, MSG-LABOR-06 with `moveExisting`, MSG-LABOR-07 for a person who checked in). Removing the member deletes the assignment; a date or place change moves the assignments; cancelling deletes those with no check-in. The assignment screens answer 409 `ASSIGNMENT_ON_PLAN` for an assignment of a plan.
- **The invited employee answers in the Mini App** (owner decision of 30/11/2026). `GET /api/me/work-day-invitations` (account token, any account linked to an employee profile, else 403) lists the caller's places on the plans of today or later in any state (`planId`, `planCode`, `kind`, `jobType`, `planStatus`, `workDate`, `startsAt`, `expectedEndAt`, `zone`, `raft`, `responsible`, `note`, `state`, `invitedAt`, `deadline`, `respondedAt`, `reason`, `canAnswer`). `POST /api/me/work-day-invitations/{planId}/response` `{ accept, reason? }` answers the caller's own invitation only (404 when the caller is not on the plan): accepting gives the assignment of the day as a confirmation does, without the caller's WORK_ASSIGNMENTS right, and may make the plan `Ready`; declining keeps the optional reason (at most 500). An invitation that ended meanwhile (plan full or over, deadline passed) becomes `Unsuccessful` and the answer shows it. The person in charge is told with `WORK_DAY_PLAN_STAFFING` ("Có người nhận việc", "Có người từ chối"), except when the plan became full ("Đã đủ người"). The notice `WORK_DAY_PLAN_INVITED` (related record: the plan) opens this list.
  Rules of 01/12/2026 for the answer: the field is `accept` (400 on `Accept` when missing); an employee whose profile is `Left` gets 403 (also on the list). A save that meets another answer is read again, up to three times (`unitOfWork.DiscardChanges` and a fresh read), so the loser of the last place gets 200 with `state` `Unsuccessful`, not MSG06; a unique assignment taken meanwhile is `BUSY_ELSEWHERE`. The same answer again returns the stored state, also after `Unsuccessful` or `ConfirmedOnBehalf` (200); a "no" to an invitation that ended returns the stored state, a "no" to a place already accepted or confirmed is 409 `NOT_PENDING`, and so is any answer for a day that has passed. A "yes" after the deadline (an `Expired` invitation, or one not yet expired by the job), to a plan that is full, locked or over is 200 `Unsuccessful`. A person who declined may accept until the deadline while the plan is not full or locked (`canAnswer` is true for `Declined`). The refusals made for the person in charge reach the employee as Vietnamese sentences: `BUSY_ELSEWHERE` ("Bạn đã có kế hoạch KNL… (06:00-10:00) trùng giờ…", or work on another raft that day) and `CANNOT_ACCEPT` (checked in elsewhere MSG-LABOR-07, closed pay period MSG-LABOR-04, raft, zone or job type not in use) ending "Hãy báo người phụ trách kế hoạch {code}".
- **Several plans a day** (owner decision of 01/12/2026). A person may be on several plans of one day when their planned times (`startsAt`-`expectedEndAt`) do not overlap; a plan with no start time, or two plans that cross, are 409 `BUSY_ELSEWHERE` (`otherPlanId`, `otherPlanCode`). The same rule serves the answer in the Mini App and confirming on behalf; a person is never taken off another plan (the old "move" of a person between plans is gone; MSG-LABOR-06 stays for work on another raft outside the plans). A change of day, time or place of a plan (`PUT`, or its harvest line moving) meets the other plans of its people the same way: 409 `BUSY_ELSEWHERE` naming them and nothing changes; the assignments of a second plan follow the new start and day, and when the first assignment of a person's day is moved, removed (a person taken off, the plan cancelled) or no longer the earliest, the earliest assignment left of that day becomes the first. Placements, removals, time changes and cancels run in one database transaction (a placement also takes a lock per person and day), because the first assignment changes hands in two saves. Each plan has an assignment of its own: the first of the day has no `startsAt`, the assignment of a later plan starts at the planned start of its plan (it becomes the actual check-in when the person checks in), and a plan that starts earlier than the first one takes its place. A person cannot check in on a plan while still checked in on another: 409 `STILL_CHECKED_IN` "Bạn chưa chấm công ra KNL…. Quét mã ra trước hoặc báo người phụ trách." (`workDayPlanId`, `workDayPlanCode`); a check-out scanned on another plan than the one checked into is 409 `WRONG_PLAN`. After the check-out of the first plan the check-in on the next one starts a new session (the earlier period ends at the check-out, the time between is not paid, the first check-in of the day stays). `Attendance.SessionPlanId` keeps the plan the latest session was checked in on.
- **Confirm without inviting.** `POST /api/work-day-plans/{id}/members/confirm-employee` `{ employeeId, reason, moveExisting? }` puts an employee not yet on the plan on it as `ConfirmedOnBehalf` at once, with no invitation, no invitation notice and no ZNS message; for an employee already on the plan it is `members/{memberId}/confirm`.
- **Invitations ring the phone (ZNS).** `POST invite` sends a Zalo ZNS message to each invited employee who has an account and a phone number, after the invitation is saved, when `Zalo:Zns:WorkInvitationTemplateId` is set (template "Lời mời làm việc"; parameters `employee_name`, `plan_code`, `job`, `place`, `start_time`, `deadline`, `link` = `{Zalo:Zns:MiniAppUrl}/account/work-invitations?plan={planId}`); with no template the invitation stays in the inbox only and nothing is logged as an error. A failed message never undoes the invitation. The deadline asked (15, 30 or 60 minutes) is cut to `startsAt` of the plan when it has not started yet; each member's `deadline` in the answer is the effective one. Members carry `hasAccount` and `zaloLinked` (their account is linked to Zalo), so the screen can tell who the message can reach. The message goes to every invited employee who has a valid phone number, with or without an account; it is queued after the save and sent by a background service (retried twice when Zalo is down), so the request never waits for Zalo.
- **Notices to the people on a plan** (type `WORK_DAY_PLAN_CHANGED`, title "Kế hoạch làm việc đã hủy", "Bạn đã được gỡ khỏi kế hoạch", "Kế hoạch làm việc thay đổi" for a new day, time or place, "Lịch đã chốt", "Lịch được mở lại"); an invitation that did not succeed is `WORK_DAY_PLAN_UNSUCCESSFUL` "Lời mời không thành công" (it was `WORK_DAY_PLAN_INVITED` before).
- **Harvest plans follow their line.** Saving a harvest plan (KHT) makes, moves and cancels one `Harvest` plan per line (person in charge: a Zone Manager of the raft's zone while the Zone Managers harvest, otherwise an Owner); a line taken out cancels its plan; `POST /api/harvest-plans/{id}/confirm` (older name `assign`; "Chốt kế hoạch", owner decision of 01/12/2026) locks the crews itself, in one transaction with the confirmation: every work-day plan of its lines that is `Staffing` or `Ready` is locked as `POST /api/work-day-plans/{id}/lock` does (invitations still waiting end as `Unsuccessful`, the team is told "Lịch đã chốt", the person in charge gets `WORK_DAY_PLAN_ORDER` and, with a template, the work-order ZNS); plans already `Locked` or `InProgress` stay and a line with no plan is left alone. Body `{ rowVersion?, confirmShort? }`. A plan short of people answers 409 MSG-GEN-09 `CONFIRM_SHORT` with `plans` (`planId`, `planCode`, `raftCode`, `required`, `present`, `missing`) and the detail "Bè B02 còn thiếu 1 người (2/3). Bạn vẫn muốn chốt kế hoạch …?"; nothing is saved until the call is repeated with `confirmShort: true`, which locks them all and answers `warnings` ("Bè B01 (KNL000001) còn thiếu 2 người."). A plan that cannot be locked (its day has passed) refuses the whole confirmation. There is no `PLAN_NOT_LOCKED` gate any more; every raft still needs an Open cycle. A lot is recorded from a line whose plan is open, short or not. A harvest plan is `Completed` with its line (lot recorded or every lane left out). The KHT `staffing` summary is the sum over its plans.
- **People hired outside** (`outsiders`): People times a rate per session, counted as people present. Paying a line (Owner and Accountant, PAYROLL Create) makes one payment voucher of the type "Chi nhân công thuê ngoài", outside payroll and its pay period lock; the labour cost by raft or cycle adds the lines of plans that are not cancelled (the zone for a nursery plan), the financial report counts the paid voucher as labour cost.
- **Data move.** The migration keeps the older plans (kind from the job name, `Completed` for a day before today, `Staffing` otherwise, `Cancelled` for a job type that is not field work). The migration `RemoveOldWorkPlanStaffing` first gives the open harvest plans the plans of their lines with their roster and crew (in SQL, so a deploy that applies migrations before bootstrap loses nobody), then drops the old roster and line-crew tables and columns.
- **Gates** (setting `WorkPlans:RequirePlan`, default on). Check-in and crew start (`/api/workforce/assignments/{id}/check-in`, `/api/workforce/crew-start`) answer 409 MSG-GEN-09 for a field job (Thu hoạch, Ươm, Treo giống) whose assignment has no plan (`PLAN_REQUIRED`) or whose plan is `Cancelled` (`PLAN_CLOSED`); a plan short of people is not refused. A harvest lot, a seeding session and a nursery batch are recorded only from a plan of the same kind and place that is not over: the multipart field `workDayPlanId` (a harvest lot takes it from its KHT line and only checks it); `PLAN_REQUIRED`, `PLAN_MISMATCH`, `PLAN_CLOSED` otherwise. The attendance QR code of a plan (`GET /api/work-day-plans/{id}/attendance-code`), the scan of it (`POST /api/work-day-plans/attendance-scans`) and the times the person in charge records by hand need a plan `Locked` or `InProgress` on its day: 409 `PLAN_NOT_LOCKED` before, `PLAN_CLOSED` once over. The crew of such a record is the confirmed members of the plan that have an assignment (the `crew` field is ignored and no work assignment step runs), `SeedingRecord.WorkDayPlanId` and `NurseryBatch.WorkDayPlanId` keep the plan, and a seeding session or a nursery batch completes it. A nursery plan for a care day (with `nurseryBatchId`) makes no batch. Corrections keep their rules. Off: the old behaviour.
- **Work shifts and hours.** `GET /api/work-shifts` (anyone who sees work assignments) lists the named shifts (name, `start`, `end` with `endsNextDay`, `breakMinutes`, check-in window `checkInFrom`-`checkInTo`, `zones` (none = every zone), `isActive`, `inUse`); `POST`, `PUT /api/work-shifts/{id}` (`rowVersion`) and `DELETE` are the Cooperative Owner's (delete only while no plan names the shift: 409 MSG-GEN-09 `SHIFT_IN_USE`). A plan may send `workShiftId` (an active shift of its zone): `startsAt` and `expectedEndAt` left out come from the shift, its `breakMinutes` replace the daily break window of the attendance settings for the plan, and a check-in by the plan code outside the check-in window answers 409 MSG-GEN-09 `OUTSIDE_CHECK_IN_WINDOW` (a check-out or a time recorded by hand is never refused). `GET /api/attendance-settings` and `POST` (Owner) carry `hoursCounted` (`Actual`, or `InsideShift`: only the time inside the shift of the plan counts, and only for a plan that has a shift) and `tiers` (`fromMinutes`, `toMinutes` (empty on the last row), `shifts`): the hours of a job on a day become công by the row that holds them (from inclusive, to exclusive, 0 below the first row); rows follow each other without gaps, the last is open ended, công grow in steps of 0.5. A save without `tiers` keeps the table in force. `GET /api/work-day-plans/field-job-options` (who may create plans) names the job type In Use of each field kind (`kind`, `jobTypeId`, `name`) with its `shiftRate` today for the Owner and whoever holds PAY_RULES View (left out for others). `GET /api/work-plan-settings` (Owner) reads `WorkPlans:RequirePlan`; it is changed in the server configuration only. `PUT /api/job-types/{id}/plan-kind` (and `planKind` when a job type is added) sets Harvest, Nursery, Seeding or nothing; only one job type In Use holds a kind (409 MSG-GEN-02 naming `PlanKind`).
- **Reads by the Accountant.** The Accountant (PAYROLL View) reads `GET /api/work-day-plans`, `GET /api/work-day-plans/{id}` and `day-options` for every zone and changes nothing. `GET /api/work-day-plans/outsider-hires?paid=&from=&to=&zoneIds=` (PAYROLL View: Owner and Accountant) lists the outsider lines of the plans that are not cancelled with their plan, people, rate, amount and payee, to pay from the list.

### Payslip day by day and sheet warnings (owner decision of 01/12/2026)

- `GET /api/payroll-slips/{id}` carries `days`: every day of the period of the sheet, in date order, one row each. A row has `date`, `status`, `statusName`, `checkInAt`, `checkOutAt`, `minutes`, `hours`, `shifts`, `amount`, `raftCodes`, `planCodes`, `note` and `jobs` (`jobName`, `kind` Hourly/Shift/FieldShift, `minutes`, `hours`, `shifts`, `rate`, `amount`, `unrated`, `raftCodes`). `status` is one of `Paid` "Đủ vào-ra", `BelowThreshold` "Dưới mức tính công" (0 công), `Incomplete` "Chấm công thiếu", `NotCheckedIn` "Chưa chấm công" (work assigned, no attendance), `LeaveExcused` "Nghỉ có phép" and `LeaveUnexcused` "Nghỉ không phép" (the marks of the attendance sheet, an approved leave request being excused; only a day with no attendance), `Unrated` "Chưa có đơn giá" (a job with no hourly or shift rate in force that day; its row shows `unrated` and the shifts it would count), `NoSetup` "Chưa thiết lập lương" (a Staff employee with no salary setup in force on a day they worked or were assigned, unless the day was paid: the first setup the Owner entered pays work done before it), `FixedSalary` "Lương cố định" (attendance of a fixed monthly salary that pays no field shifts) and `NoSchedule` "Không có lịch" (nothing that day). The pay is the one `attendance` and the sheet already show: `days` only explains it. The downloaded payslip (`PayslipDocumentBuilder`) lists the same days with their status.
- `GET /api/payrolls/{id}?include=warnings` carries `warnings` on each slip (`slips[].warnings`) and for the whole sheet (`warnings`) while the sheet can still change (without `include=warnings` both are null: working them out reads the records of the period again): `{ kind, employeeId, employeeName, dates, jobName, message }` with `kind` `IncompleteAttendance` (a time missing, `dates`), `NoRate` (hours of `jobName` with no hourly rate on `dates`), `NoShiftRate` (shifts with no shift rate) or `NoSalarySetup`; worked out from the records now, empty for a Finalized or Cancelled sheet.
- `POST /api/payrolls` that ends with nobody on the sheet says why per employee: 400 MSG-GEN-01 on `Period` with `hint` = "Kỳ này chưa có nhân viên nào có lương: Dinh Cong Thai: 4 ngày công nhưng Thu hoạch, Treo giống chưa có đơn giá công (lương Theo công). …" and `items` = the warnings (plus `BelowThreshold` for hours too short to count). With no records at all the hint stays "Kỳ này chưa có nhân viên nào có lương hoặc giờ công."

### Purchase request staffing with the staff's agreement (owner decision of 25/11/2026)

> Since the removal of the old plan routes the plan this flow starts from can no longer be made: `/api/work-plans` (make, change, answer, assign) is gone, and so are the Zone Manager's accept step and the roster routes of a harvest plan (`/api/harvest-plans/{id}/staffing...`, `/api/me/harvest-shifts`). What stays is what the screens still call: `/api/purchase-requests/{id}/staffing`, `staffing-employees` and `/api/me/purchase-shifts`, for requests that already have their plan and invitations. The Owner accepts a request by hand after looking at the work plan; accepting while the people who agreed are short is allowed and is not checked. People for harvest, nursery and seeding work are staffed on work-day plans (`/api/work-day-plans`).

The decision of 25/11/2026 brings back the flow of 31/10/2026 in place of the staffing without waiting of 24/11/2026. The Owner makes the
work-day plan of the request (`POST /api/work-plans` with `purchaseRequestId`) for itself, approved at once, or for a Zone Manager, who
accepts or refuses it (`POST /api/work-plans/{id}/response`). The person responsible then invites employees with
`POST /api/purchase-requests/{id}/staffing` (body `PlanPurchaseStaffing`, unchanged) or `POST /api/work-plans/{id}/assignments`:

- The request becomes Awaiting staff (3205, `AWAITING_STAFF`). Each invited employee gets an unanswered `PurchaseShiftInvitation` and the
  notice `PURCHASE_SHIFT_INVITED`; no work assignment is made yet. The work-day plan reads `AWAITING_STAFF`.
- The employee answers `POST /api/me/purchase-shifts/{id}/response` (`{ approved, reason, rowVersion }`, a refusal needs a reason) while the
  request is Awaiting staff, the day is not past and the staffing is not complete (`canRespond`). An agreement holds the day: the employee
  cannot agree to another request of that day (400 `Employee unavailable`). Once enough employees agreed, a further agreement answers 400
  `Staffing already sufficient`. Each answer tells the Owners (`PURCHASE_SHIFT_RESPONDED`) and, when another person is responsible, that
  person (`WORK_PLAN_STAFF_RESPONDED`), with how many agreed out of how many are needed.
- Enough is `approvedEmployees >= requiredEmployees`, the cages divided by the cages one employee does a day, rounded up (`hasEnoughStaff`
  in `staffing` of the request view).
- `POST /api/purchase-requests/{id}/accept` answers 400 MSG-GEN-01 `Insufficient approved staff` until there are enough, and 400
  `Employee unavailable` when an employee who agreed has since got an approved leave, a locked account, left, or another assignment that
  day. Accepting makes the work assignments of the employees who agreed (job type, raft and day of the plan; the zone of the raft is added
  to their working zones, LABOR-02 step 9), tells them (`PURCHASE_SHIFT_CONFIRMED`) and tells the employees who had not answered that
  their invitation is closed (`PURCHASE_SHIFT_CLOSED`).
- Without enough employees the person responsible invites more (the cages, day, pickup and capacity of a sent plan cannot change: 400
  `Staffing plan already sent`), or the Owner declines the request with a reason (`POST /api/purchase-requests/{id}/decline`). Declining or
  the trader cancelling frees the days held and tells every invited employee (`PURCHASE_SHIFT_CLOSED`).
- Requests staffed on 24-25/11/2026 stayed Awaiting response with shifts already agreed and assigned: they are accepted under the same rule
  (enough agreed shifts), with no second assignment.

### Quality claims (CLAIM-01, CLAIM-02)

A trader reports a quality problem on one of their invoices with photos; the Cooperative Owner only accepts or rejects it; the trader then chooses a return or asks for a price cut of at most half the invoice, which goes back and forth until one side agrees, and a trader who does not agree sends the goods back (BF-05.1, decisions of 01/12/2026, see [returns-and-claims.md](returns-and-claims.md) section 0). A claim and its offer change neither the invoice nor the customer debt (BR-CLAIM-01/02); the return or the price adjustment that carries out an accepted offer is linked to the claim and moves it to **Resolved** (3706, owner decisions of 30/11/2026, see [returns-and-claims.md](returns-and-claims.md)).

- `POST /api/me/sales-invoices/{id}/quality-claims` (trader, multipart: `description` up to 2000 characters, one `photos` part per photo, 1 to 10 JPEG or PNG of at most 10 MB; 201 with the claim, code `KN000123`, and MSG-GEN-05). Only an invoice of the trader's own profile (a profile merged into theirs counts; else 404) that is not cancelled, has no sales return (sales returns come with CLAIM-03: the check is the seam `IInvoiceSalesReturnCheck`) and has no other open claim, Awaiting response, Offer made or Price cut requested (409 MSG-GEN-09, one filtered unique index per invoice). A photo that cannot be uploaded answers 502 MSG-GEN-03 and saves nothing. The Owner gets MSG-CLAIM-01 (not a mandatory type). A finished claim (rejected, accepted or declined) does not stop a new one and OMTS sets no time limit.
- `GET /api/me/quality-claims` (own claims, newest first, MSG-GEN-11 when none) and `GET /api/me/quality-claims/{id}` (404 for another trader's): the description, photo links, status, offer, `offerAmount`, the response note, the `answer` of the trader (note, time) and `rounds`, the moves after the acceptance. The photos are private (BR-CLAIM-01): signed links for 1 hour, never on the provenance page.
- `GET /api/quality-claims` (`statusId` 3701 to 3707, `page`, `pageSize`; Awaiting response and Price cut requested first; the page has `counts { total, awaitingResponse, offerMade, accepted, resolved, offerDeclined, rejected, priceCutRequested }` for the zones of the caller, whatever the filter), `GET /api/quality-claims/counts` (the counts alone, for a menu badge) and `GET /api/quality-claims/{id}` (customer with phone number, invoice with `salesOrderId`/`salesOrderCode`, lines with their lot and raft (`lotId`, `lotCode`, `raftId`, `raftCode`, for the investigation), amounts, status and price cuts, the SMS sendings, `resolution` once Resolved, `rowVersion`; a row of the list has `invoice.salesOrderCode`): QUALITY_CLAIMS View, so the Owner and the Zone Managers, who see the claims of invoices in their zones only (PM default; another zone answers 403). An Accountant has no access.
- `POST /api/quality-claims/{id}/accept` (`{ note?, rowVersion }`; the claim becomes **Offer made**, 3704, with no offer: the trader chooses; an `offer` or `priceCutAmount` sent by an older client is neither checked nor kept; a price cut amount, in `/propose-price-cut` and `/counter-offer`, is above 0, whole dong and at most half the invoice total: 400 MSG-GEN-01 `Price cut amount`) and `POST /api/quality-claims/{id}/reject` (`{ note, rowVersion }`): Owner only, while Awaiting response; a response cannot be changed (409 MSG-GEN-09, or MSG06 when the form is stale). Accepting answers 409 MSG-CLAIM-03 when the invoice was cancelled or has a sales return (it can still be rejected). The offer only records what was proposed: once the trader accepts, the Owner carries it out with a sales return made with `qualityClaimId` (`POST /api/sales-invoices/{id}/sales-return`) or a price adjustment (`POST /api/sales-price-adjustments`); either moves the claim from Accepted to Resolved, and cancelling it moves the claim back to Accepted. The SALE-07 price cut (`PUT /api/sales-invoices/{id}/correction`) stays for a cut that has no claim. The trader gets a push and an SMS with MSG-CLAIM-02; a message that cannot be sent undoes nothing (GFR-06), it stays in the trader's list and the sending is listed Not sent on the claim; a profile without a phone number gets a Not sent row (`NO_PHONE_NUMBER`).
- `POST /api/me/quality-claims/{id}/choose-return`, `/propose-price-cut` (`{ amount, note? }`), `/accept-offer` and `/decline-offer` (trader, `{ note? }` up to 1000 characters): the trader of the claim moves while it is Offer made: a return (Accepted, 3703), a price cut asked for (Price cut requested, 3707, the amount above 0, at most half the invoice total, whole VND), the Owner's answer as it stands (Accepted; 400 `Offer` when there is none) or not agreeing, which sends the goods back (Accepted with `ReturnAllGoods`; Offer declined, 3705, is no longer reached), with `answer` on the claim, a round and an audit row (QualityClaim.ReturnChosen / PriceCutRequested / OfferAccepted / OfferDeclined); the Owners get MSG-CLAIM-07 (`QUALITY_CLAIM_TRADER_ANSWER`). `POST /api/quality-claims/{id}/approve-price-cut` (`{ note?, rowVersion }`) and `/counter-offer` (the fields of accept) are the Owner's answer while it is Price cut requested: Accepted with the amount asked for, or Offer made again with another offer or none; the trader gets MSG-CLAIM-08 (`QUALITY_CLAIM_COOPERATIVE_ANSWER`, in the app). 200 with the claim and MSG-GEN-05; 404 for another trader's claim; 409 MSG-GEN-09 when the claim is not waiting for an answer (a second answer sees the status that won). Migration ClaimOfferMadeAndAnswer moved the claims accepted before to Offer made; migration QualityClaimExchange adds the rounds and the status 3707.


### Sales returns (CLAIM-03)

A sales return takes back all the goods of one invoice (BR-CLAIM-03); there is no partial return. The Zone Manager of the invoice's zone and the Owner record it (`SALES_RETURNS` Create; an Accountant has no access); it is made with or without a claim (with `qualityClaimId` it carries out an accepted return offer and the claim becomes Resolved). Code `TL000123` (PM answer 12/11: `TH` is the purchase return's).

- `GET /api/sales-invoices/{id}/sales-return/preview` (`?customerId=` the profile chosen for a walk-in invoice): the lines with their lots and statuses, `value` (the invoice total at its latest values), the debt before and after (`debtAfter`, with the voucher of the refund counted), `debtPart` and `refundPart` (how `value` is shared, see below; null until a profile is chosen for a walk-in invoice), `defaultOutcome` (`ThrownAway`: what the screen preselects, each line stays a choice), the claims of the invoice, `requiresCustomer`, `ownerMustAgree` and `rowVersion`.
- `POST /api/sales-invoices/{id}/sales-return` `{ reason, rowVersion, lines: [{ invoiceLineId, outcome?: "BackForSale" | "ThrownAway" }], outcome?, customerId?, ownerAgreed?, thrownAwayLots?, qualityClaimId?, refund?: { method: "Cash" | "OtherTransfer", bankReference?, cashAccountId? } }` (`outcome` is the default of every line that names none; a line that names one keeps it; a line with neither is 400 `Lines`) answers 201 `{ return, debtAfter, owedBack, message, messageCode }`. A Zone Manager is asked MSG-CLAIM-04 (409, `confirmationField: ownerAgreed`). A walk-in invoice needs `customerId` (MSG-GEN-01): the invoice and its payments move to that profile first. A lot whose oysters are thrown away and that is still for sale is asked MSG-HARVEST-02 (`thrownAwayLots: [{ harvestLotId, stillForSale, leftoverKg?, closeReason? }]`); a lot that also takes oysters back for sale on the same return is not asked. A Zone Manager who ticks the close of a lot of another zone gets 403 MSG-GEN-08 with the lot named: the whole return is refused and the text says to untick the close or ask the Owner (PM answer 12/11).
- The value takes the invoice out of the customer debt (BR-DEBT-02, shown in the statement of the customer on the return date), the return covers the invoice in the allocation (BR-DEBT-05), and the invoice is locked (SALE-07, SALE-08: 409 MSG-SALE-20). The money is shared first as debt: `debtPart` is taken off what the customer owes at that moment (the unpaid part of this invoice included), `refundPart` is the rest, paid back at once with a payment voucher (a `CustomerPayment` of kind `PaidBack`, `PT000123`, Completed, `salesReturnId` set, so it is in the cash book as a payment to the customer); an unpaid invoice is all debt, a fully paid one all refund. `refund` is optional (BF-05.1, 01/12/2026): without `refund.method` nothing is paid back now, the whole value lowers the debt (`refundPart` 0) and what goes below zero is owed back, which the Accountants are told of (MSG-CLAIM-05) and pay back in DEBT-02.3 or keep for the next invoices; with it, the fields are checked (400 MSG-GEN-01 `Refund bank reference`, `Refund cash account`) and it is ignored when `refundPart` is 0; the voucher amount is always exactly `refundPart`. Money that the invoice holds of the advance of an open order goes back to that advance and is not paid back. The view has `debtPart`, `refundPart`, `voucherId`, `voucherCode` and `qualityClaim { id, code }`; a return recorded before this existed has `debtPart = value`, `refundPart = 0` and no voucher. The Accountants are asked to pay money back (MSG-CLAIM-05, type `CUSTOMER_MONEY_OWED_BACK`) only when the debt is still below zero after the voucher, that is for money owed back before the return.
- `GET /api/sales-returns/{id}`: the return with its lines and, for lots back for sale, `remainingKg` and `remainingAfterCancelKg` (SALES_RETURNS View in the zone). The invoice detail has `salesReturns` (cancelled ones included).
- `POST /api/sales-returns/{id}/cancel` (Owner only, `{ reason, rowVersion, confirmNegativeRemaining? }`): the return counts nowhere and the invoice can again be corrected or cancelled. MSG-CLAIM-06 is the warning first when the kg that went back for sale were sold since (the remaining kg goes below zero). Cancelling also cancels the payment voucher of its refund (it counts nowhere and leaves the cash book) and, for a return made for a claim, moves the claim from Resolved back to Accepted, so the debt is exactly what it was before the return; money the customer was paid back by other vouchers stays as it is (PM answer 12/11). Each lot keeps its status, whatever happened since; nothing reopens or closes. A cancellation sends no notification.
- `GET /api/sales-returns` (SALES_RETURNS View, zone-scoped by the zone of the invoice) lists the returns, cancelled ones included: `from`, `to` (return date), `customerId`, `zoneId`, `statusId`, `search` (code of the return, the invoice or the customer, or the name of the customer), `page`, `pageSize` (1 to 100), `sort` (`code` default, `returnDate`, `value`), `sortDir` (`desc` default). It answers `{ items, total, page, pageSize, totals }`; an item has `id, code, returnDate, recordedAt, invoiceId, invoiceCode, salesOrder {id, code}?, customer {id, code, name}?, zoneCode, value, statusId, status, recordedByName, lineCount, backForSaleKg, discardedKg`; `totals {value, backForSaleKg, discardedKg}` sum the returns that stand among every match. `GET /api/sales-returns/export` is the same list as .xlsx (same filters and zone rule, at most 10 000 rows, a last row with the totals). The return view adds `salesOrder?`, `customer?`, `zoneCode`, `backForSaleKg`, `discardedKg`, `canCancel` (the Owner, and the return stands) and `productCode` on each line. The order view lists its returns under `salesReturns [{ id, code, statusId }]`: a return changes nothing on the order.
- Product ledger: a return writes one `Return` row (+kg, at the price of the invoice line, with the customer) per line taken back for sale, when the lot was split into that product; a line thrown away writes nothing. The lots are reopened first (which undoes their `LotClose` rows), then the Return rows are written, so a lot that was closed holds what its close had taken off plus the kg put back. Cancelling the return undoes its Return rows; a lot that is Closed by then gets its close written again for those kg, so a closed lot still holds none. The migration writes the Return rows of the returns that already stand.
- Lot figures (BR-HARVEST-07): returned, back-for-sale and discarded kg of returns that stand go into `IHarvestLotSalesQuery`, so HARVEST-04 and the remaining kg follow. TRACE-02 lists the returns under each invoice; a lot whose returned oysters were thrown away is left out of its invoice's provenance page; a TRACE-04 notice leaves out invoices taken back by a return (BR-TRACE-07).
- Concurrency: a parallel correction, cancellation, payment or second return touches the same invoice or profile row, so one fails with 409 MSG06 (or MSG-GEN-09 with a filtered unique index on the invoice when the winner is a return); nothing is applied twice. The notification goes out after the commit.

Migration `SalesReturns` is additive: two new tables, the `SALES_RETURN` statuses (4101, 4102) and transition 240.

### Price adjustments of a quality claim (owner decisions of 30/11/2026)

The price cut that carries out an accepted claim offer (`PriceCutWholeInvoice`) is a credit note on the whole invoice, `SalesPriceAdjustment`, code `GG000123`. Only the Cooperative Owner saves or cancels one; QUALITY_CLAIMS View in the zone of the invoice reads it. Full contract: [returns-and-claims.md](returns-and-claims.md).

- `GET /api/sales-price-adjustments/preview?claimId=&amount=` (Owner): the invoice total, the `amount` asked about (default: the amount of the offer), `debtPart`, `refundPart`, the debt before and after, and the claim `rowVersion`.
- `POST /api/sales-price-adjustments` `{ claimId, amount?, reason, rowVersion, refund? }` (Owner) answers 201 `{ adjustment, debtAfter, owedBack, message, messageCode }`. The claim must be Accepted with the offer `PriceCutWholeInvoice` (409 MSG-GEN-09 otherwise, 400 for a return offer), `rowVersion` is the claim's (MSG06 when stale), the invoice must be Completed and have no sales return (409 MSG-SALE-20) and a customer. `amount` is the amount the trader accepted (left out: the offer; another amount: 400 `Amount`) and at most the invoice total. It takes the amount off the invoice total (an invoice price cut is added, so the history of the invoice shows it as a `PriceCutAfterClaim` correction), shares the amount like a return (`debtPart` off the customer debt, `refundPart` paid back with a `PaidBack` voucher when `refund.method` is given; without it nothing is paid back now and the Owners and Accountants get MSG-SALE-18 when the debt goes below zero) and moves the claim to Resolved. What the smaller invoice can no longer hold of the advance of its order goes back to that advance, as for a SALE-07 price cut.
- `GET /api/sales-price-adjustments/{id}`: `code`, `claimId`, `claimCode`, `invoiceId`, `invoiceCode`, `salesOrder?`, `customer`, `zoneCode`, `adjustmentDate`, `reason`, `amount`, `debtPart`, `refundPart`, `voucherId`, `voucherCode`, `invoiceTotal`, `cancelled`, `cancelledAt`, `cancelReason`, `canCancel`, `rowVersion`.
- `POST /api/sales-price-adjustments/{id}/cancel` `{ reason, rowVersion }` (Owner): the cut comes off the invoice again (its total is worked out from the invoice as it is, so an edit made meanwhile is kept), the voucher is cancelled and the claim is Accepted again. 409 MSG-GEN-09 when already cancelled, 409 MSG-SALE-20 when the invoice has a sales return now.
- A claim has at most one adjustment that is not cancelled (filtered unique index). Audit: `SalesPriceAdjustment.Recorded` / `.Cancelled`, `QualityClaim.Resolved` / `.Reopened`.

Migration `ClaimsReturnsRefunds` is additive: `SalesPriceAdjustments`; `DebtPart`, `RefundPart` (all existing returns get `DebtPart = Value`) and `QualityClaimId` on `SalesReturns`; `SalesReturnId` and `SalesPriceAdjustmentId` on `CustomerPayments`; `PriceAdjustmentId` on `SalesInvoicePriceCuts`; the status `RESOLVED` (3706) of `QUALITY_CLAIM` (Accepted is no longer final) and the claim check constraints that list it.

### Sales reports (REPORT-01 to REPORT-03)

Analyze sales performance: revenue, price cuts, sales returns, net revenue and kg by customer, product, zone or period. `SALES_REPORTS` View (and Export for the file): the Cooperative Owner and the Accountant (§I.4.4); any other caller gets 403 MSG-GEN-08, no token 401. Worked out each time, nothing stored, no migration (BR-REPORT-01, as BR-FARM-10).

- `GET /api/reports/sales-performance?from=&to=&groupBy=&zoneIds=&customerIds=&productIds=` (the three id lists are repeated parameters). Period: the current month by default, at most 5 years; `groupBy` is `customer` (default), `product`, `zone`, `day`, `week` or `month`. Answer: `{ computedAt, from, to, groupBy, filters { zones, customers, products }, groups[], totals, message, messageCode }`; a group has `key`, `label`, `invoiceCount`, `invoicedKg`, `revenue`, `priceCuts`, `salesReturns`, `netRevenue`, `soldKg`, and for the customer grouping `netMoneyReceived`, `receivable`, `owedBack` and `netDebt` (null for the walk-in row and for the other groupings). No invoice in the selection: 200 with empty `groups`, zero `totals` and MSG-GEN-10 in `message`. A start after the end, a longer period, an unknown grouping, zone, customer or product id: 400 MSG-GEN-01 naming every field (`Grouping`, `From date`, `To date`, `Zone`, `Customer`, `Product`). A zone outside the caller's pairs: 403 MSG-GEN-08 (as SALE-09); without `zoneIds` only the zones of the caller's pairs count.
- `GET /api/reports/sales-performance/invoices?...&groupKey=` (the same query and the `key` of a group): `{ from, to, groupBy, groupKey, invoices[{ id, code, date, customer, zone, total, returnValue, net }], message, messageCode }`, newest first; `net` is the total minus the value of the sales return that stands. A key with no invoice: MSG-GEN-10; no key: 400 `Group key`.
- `GET /api/reports/sales-performance/export?...`: `sales-performance-{groupBy}-{from}-{to}.xlsx`, Export right. Sheet `Sales performance` holds the groups and a `Total` row, sheet `Choices` the period, the grouping and the zones, customers and products chosen. An empty selection gives the headers and a zero total row.

Definitions: an invoice is in the period by its invoice date (business date, UTC+7), Cancelled ones never count and a corrected invoice counts at its latest values, in the zones of the caller's pairs by the zone of the invoice. Revenue is the invoice total (already lower by the price cuts, as the daily revenue of FARM-06); price cuts are shown apart from discounts; sales returns are the values of returns that stand (not cancelled), counted in the period of their invoice whatever the date of the cut or the return; net revenue is revenue minus sales returns; invoiced kg and sold kg follow BR-HARVEST-07 (sold = invoiced minus returned). By product, the rows are the line amounts plus rows `discounts`, `other-charges` and `price-cuts` (each with the same part of the sales return of its invoice), so the rows add up to the revenue and the net revenue; a product filter keeps the invoices that have the product on a line. Weeks are ISO weeks (Monday start) and every period `key` is the first day of the bucket (`yyyy-MM-dd`). By customer, walk-in invoices are one row (`walk-in`); `netMoneyReceived` is the Completed payments minus money paid back dated in the period; the customer debt (`CustomerDebtMath`, with discounts and adjustments) of everything dated up to the end of the period, payments Awaiting confirmation included, is split as DEBT-03 does: `receivable` is the debt above 0, `owedBack` what the cooperative owes the customer (a positive amount) and `netDebt` the signed debt, and the totals add each of them (PM answer 12/11: the money owed back is not hidden in the receivable). Money received and paid back with no customer (the payments of walk-in sales, transfers completed with no customer) is one more row, key `unassigned`, so `netMoneyReceived` of the total matches the payments of the period; it is left out when customers are chosen. None of the money figures follows the zone filter, and the customer rows only list customers with an invoice in the selection. REPORT-02 and REPORT-03 reuse `ReportFilterResolver` (right, zones, period, ids), `ReportPeriodBuckets` and `ReportExportFile` under `Features/Reports`.

#### Price trends (REPORT-02)

Same right, zones, period and answers as REPORT-01 (no data: 200 with MSG-GEN-10 in `message`; zone not accessible 403 MSG-GEN-08; unknown ids and wrong period or unit 400 MSG-GEN-01 naming `From date`, `To date`, `Time unit`, `Zone`, `Product`). Read only, no migration (BR-REPORT-02).

- `GET /api/reports/price-trends?from=&to=&unit=&productIds=&zoneIds=` (id lists repeated; `unit` is `day` (default), `week` or `month`; all products by default; the current month by default). Answer: `{ computedAt, from, to, unit, filters { zones, products }, series[{ productId, productName, periods[{ key, label, soldKg, averagePrice, lowestPrice, highestPrice }] }], message, messageCode }`. Series are in product name order, periods in time order; a period with no counted line is not listed. `key` is the first day of the bucket (`yyyy-MM-dd`), `label` the day, the ISO week (`2026-W45`) or the month.
- `GET /api/reports/price-trends/lines?...&productId=&periodKey=` (the same selection, the product and the `key` of a period; any day of the period also names it): `{ from, to, unit, productId, periodKey, lines[{ invoiceId, invoiceCode, date, customer, kg, unitPrice, amount }], message, messageCode }`, newest first; `customer` is null for a walk-in customer. A missing or unknown `productId` is 400 `Product`, a missing or non-date `periodKey` 400 `Period key`; a period without a line is MSG-GEN-10.
- `GET /api/reports/price-trends/export?...`: `price-trends-{unit}-{from}-{to}.xlsx`, Export right. Sheet `Price trends` has one row per product and period (`Product`, `Period`, `Sold kg`, `Average unit price`, `Lowest unit price`, `Highest unit price`), sheet `Choices` the period, the time unit and the zones and products chosen. An empty selection gives the headers only.

Definitions: the lines of the invoices dated in the period (business date UTC+7), in the zone of the invoice, at their latest values (a corrected unit price counts as corrected), without Cancelled invoices and without invoices that have a sales return that stands; an invoice whose return was cancelled counts again (BR-CLAIM-03: "has a sales return" means one that is not cancelled). Because such an invoice is left out whole, the sold kg is simply the line kg. `averagePrice` is the total of the line amounts divided by the total kg (not the mean of the unit prices); `lowestPrice` and `highestPrice` are unit prices of the lines. Prices are VND per kg and are not rounded (an average may have decimals). Discounts, other charges and price cuts are not spread over the lines, so a price cut leaves the figures as they were.

#### Post-sale issues (REPORT-03)

Same right, zones, period and answers as REPORT-01 (400 MSG-GEN-01 fields: `From date`, `To date`, `Grouping`, `Group key`, `Zone`, `Customer`). Read only, no migration (BR-REPORT-03). Unlike REPORT-01, each event is counted by its own date, so an invoice of last month with a price cut, a return or a cancellation this month counts this month.

- `GET /api/reports/post-sale-issues?from=&to=&groupBy=&zoneIds=&customerIds=` (`groupBy` is `customer` (default), `zone` or `lot`). Answer: `{ computedAt, from, to, groupBy, filters { zones, customers }, groups[], totals, message, messageCode }`; a group has `key`, `label`, `claimsSent`, `claimsAwaiting`, `claimsRejected`, `claimsAccepted`, `returnsCount`, `returnedKg`, `discardedKg`, `returnsValue`, `priceCutsCount`, `priceCutsAmount`, `cancelledCount`, `cancelledTotal`. `key` is the customer id (`walk-in` for invoices without a profile), the zone id or the lot id. `totals` has the same figures (key `total`) and counts every event once, whatever the grouping, so by lot it is not the sum of the rows.
- `GET /api/reports/post-sale-issues/items?...&groupKey=` (the same selection and the `key` of a group): `{ from, to, groupBy, groupKey, items[{ type, date, invoiceId, invoiceCode, customer, noteOrReason, amount, status }], message, messageCode }`, newest first. `type` is `claim` (note = the description the trader wrote, `status` awaitingResponse, rejected or accepted, no amount), `return` (reason, value), `priceCut` (reason, amount) or `cancellation` (cancel reason, invoice total). A key with no event: MSG-GEN-10; no key: 400 `Group key`.
- `GET /api/reports/post-sale-issues/export?...`: `post-sale-issues-{groupBy}-{from}-{to}.xlsx`, Export right. Sheet `Post-sale issues` holds the groups and a `Total` row (a figure that is null in the screen is an empty cell), sheet `Choices` the period, the grouping and the zones and customers chosen. An empty selection gives the headers and a zero total row.

Definitions: claims by the day they were sent (business date), with their status (only claims made in the app exist); sales returns that stand (a cancelled return counts nowhere) by return date, with value, returned kg and discarded kg (return lines of outcome thrown away); price cuts by their own date and amount (the `SalesInvoicePriceCut` rows of SALE-07; a correction of a data-entry error is never one, and none is listed: correcting an invoice is an ordinary action with its audit); cancelled invoices by their cancel date, with their total. The zone and the customer are those of the invoice. A claim of an invoice that was later cancelled still counts, but its price cuts do not: a price cut is undone with its invoice (PM answer 12/11). By lot, only the returns are counted, once for each lot they take back, with the returned and discarded kg of the return lines of that lot; the number of claims, price cuts and cancelled invoices of the invoices that sell the lot are shown, while the amounts and the value of a return apply to a whole invoice that may sell several lots, so they are not split and are `null` on lot rows. The events of a lot (`items`) are those of the invoices that sell the lot.

### Operations dashboard (FARM-06)

Only the Cooperative Owner opens it; every other caller gets 403 MSG-GEN-08. Read only: every figure is worked out from the
records at the moment of the call and nothing is stored (BR-FARM-10); `computedAt` is when the computation started.

- `GET /api/dashboard?from=&to=&zoneId=`: 200 `{ computedAt, zoneId, dailyRevenue { from, to, total, invoiceCount }, receivables
  { receivables, owedBack }, openHarvestLots { count }, waterAlerts { count, zones[{ zoneId, code, name, measuredAt }] },
  pendingTasks { total, groups[{ kind, count, oldest[{ id, code, label, since }] }] } }`.
- Filters: `from`/`to` (Vietnam dates, both included; today when neither is given, only `to` is that one day, only `from` runs to
  today, at most 5 years) apply to the daily revenue only. `zoneId` applies to the daily revenue (by the zone of the invoice), the
  open harvest lots and the water alerts. Receivables and pending tasks are always of the whole cooperative. A period that cannot
  be read (`from` after `to`, a start in the future, over 5 years, not a date) or a `zoneId` that is not a zone is 400 MSG-GEN-01
  naming the field.
- Definitions (the same as the screens they link to): `dailyRevenue.total` is the total of the invoices of the period that are not
  Cancelled, at their latest values (SALE-09); `receivables` is the total of the customer debts above zero and `owedBack` the money
  owed back to customers, as a positive amount (BR-DEBT-02, DEBT-03); `openHarvestLots.count` is the lots Open or Reopened now
  (BR-HARVEST-04; list them with `GET /api/harvest-lots/for-sale?zoneId=`); `waterAlerts` are the zones In Use whose latest Active
  measurement is outside its thresholds, one entry per zone however many values are outside (BR-WATER-04, WATER-03).
- Pending tasks, one group per `kind`: `PurchaseRequest` Awaiting response (SALE-03), `QualityClaim` Awaiting response (CLAIM-02),
  `EmployeeRequest` Awaiting review (LABOR-05: leave, missed check-in or check-out; no zone). `count` is every record; `oldest` is the 5 that wait longest (`id` opens the record,
  `code` is null for a record with no code, `since` is when it began to wait). `label` names the record without opening it:
  `{customer} – {cages} cages {product}, pickup dd/MM/yyyy` for a purchase request, `{customer} – invoice {code}` for a quality claim,
  `Payroll dd/MM/yyyy–dd/MM/yyyy` for a payroll, `{employee} – leave dd/MM/yyyy[–dd/MM/yyyy]` or `{employee} – missed check-in|check-out dd/MM/yyyy` for an employee request.

### Work assignment, attendance and employee requests (LABOR-02, LABOR-04, LABOR-05, LABOR-10)

`WorkAssignment` holds one job period of an employee and day (the first one has no start time, each change of job adds one),
`Attendance` the check-in and check-out of one employee and day with their recording method, `EmployeeRequest` a leave or a missed
check-in or check-out. Hours are worked out when shown (`WorkHoursCalculator`, BR-LABOR-05) from the attendance settings in force
on the day; nothing is recorded in a pay period whose payroll is Finalized (`MSG-LABOR-04`, BR-LABOR-13).
Zone Manager (in the zone of the raft) and Owner, except where marked Owner:

- `GET /api/workforce/assignments?day=`, `GET /api/workforce/lookups?day=`; `POST /api/workforce/assignments` (409 `MSG-LABOR-06`
  asks to move an employee, resend with `moveExisting`), `PUT`/`DELETE /api/workforce/assignments/{id}` until the employee is
  checked in (`MSG-LABOR-07`), `POST /api/workforce/crew-job` (Change job for crew, 204).
- Work with no raft (decision of 17/11/2026, OMTS-227): `POST /api/workforce/assignments`, `PUT .../assignments/{id}`, `POST .../crew-job` and `POST .../crew-start` take `zoneId` instead of `raftId` (the nursery is a zone);
  a row of the day board then has `raftId`/`raftCode` null and always `zoneId`. The permission is checked on the zone of the assignment. A correction period (`periods[]`) may carry `zoneId` with no `raftId` for a day that already has that zone.
- `POST /api/workforce/assignments/{id}/check-in` and `/check-out` with `qrCode` (the code of `GET /api/me/attendance-qr`, valid
  60 seconds, else `MSG-LABOR-13`) or null to mark by hand; `POST /api/workforce/crew-start`; Staff employees:
  `GET /api/workforce/staff-attendance`, `POST /api/workforce/staff/{employeeId}/check-in|check-out`.
- Owner, or the Zone Manager of the zone (decision of 20/11/2026, `ATTENDANCE` Edit): `GET`/`PUT /api/workforce/attendance/{employeeId}/{day}` corrects times and job periods with a mandatory reason, for any day not in a pay period whose payroll is
  Finalized (409 `MSG-LABOR-04` for everyone, the Owner too), audited as `Attendance.Corrected` with the values before and after. The zone of the day is that of its job periods (a Staff employee, or a day with none: a
  working zone of the employee); a Zone Manager needs the right in every zone the day touches, and in the zone of any raft it moves an employee onto (403 `MSG-GEN-08` otherwise; an Accountant has no attendance right, 403).
  `POST /api/workforce/leave-requests/{id}/review` approves or rejects (a rejection needs a note): the Owner, or a Zone Manager holding `ATTENDANCE` Edit in a working zone of the employee (a request has no zone of its own); applying a missed time
  needs the right in the zones of the day's job periods and of the raft chosen for a seasonal worker with no work that day. `GET /api/workforce/leave-requests` is also read by the Zone Manager (every request, unchanged).
- Work-day plans (`/api/work-plans`, decision of 20/11/2026): `GET /api/work-plans/responsibles?raftId=`, `POST /api/work-plans` and `PUT /api/work-plans/{id}` need `WORK_ASSIGNMENTS` Create (new) or Edit (change) in the zone of the raft, so the
  Owner and the Zone Manager of that zone (another zone: 403). A Zone Manager names itself as the responsible (`responsibles` offers it only itself; another name: 400 `Plan responsible`), so its plan is approved at once and is its own to see and staff;
  it changes only a plan it is responsible for, and a plan tied to a trader's purchase request (`purchaseRequestId`) stays the Owner's (403).
- Attendance sheet (`/api/attendance`, Bảng chấm công): `GET /api/attendance/sheet?from=&to=&zoneIds=&search=` (`ATTENDANCE` View, at most 62 days) lists the Employed employees of the caller's zones (narrowed by the zones asked for) with, per day, one card per work-day plan the employee is a confirmed member of (a plan not cancelled), or one card of the day when there is attendance, an absence mark or approved leave with no plan. A card carries the plan (`planCode`, `job`, `raftCode`, `shiftName`, `planNote`), the planned and recorded times, `status` (`Complete`, `Missing` = one time only, `NotChecked` = the plan started and nobody checked in, `ExcusedLeave`, `UnexcusedLeave`, `Upcoming`), and `cong` and `minutes`: the day is worked out as payroll does (`WorkHoursCalculator`, break and rounding of the settings in force, then the hours to công table) and each job's công is shared between the plans of the day by their minutes; a day that is not complete counts 0. The employee totals (`cong`, `minutes`, `hours`) are the sums of the days, so they equal what payroll counts for a per-shift employee. `awaitingRequests` is the badge of the review dialog. Approved leave requests show as `ExcusedLeave` (`fromRequest`) without any row. `PUT /api/attendance/cards` (`ATTENDANCE` Edit in the zone of the card; the Owner always) sets one card: `mark` `Present` with `checkIn`/`checkOut` (`HH:mm`, a check-out at or before the check-in is the next day, none in the future; a `reason` is required when a time differs from both the one recorded and the one the plan or its shift expects, and then the method is Correction, else Manual), or `ExcusedLeave`/`UnexcusedLeave` (tracking only, no pay effect) with a `reason` and a `substituteEmployeeId` from `GET /api/attendance/plans/{planId}/people`; marking leave removes the day's attendance unless the employee also works another plan that day (409 MSG-GEN-09 `SHARED_WITH_ANOTHER_PLAN`). `POST /api/attendance/cards/bulk` gives up to 100 cards the same times (all or none), `POST /api/attendance/cards/clear` is Hủy chấm công, `POST /api/attendance/cards/move` (`toPlanId`, `at`) starts a job period on another plan of the same day the employee is confirmed on, so the hours are split per plan for pay. Days in the future or in a locked pay period are refused (`MSG-LABOR-04`). The absences are the `AttendanceAbsences` table (one per employee, day and plan, or one for the whole day). `GET /api/attendance/history?employeeId=&day=` lists the audit events of the attendance of that day (record events and the `AttendanceSheet.*` events) with time, action, method (QR / Thủ công / Yêu cầu Mini App), who and content. `GET /api/attendance/requests?statusId=&types=&search=&sentFrom=&sentTo=` lists requests (default: awaiting, approved and rejected) with the plans of the day of a missed time; `POST /api/attendance/requests/review` decides up to 100 on their own with the rules of `POST /api/workforce/leave-requests/{id}/review` and answers one outcome each.
- The employee linked to the caller's account (`Employee.AccountId`): `GET /api/me/workforce?from=&to=` (at most 62 days),
  `GET /api/me/attendance-qr`, `POST /api/me/leave-requests` (leave, or `type` MissedCheckIn / MissedCheckOut with `day` and
  `requestedTime`), `DELETE /api/me/leave-requests/{id}` (cancel while Awaiting review).



### Cultivation (care) log type (27/11/2026)

- A cultivation log has `logType`, one code of: `FEEDING` (Cho ăn), `CLEANING` (Vệ sinh bè/lồng), `INSPECTION` (Kiểm tra), `DISEASE` (Phòng/trị bệnh), `REPAIR` (Sửa chữa), `OTHER` (Khác). The labels belong to the clients; the API only sends and stores codes.
- Record (`POST /api/cultivation-cycles/{cycleId}/cultivation-logs`), correction (`PUT /api/cultivation-logs/{logId}`) and the TRACE-03.1 log correction take the multipart field `logType`. Missing or blank = `OTHER` on a new log; a correction that sends none keeps the log's current type (the mobile app does not send it yet);
  spacing and letter case are ignored; any other value = 400 MSG-GEN-01 naming `LogType` (listed with the other invalid fields).
- Every log view (`GET /api/cultivation-cycles/{cycleId}/cultivation-logs`, `GET /api/cultivation-logs/{logId}`, the save answers, the logs of the cycle progress and of the TRACE-03 correction read) has `logType`.
  The list takes the optional query `logType` (same codes, any letter case): only logs of that type, still latest visit first; absent or blank = all; unknown = 400 MSG-GEN-01 on `LogType` (after the access check).
- Column `CultivationLogs.LogType` (`nvarchar(20)`, not null, default `OTHER`): logs saved before the column existed are `OTHER`. The audit snapshot (`CultivationLog.Created/Corrected/Removed`, TRACE-03) holds `LogType` beside `VisitDate`, `Notes` and `Photos`, so a change of type alone is a correction row.
  A log still carries no code of any cycle or raft.

### Care logs and material usage on a raft with no open cycle or a Discontinued raft (27/11/2026)

- A cultivation log belongs to a raft: `CultivationLogs.RaftId` (not null, backfilled from the cycle of every log saved before) and `CycleId` (now nullable). Index `(RaftId, VisitDate)`.
- The cycle of a log is worked out from `visitDate` as material usage does (BR-CYCLE-03): not after today; a date inside the raft's Open cycle = that cycle; a date inside a Closed cycle (the close day included) = 409 MSG-GEN-09 naming the cycle with the details `cycleId`
  (the same answer as a material usage on that date); a date in no cycle = `cycleId` null. A correction (`PUT /api/cultivation-logs/{logId}`) applies the rule again to the new date, so a log can enter or leave the Open cycle; a log whose cycle is Closed stays locked (409 MSG-GEN-09
  on correct and remove, `canCorrect` false; after the close only TRACE-03 changes it). The cycle route (`POST /api/cultivation-cycles/{cycleId}/cultivation-logs`) is unchanged: the cycle must be Open and the date from its start date to today.
- `GET /api/rafts/{raftId}/cultivation-logs[?logType]` answers every log of the raft, in every cycle and in none, latest `visitDate` first, then latest recorded first, as the cycle list does (same `CultivationLogView`).
  `POST /api/rafts/{raftId}/cultivation-logs` takes the multipart body of the cycle route and answers 201 `{ log, message, messageCode }`. Both use the `CultivationLogs` function of the zone of the raft (403 MSG-GEN-08 otherwise, 404 for an unknown raft).
- Every log view has `raftId`, `cycleId` (null when the log has no cycle) and `cycleStartDate` (`yyyy-MM-dd`, null with `cycleId`). TRACE-03 corrects only logs of a Closed cycle: a log with no cycle answers 409 MSG-GEN-09 there (correct it with `PUT /api/cultivation-logs/{logId}`).
- Raft status for care logs and material usage (record, correct, move, remove, and the flags `canCorrect`, `canRecord`, `canEdit`): the raft In Use or Discontinued, and its zone In Use. A Discontinued raft keeps its repair records and can be turned back on afterwards; a Discontinued zone is still read-only (MSG-GEN-09).
  Cycles, seeding, harvest and the other writes keep the old rule (raft In Use).

### Cross-raft cultivation log list (the "Nhật ký" screen, 27/11/2026)

- `GET /api/cultivation-logs?zoneId&raftId&logType&from&to&search&sortBy&sortDir&page&pageSize` answers `{ items, page, pageSize, total }`; `items` are the same `CultivationLogView` as everywhere, ordered `visitDate` desc, then `recordedAt` desc, unless sorted.
- Sort (over the whole result, in SQL): `sortBy` is one of `visitDate` (default), `zone` (zone code), `raft` (raft code), `logType`, `recordedBy` (the recorder's display name) or `recordedAt`, any letter case; `sortDir` is `asc` or `desc` (default), any letter case.
  Blank = the default. Any other value = 400 MSG-GEN-01 naming `SortBy` or `SortDir` (after the access check). Ties always fall back to `recordedAt` desc, then `id` desc, so a page boundary never repeats or skips a log.
- Every log view now also has `zoneId`, `zoneCode`, `zoneName` (beside `cycleId`, `raftId`, `raftCode`).
- `from` and `to` are visit dates (`yyyy-MM-dd`), inclusive, each optional; `to` before `from` = 400 MSG-GEN-01 on `To`. `logType`: same codes and rules as the cycle list (unknown = 400 on `LogType`). `search`: text in the raft code or the notes
  (a `LIKE` with `%` and `_` escaped, so they match themselves), at most 100 characters (else 400 on `Search`). `page` from 1, `pageSize` clamped to 1-100 (default 20). `raftId` matches the raft in every cycle it had.
- Access is the rule of reading a cycle's logs (`CultivationLogs` View, zone-scoped): with no `zoneId` the list holds the logs of every zone the caller may read (an Owner: all); a `zoneId` the caller cannot read, or a caller who reads no zone, = 403 MSG-GEN-08. The refusal comes before any filter error.
- Reads: the count, the page (logs with their cycle, raft and zone in one query) and one read for the photos of the page; the recorders' names are read once for the page.

### Employees on nursery, seeding and harvest records (OMTS-227, 17/11/2026)

- Nursery batch (`POST /api/zones/{zoneId}/nursery-batches`, `PUT /api/nursery-batches/{id}`), seeding session (`POST .../seeding-records`, its correction) and harvest lot take the form field `crew`: one field per employee id,
  optional, at most 100, each an Employed employee of the cooperative (else 400 on `Crew`). Absent = the crew is unchanged (none on a new record); `replaceCrew=true` with no `crew` field clears it.
  Every read and save answer has `crew: [{id, code, name}]` on the nursery batch, the seeding record and the harvest lot view. Tables `NurseryRecordEmployees`, `SeedingRecordEmployees`, `HarvestRecordEmployees` hold only the ids.
- Automatic work assignment: after a save that names new employees, the saved answer (`NurseryBatchSaved`, `SeedingRecordSaved`, `HarvestLotSaved`) carries `crewAssignment: { created, skipped: [{ employeeId, reason }] }`
  (absent when no employee was added). It is a step after the save, so a record stays saved whatever happens. Job type by name: nursery `Ươm` in the zone of the batch, seeding `Treo giống` on the raft, harvest `Thu hoạch` on the raft; date = today, only
  when the record is of today. `reason`: `PastDate`, `AlreadyAssigned` (never moved), `NoPermission` (no work-assignment Create in the zone), `JobTypeNotInUse`, `Left`, `Failed` (locked pay period, raft no longer In Use, lost race). No attendance is created.

#### Completing the records with a crew, and the crew's work time (OMTS-227, 17/11/2026)

- Gated completions: `POST /api/nursery-batches/{id}/complete` (day = start date of the batch), `POST /api/cultivation-cycles/{cycleId}/seeding-complete` (day = date of each seeding session of the cycle),
  `POST /api/rafts/{raftId}/lanes/{n}/finish-harvest` and `POST /api/rafts/{raftId}/finish-harvest` (the crews of the lots that include the lanes, day = harvest date of each lot) and `POST /api/harvest-lots/{id}/close`.
- Rule (`RecordCrewAttendance`, one service for all): an employee of the crew who HAS a work assignment (zone or raft) on the day of the record must have `CheckOutAt` set. No assignment that day (back-dated record, skipped when saved) never blocks.
- Refusal: 409 `MSG-LABOR-37` with `reasonCode: "ATTENDANCE_OPEN"`, `confirmFlag: "ownerApproved"` and `employees: [{ id, code, name, checkedIn }]`. Override, Cooperative Owner only (403 for anyone else): resend with `ownerApproved: true` and
  `approvalReason` (1-1000 characters, else 400 on `ApprovalReason`); the audit log gets `Record.CompletedWithOpenAttendance` with the reason and the employees left open. Nursery: form fields; the others: JSON body
  (the single-lane finish takes an optional body; `approvalReason` is apart from the leftover `reason` of the lot close).
- Views: each `crew` member of the nursery batch, seeding record and harvest lot gets `work: { checkedInAt, checkedOutAt, minutes } | null` (the attendance of the record's day; minutes = raw time between check-in and check-out, no break, no rounding, null until the
  check-out) and `attendance`: `NotAssigned` | `NotCheckedIn` | `Working` | `Done`. `GET /api/workforce/lookups` employees get `assignment: { zoneId, raftId, raftCode, jobTypeId, job } | null` (the latest job period of the day).
- Pay: a zone-level assignment is paid like any other: hours come from Attendances x job periods (`WorkHoursCalculator`, no raft needed) at the rate of the job type in force.

### Seed catalogue, seed receipts and seed lots (PM decisions of 17/11/2026)

- One table keeps the farming input items; the Giống and Vật tư screens are two views of it: `GET /api/farming-input-items/search?group=Seed` (or `Material`, `Other`). A **Seed item needs a product** ("Loại hàu bán ra"): create and update answer 400 MSG-GEN-01 on `Product` when `productId` is missing, unknown, deleted or not In Use; the other types ignore `productId`. The item view carries `product { id, code, name }` beside `productId` and `productName`. The item detail also carries `productLocked`: true once the Seed item is on a line of a Completed receipt or in any nursery batch or seeding record; the update then refuses a different product with 400 MSG-GEN-01 on `Product` (hint `The oyster of a seed in use cannot change`), and a Seed item that has no product yet can still be given one. The item import (`POST /api/farming-input-items/import`) rejects Seed rows (the file has no product column): seed items are added one by one. `GET /api/products/{id}` adds `sourceSeeds [{ id, code, name }]`: the Seed items that name the product, by code (empty for a trader).
- **Receipt kind.** A purchase receipt has `kind` `Seed` or `Supply` (Material and Other items), set when it is created and never changed: the `kind` of the create body, else the kind of the first line that has an item, else Supply. Every line must match it, else 400 MSG-GEN-01 on `Lines` with `hint` "A seed receipt holds only seed items" or "A supply receipt holds no seed item" (create, Draft save, complete and the edit of a Completed receipt). A saved Draft or a Completed receipt may send `kind` only as it is stored (else 400 on `Kind`). `GET /api/purchase-receipts?kind=Seed|Supply` filters; the receipt view and the list rows carry `kind` and, for a Completed Seed receipt, `seedState` (the combined state of its seed lots); a line of a Completed Seed receipt carries `seedLot { state, remainingQty }`. The copy of a receipt keeps its kind. The migration gives `Seed` to every receipt with a Seed line and `Supply` to the others; a receipt that mixed both (none in the development data) becomes Seed and keeps its lines (the migration prints their count).
- **Purchase returns** take the kind of their receipt: `GET /api/purchase-returns?kind=Seed|Supply`; the view and the rows carry `kind`. A return without a receipt may not mix seed items with the others (400 MSG-GEN-01 on `Lines`); its kind is that of its items.
- **One cycle, one kind of oyster.** A seeding session whose seed item sells as another product than the cycle is refused: 400 MSG-GEN-01 on `Seed lot` with `hint` "The seed grows another oyster than the cycle" (a seed item with no product never matches a cycle that has one). A cycle with no product takes the one of the seed of its first session. Changing the nursery batch of a cycle (only before its first seeding) to a batch of another product is refused the same way. A correction keeps the lot the session already has.
- **A harvest lot holds one product**, the oyster of its cycle: `productLines` has at most one line (400 MSG-GEN-01 on `Product lines` otherwise), of the product of the cycle (400 MSG-GEN-09 `HARVEST_PRODUCT_MISMATCH` otherwise). When the cycle has a product and the form sends no line, the line is built from `cageCount` and `estimatedKg` (cages times the kg of a lồng of the product when no kg are sent); a correction of a lot that has its line does the same.
- **Seed lots** (`PURCHASE_RECEIPTS` View, and Export for the export; receipts are not zone-scoped): a seed lot is a Seed line of a Completed receipt. `GET /api/seed-lots` takes `from`, `to` (date received), `supplierId`, `itemId`, `zoneId` (lots received for the zone or used in it), `state` (one or several, comma separated), `search` (receipt code, seed lot code `PN000123-1`, supplier lot code, item code or name), `page`, `pageSize` (at most 100), `sort` (`code` default, `receivedAt`, `remaining`), `sortDir` (`desc` default) and answers `{ items, total, page, pageSize, totals, stateCounts }`. Each item: `id` (the receipt line), `seedLotCode`, `receiptId`, `receiptCode`, `receivedAt`, `supplier`, `item`, `product?`, `unitName`, `receivedQty`, `returnedQty`, `nursingQty`, `nurseryLossQty`, `seededQty`, `issuedOtherQty`, `remainingQty`, `availableQty`, `state`, `lastUsedAt?`. Quantities are in the base unit of the item: nursing = pieces in Nursing batches plus the pool left in Completed ones; nursery loss = pieces that did not survive plus what a close wrote off; seeded = hung directly or from the nursery; issued = Completed manual issues and disposals; remaining = received - returned - seeded - nursery loss - issued (in the nursery or in the stock); available = remaining - nursing. **State** (derived, never stored): while something remains, `Nursing` when the nursery holds pieces, `PartlySeeded` when some was seeded, lost or issued, else `Unused`; once nothing remains, `FullySeeded` (seeded, nothing returned or issued; a loss in the nursery is allowed), `FullyReturned`, `FullyLost` (only lost or issued) or `UsedUp` (any other mix). `GET /api/seed-lots/{lineId}` is the row plus `nurseryBatches`, `seedings`, `returns`, `issues`, `cycles` and `harvestLots`; `GET /api/seed-lots/export` is the list as .xlsx. **Harvest and sales figures (SEED-01, 18/11/2026)**: each item of the list page and the detail also carries `harvestedKg`, `soldKg`, `returnedFromSaleKg` and `figuresEstimated` (new fields only; `state` and `stateCounts` stay, the web screen no longer shows them; the export does not carry the new fields). They are the kg of the cycles the lot was hung in: a harvest lot counts its weighed kg, else its estimated kg; `soldKg` = invoiced - returned (cancelled invoices ignored, corrected ones at the latest kg, as `LotSalesFigures`); `returnedFromSaleKg` = kg on sales returns that are not cancelled. A cycle fed from a nursery batch has one lot and gives it all its kg; a cycle seeded from several lots shares its kg in proportion to the pieces each lot hung in it. `figuresEstimated` is true when a cycle is shared or a harvest lot is not weighed yet. Worked in three set queries per page (seeding of the cycles, harvest lots of the cycles, sales of those lots), no query per lot.

### Input VAT on purchase receipts and returns (owner decision of 28/11/2026)

The farm sells oysters, which are not subject to VAT (KCT), so the VAT paid on supplies is never deducted: it is part of what the goods cost. The rates are a list the Cooperative Owner manages (see "VAT rates" below): a seeded KCT (system, no percent), 0%, 5%, 8% and 10% (the default). A purchase line keeps a snapshot of the rate it took (`vatRateId`, `vatRateName`, `vatPercent`), all `null` on a line made before this change (read as no VAT); `vatPercent` is also `null` on KCT.

- **Items.** The item view and list rows carry `purchaseVatRateId`, `purchaseVatRateName` and `purchaseVatPercent` (`null` on KCT). A new Material or Other item gets the default rate unless the body sends `purchaseVatRateId` (an active rate; 400 MSG-GEN-01 on `Purchase VAT rate` otherwise); an update that leaves it out keeps it. A Seed item is always KCT and the field sent for it is ignored. `GET /api/farming-input-items/search?purchaseVatRateId=<guid>` filters. `POST /api/farming-input-items/purchase-vat-rate` (the route `/api/input-items/purchase-vat-rate` reaches the same action) with `{ itemIds, vatRateId }` sets the rate of 1 to 500 items (Owner only, one audit entry per changed item) and answers `{ updated }`; 400 MSG-GEN-01 on `itemIds` when the list is empty, longer than 500, names an unknown item or a Seed item, and on `vatRateId` when the rate is missing, unknown or inactive. It never touches a receipt. The item import and export have the column "VAT mua vào (%)", which holds the rate name (import matches an active rate by name regardless of letter case; a bare number such as `10` finds `10%`).
- **Receipt lines.** A line input may send `vatRateId` (an active rate; 400 MSG-GEN-01 on `Line n VAT rate` for an unknown or inactive one, unless it is the rate the stored line already has); left out, a new line takes the current percent of the rate of its item, and a kept line of the same item in the edit of a Completed receipt keeps the rate and the percent it took (so editing an old receipt does not tax it, and editing the percent of a rate later does not change it). Sending back the same `vatRateId` a kept line has also keeps its percent. A Seed line is always KCT. The line view carries `vatRateId`, `vatRateName`, `vatPercent` and `vatAmount` = (`lineAmount` less its share of the receipt `discount`, prorated by line amount) × `vatPercent`, rounded half up to the dong; the receipt view and list rows carry `vatTotal` = Σ `vatAmount`. The VAT of a Draft is worked out at each save, so it follows the discount; a Draft save takes the current percent of the rate.
- **What the supplier is owed includes the VAT.** `payable` = `total` − `discount` + `vatTotal`; `total` stays the goods. The supplier debt, the unpaid-receipt queue (`remaining`, with `vat` on each row), the part of a payment set against a receipt, the supplier statement, the purchased total on the supplier list, the supplier history and the net total of the receipt list all use it. The list totals carry `receiptsVat` and `returnsVat`, and `netTotal` includes them.
- **Cost.** A receipt posts each base unit at its net price × (1 + `vatPercent`): the item cost (Fixed or Average), `lastPurchasePrice` and the "Giá GD" of the stock card include the VAT. Editing a Completed receipt undoes its rows at the old price and posts the new ones, like a price edit.
- **Returns.** A return line copies the snapshot (`vatRateId`, `vatRateName`, `vatPercent`) of its receipt line (a return without a receipt takes the current rate of the item); the input has no rate. `vatAmount` = `returnValue` × `vatPercent`, half up. The return view and rows carry `vatRefund`; `netValue` = lines − discount + `vatRefund` is what it lowers the debt by and the most that can be paid back for it (400 MSG-GEN-01 on `Refund amount` above it); the receipt's `returned` includes the VAT given back. The return posts to the stock at its price with the VAT.
- **Purchases report.** `receivedValue` and `returnedValue` stay the goods without VAT (lines less discount); groups and totals add `receivedVat`, `returnedVat`, `vatAmount` (received less returned) and `goodsValue` (`receivedValue` − `returnedValue`); `netValue` = `goodsValue` + `vatAmount` is what the supplier is owed for the period; the documents of a group carry `value` (goods) and `vatAmount`. The export adds the columns VAT and Goods value.
- **Old rows.** The migration `VatRateCatalogue` creates the list, gives every item the seeded rate of its old enum value (Seed items `KCT`, the others the rate they had, `10%` for the ones made before this change) and every receipt and return line the rate, the name and the percent of its old value (a line with no rate stays with none; `VatAmount` is not touched), so their totals and every debt stay as they were.

#### VAT rates (settings "Thuế GTGT", owner decision of 28/11/2026)

`/api/vat-rates`. Read by whoever may read the item catalogue (view purchase receipts, supplier payments or cultivation cycles); every write is Cooperative Owner only (403 MSG-GEN-08) and audited.

- `GET` answers `[{ id, name, percent, isExempt, isSystem, isDefault, active, sortOrder, itemCount, rowVersion, isSalesDefault, productCount }]`, active rates first and then by `sortOrder`; `?active=true` keeps the active ones. `percent` is `null` only on KCT; `itemCount` counts the items that are not deleted; `isSalesDefault` marks the rate new products and order lines start with; `productCount` counts the products that are not deleted with the rate as their sales VAT rate. The one list is used for input VAT on purchases and output VAT on sales.
- `POST` `{ name, percent }` (name 1-50 characters, unique regardless of letter case, 409 MSG-GEN-02 on `Name`; percent 0-100 with at most 2 decimals, 400 MSG-GEN-01 on `Name` or `Percent`).
- `PUT /{id}` `{ name, percent, rowVersion }`. The new percent applies to documents made afterwards; lines already made keep theirs. 409 MSG-GEN-09 (`reasonCode` `VAT_RATE_SYSTEM`) on KCT.
- `POST /{id}/default`: the rate new supply items start with; must be active and not KCT (409 MSG-GEN-09, `VAT_RATE_EXEMPT_NOT_DEFAULT` or `VAT_RATE_INACTIVE_NOT_DEFAULT`). The previous default is cleared.
- `POST /{id}/sales-default`: the rate new products and order lines start with ("mức thuế bán ra mặc định", KCT until changed); KCT is allowed, an inactive rate is 409 MSG-GEN-09 `VAT_RATE_INACTIVE_NOT_SALES_DEFAULT`. The previous one is cleared; audit `VatRate.SalesDefaultChanged`.
- `POST /{id}/deactivate` `{ replacementId, rowVersion }` answers `{ rate, movedItems, movedProducts }`. `replacementId` is required while items or products have the rate (400 MSG-GEN-01 on `replacementId`) and must be an active rate other than this one; every item and every product with the rate (deleted ones too) moves to it. 409 MSG-GEN-09 `VAT_RATE_SALES_DEFAULT_NOT_DEACTIVATED` on the sales default rate. 409 MSG-GEN-09 on KCT (`VAT_RATE_SYSTEM`) and on the default rate (`VAT_RATE_DEFAULT_NOT_DEACTIVATED`: pick another default first).
- `POST /{id}/activate`.
- Audit: `VatRate.Created`, `VatRate.Updated` (name and percent before and after), `VatRate.DefaultChanged`, `VatRate.SalesDefaultChanged`, `VatRate.Deactivated` (with `MovedItems` and the replacement), `VatRate.Activated`.

### Output VAT on sales (owner decision of 30/11/2026)

Prices are **without VAT**. Every product has a sales VAT rate (`salesVatRateId`; `salesVatRateName` and `salesVatPercent` read-only on the product view and detail, `null` percent on KCT; hidden from a trader): an update that leaves `salesVatRateId` out keeps it, a new product takes the sales default rate (see "VAT rates"), an unknown or inactive rate is 400 MSG-GEN-01 on `VAT rate`.

- **Lines.** An order line and an invoice line keep a snapshot of the rate they took (`vatRateId`, `vatRateName`, `vatPercent`) and `vatAmount` = `amount` x `vatPercent` / 100, half up to the dong per line (KCT and 0% give 0). A line input may send `vatRateId` (an active rate; 400 MSG-GEN-01 on `Line n VAT rate` for an unknown or inactive one, unless it is the rate the stored line, or the order line it delivers, already has). Left out: an order line keeps the rate the saved line of the same product and unit has, else takes the product's; an invoice line keeps the rate of the saved line of the same product and unit (edit), else takes the one of the order line it delivers, else the product's. Editing a rate or a product never changes a document that exists.
- **Totals.** Documents carry `subtotal` (the goods, without VAT), `vatTotal` (the sum of the line VAT) and `total` = `subtotal` + `vatTotal` - discount (invoice: + other charges - price cuts, never below 0). The discount, the other charges and the price cuts apply to the total with VAT and do not change the VAT; the discount of an order still cannot pass its `subtotal`. The invoice draft (`GET /api/sales-orders/{id}/invoice-draft`) adds `vatTotal` and the VAT of each proposed line.
- **Money that follows.** Customer debt, payments, the advance, Pay later, the VietQR amount (`toPayAmount`, the pending sale), returns (`value` = the whole invoice total with its VAT; returns are of a whole invoice), the invoice message, the end-of-day report (goods and revenue include the VAT), the financial report (`revenue` = goods + VAT + other charges), the sales performance report (per-product amounts include the VAT) and the exports (a VAT row and columns) all use the total with VAT. The stock ledger and the price trends keep the price without VAT.
- **Old rows.** The migration `CashBankReceivingAccountAndOutputVat` gives every order line and invoice line KCT (`vatAmount` 0) and every product KCT, so every existing total stays as it was. A sale awaiting its VietQR transfer kept before this change has no VAT fields and reads as KCT.

### Audit log

Every create, edit and status change writes one `AuditEvent` in the same save as the change (GBR-02, NFR-02): who acted
(an account, an employee of the employee app, or the system when neither is set), when, the action
(`FarmingZone.Updated`, `Account.StatusChanged`…), the record (type, id, code), the zone, the reason and the values
before and after. Fields that may hold a password, a code or a token are removed when the row is written and again
when it is shown. Events are never edited or deleted and no job cleans them up (kept at least 5 years).

Only the Cooperative Owner searches it (ACCOUNT-10, BR-ACCOUNT-13); every other caller gets 403 MSG-GEN-08:
- `GET /api/audit-events`: newest first, paged (`page`, `pageSize` up to 100). `from`/`to` are Vietnam dates, both
  included: the last 30 days by default, at most 5 years, else MSG-GEN-01. Filters: one person (`actorAccountId`,
  `actorEmployeeId` or `system=true`), `action` and `recordType` (exact values), `recordCode` (codes starting with it),
  `zoneId`. No match: 200 with an empty page and MSG-GEN-10 in `message`.
- `GET /api/audit-events/facets`: the actions, record types and people to offer in the filters.
- `GET /api/audit-events/{id}`: the event with `before` and `after` (JSON).
- `GET /api/audit-events/{id}/record`: the record of the event as it is now, or 404 MSG-ACCOUNT-22 when it no longer
  exists (its events stay in the log).

### Record history ("Lịch sử" of a record, 27/11/2026)

`GET /api/{harvest-lots|seeding-records|material-usages|cultivation-logs|nursery-batches|cultivation-cycles}/{id}/history` answers `{ recordType, recordId, recordCode, entries[] }`, the oldest event
first, built from the audit snapshots; the shape did not change. Every text in it is Vietnamese (`RecordHistoryLabels`, `RecordHistoryValues`):
- `actionLabel`: every action of the six record types has a name ("Công khai truy xuất", "Kết thúc lô", "Cân lại lô", ...); an action nobody named is "Thay đổi", never the English code. `reason` is told
  in words when the system wrote a code (a lot reopened by a cancelled invoice), a reason someone typed stays as typed.
- `changes[].label` and `unit`: every field written by a record type has a label (a unit test lists the fields of the snapshots and of the publish, withdraw, weigh, close and trace correction events and fails
  on a field with none); a field of a later version shows as "Thông tin khác". The figures kept under `Summary` in the close of a cycle are fields of their own.
- `changes[].from` and `to` are texts as a reader writes them: dates `dd/MM/yyyy`, times `dd/MM/yyyy HH:mm` in Vietnam, numbers with a decimal comma and a point between thousands (the unit is in `unit`,
  not in the text), Có/Không, coded values in Vietnamese (`OPEN` "Đang mở", `CLOSED` "Đã kết thúc", `NotPublished` "Chưa công khai", `SoldWholeLot` "Bán hết lô", the log types), photos as "n ảnh".
- A reference to another record is named by its code or name (the closing invoice by its code, a product, the person in charge); an id that cannot be named is left out, never printed.
- An event with no values before (a creation) lists only the fields that have a value, with `from` null; an event with no values after (a removal) lists the values the record held. A field that is
  empty before and after never appears, so there is no "— → —".

### Receiving bank account = a Sổ quỹ bank account (DEBT-01, owner decision of 30/11/2026)

Bank accounts are added and edited only in the cash book (`/api/cash-accounts`; a bank account number is 1 to 19 letters or digits, as on a customer profile). "Ngân hàng nhận tiền" chooses **one active Bank account of the cash book with a bank of the bank list** as the account the VietQR codes and the bank notifications pay into; `Cooperative.ReceivingCashAccountId` points at it (the old owned columns were copied into the cash book by the migration `CashBankReceivingAccountAndOutputVat`, which also made the cash account where none matched).

- `GET api/cooperative/receiving-bank-account` (Cooperative Owner) answers `{ account: { cashAccountId, bankBin, bankName, accountNumber, accountHolderName, acceptedAt } | null, rowVersion }`. `PUT` takes `{ cashAccountId, confirmAccount, rowVersion }`: 400 MSG-GEN-01 on `Cash account` for an unknown, inactive, e-wallet or otherwise unusable account; the Payment Notification Service is asked every time (409/503 MSG-DEBT-02); without `confirmAccount` the answer is 409 MSG-DEBT-01 (as before); with it the account is saved (MSG-GEN-05, `acceptedAt` is the time of the latest answer).
- `GET api/cash-accounts` carries `isReceivingAccount` on each account. The receiving account cannot be deleted or put out of use (409 MSG-CASH-01) and its kind, bank, number and holder name cannot be changed (409 MSG-CASH-03: the service accepted them as they are; choose another receiving account first). The note can be edited.
- Receipts of the VietQR codes, the bank notifications (`POST api/dev/payment-notifications`) and the checkout payments post into that cash account.

### VietQR sale and bank notifications (SALE-05 steps 7-8, GFR-08, API-13)

- `POST /api/sales-invoices` with `payment.rest = "VietQr"` (all of the total, or the rest after `cashAmount`; a walk-in customer
  too) answers **202** with the sale awaiting its transfer: `{ code, status: "Awaiting", zone, customer, walkInCustomer, total,
  cashAmount, toPayAmount, receivedAmount, vietQr: { payload, bankBin, bankName, accountNumber, accountHolderName, amount,
  content }, createdAt, createdBy, invoiceId, invoice, endedAt }`. The code (HD…) is given now and kept (BR-SALE-08); nothing is
  saved yet: no invoice, payment, debt or lot close. `payload` is the EMVCo text the client draws as the QR image, made again on
  every read for the receiving bank account set at that time. Without a receiving bank account: 409 MSG-SALE-13. The questions
  (MSG-SALE-10/11/12) and `deduplicationKey` work as for any sale (the same key answers the same 202, or the 201 once saved).
- `GET /api/sales-invoices/pending/{code}` is the poll of the port (every 2–3 s): `Awaiting`, then `Completed` with `invoice`
  (the saved invoice and MSG-SALE-06, e.g. "Invoice HD000123 is completed: 8,000,000 VND received by VietQR; 4,000,000 VND
  collected in cash."); the end of the sale then goes on with `POST /api/sales-invoices/{id}/finish`. `GET
  /api/sales-invoices/pending` lists the sales still Awaiting in the caller's zones (an app that was closed finds its sale again).
- `POST /api/sales-invoices/pending/{code}/change-payment` `{ payment }` (Cash, part in cash with Pay later, or Pay later; not
  VietQR) saves the invoice under the same code as a new sale at the port (201, same questions); status `PaymentChanged`.
- `POST /api/sales-invoices/pending/{code}/stop` `{ confirmed }`: without `confirmed: true`, 409 MSG-SALE-14 (`confirmationField`
  = `confirmed`); with it, status `Stopped`, nothing saved but the audit row `SalesInvoice.SaleStopped` (record code = the code,
  reason "Stop sale").
- These need SALES_INVOICES Create in the zone of the sale (the Zone Managers of the zone and the Owner; others 403). A sale that
  already ended answers 409 MSG-GEN-09 with `status` and `invoiceId`. A pending sale lasts until the end of its business day: the daily job stops it
  automatically (PM answer of 12/11/2026, see Background jobs). Its harvest lots cannot be
  removed meanwhile (HARVEST-01.1: 409 MSG-GEN-09 "… is on a sale awaiting its transfer"), and the daily close (GFR-05) leaves its kg out of
  the leftover kg it records, because the transfer invoices them on the closed lot; a sale of an earlier day is already stopped when the close runs.
- `POST /api/integrations/payment-notifications` (API-13) is anonymous and rate limited (`RateLimits:PaymentNotificationsPerMinute`,
  256 KB): a notification the adapter does not find authentic answers 401. The fake adapter's format is
  `{ "transactions": [ { "bankReference", "accountNumber", "amount", "content", "occurredAt", "direction": "In" | "Out" } ] }`,
  signed as `X-Omts-Signature: sha256=<hex of HMAC-SHA256(raw body, Payments:Fake:WebhookSecret)>`. 200 lists for each transfer
  `{ bankReference, outcome, paymentCode, invoiceCode, reason }`; 400 for a body it cannot read; 5xx when the save failed, so the
  service retries. Each transfer is recorded once per bank reference (unique index on the reference of VietQR payments, so also
  when the service reports it twice at once), and not at all when the Accountant already recorded a payment with that reference
  that is not cancelled (the reference trimmed, as MSG-DEBT-05 compares it): `AlreadyRecorded` names the payment already recorded.
  A transfer time before 2000 or more than a day ahead is `Invalid`. A sale that can no longer be saved when its transfer arrives
  (a record it names is gone) never fails the notification: it is stopped by the system (audit `SalesInvoice.SaleStopped`, the
  reason says why) and the transfer is kept `WithoutCustomer`.
- What a transfer becomes (GFR-08), a customer payment with the method VietQR code of the invoice, Awaiting confirmation,
  recorded by the system (audit actor: the system), with the amount, bank reference and time reported:
  - `Ignored` (nothing recorded): `Outgoing`, `NotTheReceivingAccount` (another account, or the account before a change,
    BR-DEBT-01), `NoInvoiceCode` (no `HD` + 6 to 12 digits in the content, not glued to letters before it; case and a separator after HD are tolerated),
    `Invalid`.
  - `PaidInvoice`: a saved invoice has the code (a later payment of a Pay later invoice, a sale whose payment method was changed,
    a cancelled invoice): a payment of its customer (none for a walk-in invoice) that covers it first.
  - `CompletedSale`: the sale awaiting it, when the amount is at least `toPayAmount`, is saved Completed, Pay now, at the prices
    shown, with the transfer (its whole amount) and the cash part as its two payments, the lots closed (one closed meanwhile stays
    as it is) and MSG-SALE-08 to the Owners; the invoice and its cash are the Zone Manager's (creator, collector, audit actor).
  - `WithoutCustomer`: no saved invoice has the code (Stop sale, an unknown code, or less than the sale awaits, which then keeps
    waiting and shows it in `receivedAmount`): no customer and no invoice, the code kept in `transferInvoiceCode` of the
    payment, listed Awaiting confirmation for the Accountant (DEBT-02.6). Until DEBT-02.6 (settle: attach to a profile, or pay it back) is available, such a payment cannot be confirmed (409 MSG-GEN-09 "Customer payment PT… is without a customer profile …",
    `needsSettlement: true`), so it stays in the list; it can be cancelled.

### Zalo login of an employee without an account (owner decision of 01/12/2026)

`POST /api/auth/zalo/link`: when the Zalo phone number matches no account but matches exactly one working employee (status `Working`, at most one per number) who has no account, an account is made on the spot: Staff, Active, username `nv` + 8 digits, display name the employee's, the phone verified by Zalo, no password anyone knows and no zone grant (the employee area of the Mini App only), linked to the employee profile (`Account.Created` audit, `Employee.AccountId`); then the link and the session go as for any account. A number with no such employee (none, an employee who left, one who has an account already) is unchanged: 404 `ZALO_PHONE_NOT_FOUND` with `maskedPhone`; a Zalo user already linked to another account is 409 `ZALO_ALREADY_LINKED` and creates nothing.

### Trader payments from the Zalo Mini App (Checkout SDK + payOS, decision of 21/11/2026)

A trader pays one invoice still owed from the Mini App. Zalo requires its Checkout SDK for a payment inside a Mini App, and payOS is the third party (as
`payment-sandbox` tried it). Only the Mini App uses this; the web keeps the VietQR sale and the bank notifications above. Every route is the trader's own
(`[RequireTrader]`, another trader's invoice or checkout answers 404); `Checkout:Provider` unset answers 503 MSG04.

- `POST /api/me/invoices/{invoiceId}/checkout`: what is left to pay on the invoice (`SalesInvoicePaidState.Unpaid`) becomes a customer payment
  Pending transfer into the cash book Bank account of the payOS channel (`Checkout:PayOsBankBin` and `Checkout:PayOsAccountNumber`; unset, the receiving bank
  account) (as `POST /api/customer-payments/pending-transfer`, the note "Thương lái trả qua Zalo Mini App (payOS)",
  the trader as recorder), a payOS link of the same amount whose transfer content is the payment code (only the order code, the amount and that code are sent
  to payOS), and the signed `CheckoutSDK.createOrder` parameters (`checkout`: `amount`, `desc`, `item`, `extradata`, `method` of the custom method,
  `mac`). 201 with the checkout; 200 with the one still being paid (same amount, more than 2 minutes left of its 15); an older one that expired or asks
  another amount is cancelled first (its payment never counted). 409 MSG-GEN-09 for an invoice paid or cancelled; 400 `Cash account` when the cash book has
  no Bank account for it; 503 MSG04 when payOS refuses or does not answer (nothing is saved).
- `POST /api/me/checkouts/{id}/zalo-order` `{ zaloOrderId }`: the order of the `PAY_BY_CUSTOM_METHOD` event; another one replaces it until Zalo accepted a
  report (then 409 MSG-GEN-09).
- `GET /api/me/checkouts/{id}`: polled by the QR screen. `paymentStatusCode` (PENDING_TRANSFER, COMPLETED, CANCELLED), `receivedAmount`, `paidInFull`
  (Completed with at least the amount asked), `expired`, `qr` (the payOS VietQR text, bank, account, holder, amount, transfer content), `zaloReported`.
  The client never decides that the money arrived.
- `POST /api/integrations/payos` (the webhook of the payOS channel; anonymous, rate limited as API-13): 401 unless the signature of
  `Checkout:PayOsChecksumKey` over `data` is right. A notification that is not a payment made (`code` other than "00") or names no checkout (the test payOS
  sends when the webhook is registered) records nothing (200, `ignored`). Otherwise the transfer goes through API-13 with the payment code and the invoice
  code as its content: the payment waiting for it is Completed with what arrived (a short transfer is a part payment), a bank reference already recorded
  records nothing (`AlreadyRecorded`), and money for a payment already cancelled pays the invoice (`PaidInvoice`), so no money that arrived is lost.
- Zalo is told (`custom-callback-payment`, `resultCode` 1, through `Zalo:ProxyUrl`) once the payment is Completed in full and the trader's Zalo order is
  known: right after the notification or the link, then again by the poll and by a job every `Checkout:ReportRetrySeconds` (60) until Zalo accepts,
  at most 30 times. A part payment is never reported as paid.
- The payOS link must pay into that cash book account (a link that pays into another account only logs a warning). Money for a payment already cancelled
  is recorded on the invoice only through the receiving bank account, as API-13 records it; without one it is logged and left to the Accountant.
- Development: `Checkout:Provider` = `Fake` makes up the payOS links and keeps the Zalo reports in memory; the transfer is simulated with
  `POST /api/dev/payment-notifications` and the payment code as `content`, or with a payOS notification signed with `Checkout:PayOsChecksumKey`.

### Settling a payment without a customer (DEBT-02.6)

A transfer held `WithoutCustomer` (no customer, no saved invoice) is marked `needsSettlement: true` in the rows of
`GET /api/customer-payments/awaiting-confirmation` (and `GET /api/customer-payments/{id}`) while it is Awaiting confirmation. The
Accountant or the Owner (`CUSTOMER_PAYMENTS` Edit; Zone Manager and trader 403, anonymous 401) settles it in the same list save as
the confirmations and cancellations, `POST /api/customer-payments/confirmations`, which now also takes `settle`: one entry per
payment, each with exactly one choice (400 MSG-GEN-01 `Settlement` otherwise, with `paymentId`):

- `{ id, customerId, allocations? }` attaches the payment to a customer profile. It is allocated like every other payment:
  `allocations` `[{ invoiceId, amount }]` names the unpaid invoices of the profile it pays (at most what each has left, together at
  most the amount), left out it covers the oldest unpaid invoices first, `[]` only takes it off the debt. It becomes **Completed**
  (confirmed by the caller), counts in the debt of the profile and, with the bank account it arrived in (`cashAccount`), is a line of
  the Bank fund of the cash book. A merged profile is 409 MSG-GEN-09, an unknown one 400 `Customer`; two payments of one list on one
  profile cannot pay the same invoice twice (400 `Allocation n`, naming the payment).
- `{ id, payBack: { paymentDate, method, bankReference?, note?, confirmDuplicateBankReference?, cashAccountId? } }` pays all of it
  back: the payment becomes **Completed** with no customer and a money paid back of the same amount is recorded (Completed, no
  customer, `paidBackForPaymentId` = the payment, collected by the caller). `method` is `Cash` (the Cash fund) or `OtherTransfer`
  (needs `bankReference`, MSG-DEBT-05 when a payment that is not cancelled has it, also an earlier pay back of the same list; leaves
  the Bank account `cashAccountId`, by default the one the transfer arrived in). `paymentDate` is not after today and **not before the
  date of the transfer**; invalid fields are named (`Payment date`, `Method`, `Bank reference`, `Cash account`, `Note`). Both lines are in
  the cash book and no customer debt moves.

200 answers the list as before plus `settled: [{ payment, paidBack, debtAfter }]` (`debtAfter` null when paid back; it is the profile's debt after the whole list, so two payments of one profile show the same number). Only payments
still Awaiting confirmation can be named: a settlement sent again, or lost to a parallel save (row version, unique index on the money
paid back), is 409 MSG-GEN-09 naming the payment and applies nothing twice. A payment that is not marked (already on a profile, cash at
the port) is 409 MSG-GEN-09 too. One MSG-DEBT-03 goes to the Owners for the whole list (BR-DEBT-06): `settled_codes`, `settled_count`,
`settled_more_count`, `settled_amount` join the confirmed and cancelled ones, `amount` covers all three, and `debts` also lists the
profiles a payment was attached to. Audit: `CustomerPayment.Settled` (settlement kind, profile, bank account, parts, money paid back),
`CustomerPayment.Recorded` on the money paid back. Money paid back is cancelled with `POST /api/customer-payments/{id}/cancel`: the
payment it settled goes back to Awaiting confirmation, out of the cash book, marked again (audit `CustomerPayment.SettlementUndone`);
while money paid back stands, cancelling the payment itself is 409 MSG-GEN-09 `hasMoneyPaidBack: true`. A transfer short of a sale
still awaiting it counts in `receivedAmount` of that sale only while it is Awaiting confirmation.

### Background jobs

Every daily job runs on one base (`DailyJobHostedService`): a run time in business time (UTC+7), an optional catch-up run
when the host starts after it, and a failed run logged without stopping the next day's.


`WorkDayPlanExpiryJob` runs every minute (`Jobs:WorkDayPlanExpiry:Interval`, `Enabled`): an invitation to a work-day plan past its deadline becomes `Expired` and the person in charge is told "còn thiếu n" while the plan is short. Each plan runs in its own unit of work.

`WaterMeasurementOverdueJob` runs every day at 06:00 (Asia/Ho_Chi_Minh), GFR-04: each In Use zone with a raft that has an
Open cycle counts from the later of its latest Active water measurement and its earliest Open cycle start. More than one
calendar month after that date it gets MSG-WATER-06, sent to the Zone Managers of the zone, or to the Owners when it has
none, and sent again a month after the last reminder while no new measurement moves the date. A void moves the date back;
the repeat still counts from the last reminder. Like the expiry reminder (07:00), a host started after the run time
runs it once at start: a host that was down across 06:00 sends the reminders when it next starts after 06:00. A second run
on the same day sends nothing. Each zone is saved on its own: a zone saved during the run, or one with nobody to notify,
is simply checked again the next day, and the other zones are not affected.

`PendingSaleEndOfDayStopJob` (the end of the business day, council of 03/11, PM answer of 12/11/2026) runs first in the same run as
the daily close check below, so before it, also in the catch-up run: every sale still awaiting its VietQR transfer that was created
before the business day of the run began (UTC+7) is stopped by the system, the Stop of the port (BR-SALE-08): status `Stopped`,
nothing saved on the invoice side, the audit row `SalesInvoice.SaleStopped` with no actor and the reason "Stop sale: the transfer
did not arrive by the end of the business day". A transfer that comes later is kept as a payment without a customer
(`WithoutCustomer`). A sale a transfer, a change of payment or a stop by hand ended meanwhile is left as it ended: each sale is
saved on its own and a transfer arriving at that moment (the same row version) makes the stop read the sale again and find it
ended; a second run, or a second app instance, stops nothing more. Its kg are then leftover when their lot closes in the same run.

`HarvestLotAutoCloseJob` runs every day at 00:05 (Asia/Ho_Chi_Minh), GFR-05: a harvest lot still for sale (Open or Reopened)
counts its days before automatic close (harvest settings) from its harvest date, or from the day it was last reopened. When
that day plus the days is before today, the lot is Closed with today as the close date, the reason `TimeLimitReached` and its
remaining kg as the leftover kg, and the audit row has the system as the actor: with 3 days, a lot harvested on 26/10 is
closed by the check of 30/10. The check of the day before (29/10) sends MSG-HARVEST-05 once, and the lot keeps the close date
it announced (`AutoCloseWarnedFor`), so a second run, the catch-up at start or a second app instance sends nothing more; a
reopen or new days give a new close date, warned once in its turn. A host down across the checks closes the overdue lots at
its next run (catch-up at start, like the other reminders), with that day as the close date. Each lot is saved on its own: a
lot saved meanwhile (a sale, a close by hand, the other instance) is read and checked once more at once.

The expiry reminder (GFR-03, `ZoneLicenseReminderJob`, 07:00) checks the zone licenses and the cooperative certifications.
It notifies the active Cooperative Owners only (mandatory push), once when a record becomes Expiring soon (30 days or fewer,
MSG-FARM-01) and once when it becomes Expired (MSG-FARM-02); a record found already Expired gets the Expired notice only.
Every license of an In Use zone that is not Replaced is reminded on its own state, not only the newest one: a Replaced
license and the licenses of a Discontinued zone are not. After a resume, each of these licenses gets the notice of its
current state at the next check if that notice was not sent yet; nothing is sent twice. A new expiry date re-arms both
notices.

A replaced raft photo, license file, cooperative cover photo, certificate file, cultivation log photo or harvest lot photo is removed right after the save (a removed
certification, cover photo or cultivation log too), and the upload of a failed save right away. `OrphanFileCleanupJob` runs every day at
03:00 (Asia/Ho_Chi_Minh), with no catch-up at start unless `CatchUpOnStart` is set, and deletes what such a removal left behind: raft photos (`raft-photos/`), license files
(`zone-licenses/`), cover photos (`cooperative-covers/`), certificate files (`cooperative-certifications/`), cultivation log photos (`cultivation-log-photos/`), harvest lot photos
(`harvest-lot-photos/`), quality claim photos (`claim-photos/`, a claim whose save failed after its uploads) and water meter photos (`water-meter-photos/`, a recognition that was never saved as a measurement) that no record points to and that were
written more than the grace period (24 hours) ago. No other storage folder is scanned, so cooperative logos are kept for ever.

**Every environment must use its own storage container (`Storage:AzureBlob:Container`) or folder
(`Storage:Local:RootPath`); never share one between environments.** The job deletes the files its own database does not
point to, so on a shared storage it would delete the files of the other environment. As a safeguard only, a raft photo or
license folder in which not one stored file (old or new) is referenced by the database is skipped: nothing is deleted
there and a warning is logged. Cover photos and certificate files may all be unreferenced in a real database (cover
removed, last certification removed), so their folders are skipped only when the database holds no cooperative. Every
cultivation log may be removed too, so its folder is skipped when the database holds no cooperative or has no
`CultivationLog` audit row: it never held a log, while those rows stay after the last log is removed. Harvest lot photos follow the same rule, with the `HarvestLot` audit row.

## Address pickers and e-invoice info (customers and suppliers)

- `GET api/administrative-units/provinces` and `GET api/administrative-units/provinces/{code}/wards`: the two-level list in force since 1/7/2025 (`code`, `name`, `divisionType`, wards also `provinceCode`), read from an outside list and kept 24 hours; any signed-in staff account. 404 for a code that is not a province; 503 (code MSG04, Vietnamese text) while the list cannot be read.
- `GET api/tax-lookup/{taxCode}`: a company by tax code (10 digits, or 10 digits, a hyphen and 3 digits; otherwise 400 MSG-GEN-01 on `Tax code`) with its address split into `province`, `ward` and `street`; kept 24 hours per tax code; 404 when no company has it, 503 when the registry cannot be read; 30 a minute per account (`RateLimits:TaxLookupsPerMinute`, 429); only for roles that may create or edit customers or suppliers. Only the tax code leaves OMTS.
- Customer and supplier save, view, list, import and export carry `provinceCode`, `wardCode` (names stay in `province` and `ward`, the street in `address`; `provinceName`, `wardName` and `street` repeat them), `invoiceBuyerType` (Organization, Individual, Consumer; suppliers never Consumer), `invoiceName` (stored in `CompanyName`), `taxCode` (Organization), `personalTaxId` (Individual, detail only, never in a list, export or audit log; replaces `identityNumber`), `invoiceAddressSameAsContact`, `invoiceProvinceCode/Name`, `invoiceWardCode/Name`, `invoiceStreet` and `invoiceEmail`; the view adds `addressNeedsReview` (a name kept as text with no code).
- Rules (sent `invoiceBuyerType`): Organization needs name, tax code, email and address; Individual needs name and address; Consumer keeps nothing. An address is province, ward and street (an old text entry counts). A ward must belong to its province, checked against the cached list and skipped while the list is down. A customer that sends no buyer type is a Consumer; a supplier that sends none keeps its invoice info (a new one is an Individual, or an Organization when a tax code is sent) and is not checked. **A supplier's invoice info is optional (owner decision of 30/11/2026):** a supplier that sends `invoiceBuyerType` (Organization or Individual) with no `invoiceName`, `taxCode`, `personalTaxId`, `invoiceEmail` or invoice address (province, ward, street, in any part) saves with an empty invoice section (buyer type Individual, nothing kept, what was kept before is cleared); the buyer type and `invoiceAddressSameAsContact` alone are not entries. With any of them sent the rules above apply as before (`PartyInvoiceRules`). Customers are unchanged.

## Who stamps a document: person and time (30/11/2026)

Only the Cooperative Owner may name the person who made a document and choose its time. For any other account (Accountant, Zone Manager, staff with the right to create or edit) the API **ignores** those request fields instead of refusing them, so an old or stale client never gets a 400 for a field it was never allowed to set:

- New document: the person is the caller and the time is the server's now (a payment whose date is required gets today's date).
- Edit: the stored person and the stored time stay (an edit of a payment, voucher or receipt never moves them).
- The answer always shows what was saved.

The rule lives in `DocumentStampPolicy` (`Features/Authorization`): a save request implements `IStampedRequest<T>.WithoutStamp(now)` and the service calls `stamp.ForCallerAsync(request)` before reading it. Covered: purchase receipts (`receivedAt`, `receiptDate`, `receivedById`), purchase returns (`returnedAt`, both create endpoints), supplier payments and their edit (`paidAt`, `paymentDate`, `paidById`), input issues (`issuedAt`), product disposals (`disposedAt`), sales orders (`orderedAt`, `receivedById`, and `collectedById`/`paidAt` of the advance), customer payments and pay-backs (`paidAt`, `paymentDate`, `collectedByAccountId`), customer debt adjustments (`occurredAt`), cash vouchers (`occurredAt`, `collectorId`), wage payments and their edit (`paidAt`, `paidById`), outsider-hire payments (`paidAt`, `paidById`) and the weighing of a harvest lot (`weighedAt`). Sales invoices, sales returns, harvest lot records and nursery/seeding records take no person or time from the request (the server stamps them) and need no rule; the seeding, nursery, usage and visit dates are the day the field work happened, not a document stamp, and stay chosen by who records them.

