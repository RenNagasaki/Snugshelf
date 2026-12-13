# CLAUDE.md: Device code login (`DeviceCodes/`, D138 decision 7)

Rules: `src/CLAUDE.md`; host: `src/Snugshelf.Server/CLAUDE.md`. The work package decision 7 of plan `m5-devices` is the spec.

## Files
- `DeviceCodeContracts.cs`: fixed values (`DeviceCodeRules`) and request/response records of the routes.
- `DeviceCodeService.cs` (singleton): start, poll, lookup, approve, deny. Routes in `Api/DeviceCodeEndpoints.cs`
  (start anonymous with rate-limit `auth`, token anonymous with the group's `api`, lookup/approve/deny policy
  `interactive` plus `auth`).
- `DeviceCodeLimits.cs`: the caps on open codes as a singleton with the `DeviceCodeRules` defaults; not a setting,
  only test hosts register other values (total-cap test).

## How it holds
- **Start input:** `deviceName` and `appVersion` are trimmed and clipped, then rejected with 400 `request.invalid` if
  they contain control or format characters (zero-width joiner and non-joiner allowed) (`Core/Security/DisplayText`, shared with API key names).
- **Open** = not expired, not redeemed, not denied. Starts run one at a time under a semaphore (one instance, D26), so
  the caps (10 per `NetworkPolicy.PartitionKey`, 1,000 total, counted in the DB) and "user code unique among open
  codes" are exact. 429 `auth.too_many_attempts` with `Retry-After` until the oldest open code of the full scope expires.
- **Poll:** unknown, expired or redeemed -> `device_code_invalid` first; then a conditional `ExecuteUpdate` of
  `LastPolledAt` (only when the last poll is at least `Interval` old; 0 rows -> `slow_down`, nothing moves). It never
  touches `Version`, so polling never makes an approval fail. Then denied, pending, or redemption.
- **Redemption:** `AuthService.SignInNewDevice` + `RedeemedAt`/`DeviceId` + audit `Login` (`Detail.deviceCode = true`)
  saved in one transaction by `AuthService.SaveSignInAsync` (the approver's `LastLoginAt` without `Version`, so a parallel
  login never conflicts, D157 (9)). A concurrency conflict on the `DeviceCode` entry -> `device_code_invalid` (exactly
  once); any other conflict -> fresh context, at most 3 attempts, then 503 `server.unavailable` with `Retry-After: 1`
  (the code stays approved and open). The approver must
  still exist (`ApprovedBy` is nulled on user deletion), not be disabled or system, and have the generation stored at
  approval (`ApprovedUserGeneration`). After the commit `IUserAuthStateCache.Invalidate`, then `IssueTokens`.
- **Lookup/approve/deny:** throttle asked first on `FailedAttemptKeys.DeviceCode(user, ip)` and
  `DeviceCodeAddress(ip)`; only pending codes (open, not approved) match; a miss -> `auth.code_invalid`, a failure on
  both keys and `LoginFailed` (`reason = "user_code"`). Only a successful approve or deny clears the user key. Approve
  and deny save conditional on `Version`; the loser of a race gets `auth.code_invalid` without a throttle failure.
- Verification URIs: request scheme + `Host`, then `Http:BaseUrl` (a proxy may strip the prefix), else the request's
  `PathBase`, then `/#/link` (`?code=XXXX-XXXX` in the complete one).

## Tests
`tests/Snugshelf.IntegrationTests/DeviceCodes/` (both providers): `DeviceCodeFlowTests`, `DeviceCodeRaceTests`,
`DeviceCodeRevocationTests`, `DeviceCodeThrottleTests`. `DeviceCodeRig` = `AuthHost` with alice, bob, root signed in
and a `SaveHook` interceptor that runs a second request inside the save of the first, at the start of its own transaction
when it has one (sign-ins; SQLite would hold the write lock), else at the save (races deterministic, no sleeps).
