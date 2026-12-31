# PR18a — Pipelined Pathping Sampling — Implementation

**Application:** Vestigium.Helpers.Network
**Document ID:** VEST-HLP-NETWORK-PR18-IMP
**Version:** 1
**Status:** Draft
**Date:** 31 December 2026
**Companions:** `PR18 -- Requirements.md`, `PR18b -- TestSuite.md`, `PR18c -- Documentation.md`
**Projects:** `Helpers/Network/Vestigium.Helpers.Network`, `Helpers/Network/Vestigium.Helpers.Network.Elevated`, `Helpers/Network/Vestigium.Helpers.Network.Elevated.Host`, `Tests/Helpers/Network/Vestigium.Helpers.Network.CrossPlatform.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Elevated.Tests`, `Tests/Helpers/Network/Vestigium.Helpers.Network.Tests`

---

## 0. Approach

This change is designed against `main` at `f031b0d`, which contains Helpers.Network PR17. It is implemented on `feature/PR18-Pipelined-Pathping-Sampling`.

- `NetworkHelper` stays the only façade. No public member is added.
- The same scheduling code runs on Windows, Linux and macOS.
- `PathpingEngine` keeps the ICMP, UDP and TCP probes that already exist. It changes when they are sent and when finished hops are reported.

---

## 1. Parts

The parts are the same as in section 8 of `PR18 -- Requirements.md`.

| Part | Project | Description |
|---|---|---|
| PR18.01 | Vestigium.Helpers.Network | Review and squash-merge this documentation into `main`. |
| PR18.02 | Vestigium.Helpers.Network | Pipeline the samples of each hop for ICMP, UDP and TCP, and keep reply matching accurate, including the Linux raw-socket 16-bit sequence limit. On Windows, send path ping ICMP probes with event-based asynchronous calls that do not block thread-pool threads (R-01 to R-07, R-29). |
| PR18.03 | Vestigium.Helpers.Network | Start sampling a hop as soon as route discovery knows its address, limited by `ParallelHops`, and keep cancellation, `MaxDuration`, the UDP fallback and elevation routing (R-08 to R-11, R-15 to R-17). |
| PR18.04 | Vestigium.Helpers.Network and Vestigium.Helpers.Network.Elevated | Report `NetworkProgress` when each hop finishes, keep `OnHop` in hop order, and send elevated `PathpingHop` frames when each hop finishes (R-12 to R-14, R-18 to R-20). |
| PR18.05 | Vestigium.Helpers.Network tests and Vestigium.Helpers.Network.Elevated tests | Add the PR18 tests, update version assertions, and run the tests from source on Windows, Linux and macOS (R-22 to R-24). |
| PR18.06 | Vestigium.Helpers.Network and Vestigium.Helpers.Network.Elevated | Set 2.5.0 and 1.3.0, update the package notes, READMEs and living documents, and pack locally. The slice folder stays in `Active` until the user moves it (R-25, R-26). |
| PR18.07 | Vestigium | The user publishes `Vestigium.Helpers.Network` 2.5.0, then `Vestigium.Helpers.Network.Elevated` 1.3.0, with vNugetPub (R-27). |
| PR18.08 | Vestigium.Suite | After 2.5.0 is published, the open vPathPing PR01 (Suite PR #76) moves to 2.5.0 and 1.3.0, and its spinner shows sampled-hop progress from `NetworkProgress` (R-28). |

---

## 2. Pipelined Samples (PR18.02)

In 2.4.0, `SampleHopAsync` loops over `SamplesPerHop`. Each loop sends one probe, awaits the reply or the timeout, and then waits `SampleInterval`.

PR18 replaces that loop with a schedule:

1. Record the hop start time.
2. For sample i from 1 to `SamplesPerHop`, wait until start + (i − 1) × `SampleInterval`, unless the run is cancelled or `MaxDuration` has expired. Then start the probe without awaiting it, and keep its task.
3. After the last sample is started, await all sample tasks.
4. Count a sample as sent when it was started. Count it as received only when its own reply is a success. Build min, max and average from the received round-trip times, as today.

Each sample task uses the same probe call as 2.4.0:

- ICMP: `IcmpTransportFactory.Current.SendAsync` to the hop address, TTL 128, sequence `hop.Ttl * 1000 + i`.
- UDP or TCP: `UdpProbeCoreAsync` or `TcpProbeCoreAsync` to the target, with the hop's TTL and probe number i.

A hop with no address still returns its unsampled row at once.

### Transport notes

- **Windows ICMP.** In 2.4.0, `WindowsIcmpTransport.SendAsync` creates a handle with `IcmpCreateFile` or `Icmp6CreateFile`, calls `IcmpSendEcho2Ex` or `Icmp6SendEcho2` synchronously on a thread-pool thread, and closes the handle. Each call has its own reply buffer, so concurrent samples do not mix replies. The sequence number is not passed to the Windows call. PR18 changes path ping probes to the asynchronous mode described below, so waiting samples do not occupy thread-pool threads.
- **Linux datagram ICMP.** Each probe opens its own datagram ICMP socket. The kernel delivers the echo reply to that socket. The parser matches the sequence. Concurrent samples stay separate.
- **Linux raw ICMP.** When the datagram socket cannot be opened and the process may open a raw socket, each probe opens its own raw socket. A raw socket receives copies of ICMP replies, and an echo reply is accepted when the 16-bit identifier and sequence match. The identifier is the process id exclusive-or the sequence. The sequence is stored as 16 bits, and `hop.Ttl * 1000 + i` repeats after that conversion. For example, hop 1 sample 1 and hop 132 sample 73 both become 1001. Before a raw-socket sample is sent, if another outstanding raw-socket sample has the same 16-bit identifier and sequence, the new sample waits until that one finishes. The transport needs a way to tell the engine that the raw socket is in use, or the engine serializes only those colliding samples.
- **macOS ICMP.** Each probe opens its own datagram ICMP socket and matches identifier and sequence.
- **UDP.** Each sample opens its own UDP socket. Linux reads that socket's error queue. macOS reads a separate ICMP socket that PR17 binds before receiving. Replies are not shared between samples. The destination port `33434 + (ttl − 1) × 3 + (probe − 1)` can repeat when the probe number is above 3, but matching does not depend on that port being unique, because each sample has its own socket.
- **TCP.** Each sample opens its own TCP socket and connects to the target with the hop's TTL.
- **Windows UDP and TCP.** Intermediate hops still return `ProtocolForbidden`, as in 2.4.0.

### Windows asynchronous ICMP samples (R-29)

The existing native declarations already pass an event handle. Today that handle is `IntPtr.Zero`, which makes the call synchronous. Pass a manual-reset event instead to start the call asynchronously. The same applies to IPv4 `IcmpSendEcho2Ex` and IPv6 `Icmp6SendEcho2`.

1. Add an internal `SendSampleAsync` path to `IIcmpTransport`, with a default implementation that calls the existing `SendAsync`. `PathpingEngine` uses it for ICMP samples. `WindowsIcmpTransport` implements it with the asynchronous mode below. `IcmpTraceEngine` uses the same method for discovery only when the trace was started by a path ping. Linux, macOS and test transports keep using `SendAsync`. Other Windows operations keep the current synchronous call.
2. Create one ICMP handle and one manual-reset `ManualResetEvent` per sample. Allocate the request, reply and address buffers in native memory, or pin them with `GCHandle`, because Windows writes to them after the starting call returns. The current P/Invoke declarations keep managed arrays fixed only while the call itself runs, so add declarations that take `IntPtr` for the asynchronous calls. Size the reply buffer as today: the reply structure, the payload, and room for an ICMP error and the I/O status block.
3. Register the event with `ThreadPool.RegisterWaitForSingleObject`, with `executeOnlyOnce` set to true and no managed timeout, and complete a `TaskCompletionSource<T>` created with `RunContinuationsAsynchronously`. Registering before starting the call also catches a reply that arrives immediately.
4. Start the native call directly. Microsoft documents `ERROR_IO_PENDING` (997) both as the return value and as the extended error after a zero return, so treat either form as pending. If the call fails immediately for another reason, release the resources and map the error with the existing `MapWindowsError`.
5. The short callback on the event parses the buffer with `IcmpParseReplies` for IPv4 or `Icmp6ParseReplies` for IPv6, both from `iphlpapi.dll`. Map the parsed reply with the existing `MapWindowsStatus`. If parsing returns zero, map the last error with `MapWindowsError`, including `IP_REQ_TIMED_OUT`. The round-trip time of an asynchronous reply is taken from Windows when it is greater than zero, and otherwise from a stopwatch started before sending and stopped in the callback. The callback does not wait.
6. On cancellation or `MaxDuration`, complete the caller's task as cancelled at once. Do not free the buffers or close the event while the native call is pending. Keep them alive until the event signals after the reply or the native timeout, then release them. A late reply after cancellation is discarded and is not counted again.
7. Release the registered wait without blocking, then the event, ICMP handle and buffers, exactly once. If cleanup cannot be confirmed synchronously, let the completion callback do it.

Dedicated non-pool threads were also considered. They would need a cap, and a cap below the number of samples would queue some of them, which brings back part of the delay. The event-based mode has no such cap.

For the Windows timing test, add an internal test-only seam around the native start call, so a test can signal the same events after chosen delays and write reply data into the buffers. The production path uses the real `iphlpapi.dll` calls.

---

## 3. Sampling During Discovery (PR18.03)

In 2.4.0, `PathpingEngine.RunAsync` awaits the whole trace, then samples `walk.Hops`.

PR18 lets route discovery hand each finished discovery hop to the path ping as soon as that hop has been probed:

- `IcmpTraceOptions` gets an internal callback used only by `PathpingEngine`, copied by `Clone`. `IcmpTraceEngine` calls it when a discovery hop is stored, before the ordered `OnHop` release. The callback receives the hop and whether the hop is past the hop that reached the target.
- The path ping starts sampling that hop if it has an address and is not past the destination. Silent hops are kept as unsampled rows and are not sampled.
- The sampling limit `ParallelHops` counts hops that are sampling, including hops started while discovery continues. A hop that finds no free place waits in discovery order.
- The settled protocol is known when discovery ends, and also when the Linux initial check chooses UDP. Samples that have not been sent yet use the settled protocol. If a hop could be sampled before the protocol is settled, it waits until the initial Linux check has chosen ICMP or UDP. After that check, the protocol does not change during discovery except when a probe reports `ProtocolForbidden`, which sets `NeedsElevation` and does not change the protocol.
- When discovery ends, hops that were discovered but not yet sampled are sampled, and hops discovered after the destination are dropped, as in 2.4.0.
- The Linux elevation hand-off stays in the initial check. When the whole path ping is forwarded, discovery returns before any hop is handed over, and the helper does the discovery and sampling.
- Cancellation and `MaxDuration` stop discovery and every outstanding sample. Started hops, including partial hops, are returned in hop order.

---

## 4. Progress (PR18.04)

- When a hop finishes sampling, the coordinator reports `NetworkProgress` at once, under the same lock that protects callbacks, in completion order. `Phase` is `Sample`, `Sent` is the number of finished sampled hops, `Received` is the number of hops known so far that will be sampled, and `Sequence` is the TTL.
- The coordinator still releases `OnHop` in hop order, after every earlier hop has been released. The ordered sampling progress that 2.4.0 reported together with `OnHop` is replaced by the completion report in the previous item.
- `ApplyLinkLoss` still runs once at the end, on the rows in hop order.
- `OperationDispatcher` sends a `PathpingHop` progress frame when the hop finishes sampling, instead of from the ordered `OnHop` callback. The existing progress queue still writes frames one after another and is awaited before the result. `OnWalkHop` frames stay in hop order.
- The caller of an elevated path ping counts received `PathpingHop` frames for `NetworkProgress`, and calls `options.OnHop` in hop order. It holds a frame whose earlier hop has not arrived. Late progress after the call ends is still ignored.

---

## 5. Versions

- `Vestigium.Helpers.Network` 2.5.0.
- `Vestigium.Helpers.Network.Elevated` 1.3.0, the host project 1.3.0, and `app.manifest` 1.3.0.0, because the helper changes when it sends sampled-hop progress.

---

## 6. Revision History

| Revision | Date | Author | Description |
|---|---|---|---|
| 1 | 31 Dec 2026 | Nathaniel Wilkinson | Initial draft of the PR18 implementation. |
| 2 | 31 Dec 2026 | Nathaniel Wilkinson | Added event-based asynchronous Windows ICMP samples and the Windows test with 10 hops × 10 samples. |
