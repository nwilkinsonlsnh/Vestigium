# Vestigium Invariants

Rules that do not move. A change that breaks one of these is a design change, not a bugfix. Library READMEs may add stricter local rules; they may not weaken these.

## Process and logging

- One `VestigiumLogger` host per process.
- Only a host calls `Initialize`, `BindLifetime`, and `Shutdown`.
- Libraries never call `Initialize`. They write through the existing host or honor `UninitializedBehavior`.
- `Initialize` with a different AppId or log directory while a host is alive throws. Call `Shutdown` first.
- Flat JSON Lines. No CSV, pipe, or tab output path from the logger.
- LEVEL is severity. STATUS is outcome. LEVEL is never Success / Failed / Timeout.
- EVENTID ranges: 0–4999 library, 5000–9999 operations, ≥ 10000 custom.
- Flood identity is `(APPID, CATEGORY, LEVEL, MESSAGE)`. Keep MESSAGE stable; put varying values in PROPERTIES.
- Subscribers receive `VestigiumLogEvent`, not a pre-rendered string.
- Operations log is on by default. Seal, archive, and janitor are off until the host opts in.

## Secrets and payloads

- Never log secrets, passwords, command lines as secrets, packet payloads, WLAN keys, PEM, Base64 bodies, or long hex.
- Never log `Exception.ToString()` of user data as a message. Use the logger's exception formatting.
- FSO helpers (Json, Xml, Csv, ClosedXml) do not log element text, attribute values, or payload bodies.

## Layering

- Root `Vestigium.csproj` stays an empty umbrella. Do not compile child-project sources into it.
- Helpers do not reference Suite hosts.
- Kql does not enumerate processes. Processes references Kql.
- Charts does not compute statistics. Analytics (or the host) supplies the numbers.
- Hashing is not encryption. Content keys and envelopes live in Encryption.
- RawSocket does not fall back to a connect scan.

## Data

- Analytics: finite values only. Spec fences (LSL/USL) are not control fences (CL/UCL/LCL). Percentile `p` is a rank cut; confidence `gamma` is coverage. Do not swap them.
- FSO document helpers: collision default is Fail. They do not invent a second unique-name policy; FileIo owns that.
- WinReg writes require `confirm: true`.
- Services: `ProtectedNames` cannot be Stopped, Restarted, or have StartType / Logon / Recovery changed. EventLog is on that list.

## Tests

- Logging tests run serially. The process-wide singleton is the reason. Do not remove `DisableTestParallelization` from the logging test assembly without a replacement that still serializes every test that calls `Initialize`.
- A test that asserts a contract the code no longer has is a failing test, not a reason to weaken the code.

## When an invariant needs to change

Say so explicitly. Update this file and the library README that owns the rule. Do not smuggle the change as a local convenience.
