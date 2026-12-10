# Network priority for Smart Boost

Research key: `network`.

Scope: giving an online game the network first, on the PC and in the home network, without touching other devices or the router. Code: `src/Smart/NetPriority.cs` (the game's QoS mark, the upload caps of held-back apps, the router and slow-link tips), `src/Smart/WifiScan.cs` (Wi-Fi scans). Test tools: `LightFeather.exe --net-test` (admin), `FrameBench online`, a fake online game, `FrameBench upload`, a background upload, and `FrameBench ddnet`, which reads a real online game's own pings.

## Bottom line

1. Ping spikes at home come from queues: a router or Wi-Fi link holding the game's packets behind someone's upload, backup, video call or console download. Raw speed rarely matters: a game sends and receives well under 1 Mbps.
2. A PC can do four things about it, and Light Feather does all four during a boost:
   - Stop its own transfers. Windows Update, Delivery Optimization and BITS are among the services a boost stops, and sync and launcher apps the game does not need are closed or held back.
   - Cap the uploads of the apps it holds back, so a backup, a sync or a torrent that stays open cannot fill the uplink. They share 1 Mbit/s: one app gets all of it, n apps 1 Mbit/s ÷ n each, never less than 250 kbit/s. On the dev machine's connection the cap took the fake game's packet loss during an upload from 9 to 20% down to 0 in every run, and a real online game's (DDNet) from 8 to 28% back to its idle level of 2 to 4% (below).
   - Pause background Wi-Fi scans (`WifiScan`), which cause regular latency spikes on Wi-Fi.
   - Mark the game's packets as real-time, DSCP 46 (Expedited Forwarding), with a Windows QoS policy for the game's exe.
3. What the mark buys depends on the network.
   - On Wi-Fi, Windows and the access point map DSCP 46 to the WMM voice queue, which gets the air first (RFC 8325 mapping).
   - A router with QoS that reads DSCP (OpenWrt's SQM with diffserv, many "gaming QoS" settings) sends the game's uploads first.
   - The internet beyond the home usually ignores or clears it.
   - It never makes things slower on a network that is not busy. The A/B runs below show no difference there.
4. What the game downloads comes from its server, and only the router decides what goes first on the way in. For the whole home, the router's QoS or device priority for the gaming PC is the setting that matters. Light Feather says so in the option's text, and the first boost's log gives the router's settings address and this PC's MAC and IP address, which is what a router's device priority asks for (`NetPriority.RouterTip`). Where the router's start page or its scripts name the maker (Huawei, TP-Link, ASUS, Netgear, FRITZ!Box, ZTE, D-Link, Nokia, Sagemcom, MikroTik, Ubiquiti and others), the tip also says where that maker puts QoS. The dev machine's router is a Huawei fiber ONT supplied by the provider, found from its page's "ONT" and "GPON" text. Such boxes often hide QoS from the user's login; a router with SQM ("cake") behind them is then what can order the home's traffic. It does not try to do it from the PC. The dev machine's router does not answer UPnP discovery, and UPnP has no QoS that home routers implement anyway. ARP tricks that slow other devices down would be an attack on the user's own network.

## The QoS policy

- Made through WMI, `root\StandardCimv2`, class `MSFT_NetQosPolicySettingData`, with the context value `PolicyStore = ActiveStore`. That is the store `New-NetQosPolicy -PolicyStore ActiveStore` writes to. Policies there take effect at once and are gone after a restart. The persistent store stayed empty in every test.
- Conditions: the game's full exe path and all network profiles (domain, private, public). Action: DSCP 46 only. No 802.1p tag, because some home switches and routers drop tagged frames.
- Windows keeps policy names in lower case: matching the policy's name must ignore case. The first admin test missed exactly that, and the removal found nothing.
- The policy's name is journaled before it is made. It goes at Detach (the game closed, the boost stays) and at Exit. Exit also removes any other policy whose name starts with "Light Feather - ", for a journal that was lost.
- `Do not use NLA` (the old registry switch for policy QoS on PCs outside a domain) was not needed: the dev machine's connection is on the Public profile, and the mark was applied.

## Measured on the dev machine

Dell G15 5511, Killer E2600 wired at 100 Mbps, Public network profile, router 192.168.1.1. Fake online game: `FrameBench online`, 64 UDP packets a second to a DNS server (1.1.1.1 for the internet, the router for the home network), each one answered.

Round trips without marking: router median 1.45 ms (p99 4.3 ms); 1.1.1.1 median 7.7 ms (p99 12.9 ms).

On the wire (pktmon at the network adapter, `--comp nics`, filtered to UDP to 1.1.1.1:53; the pcapng read for each packet's TOS byte):

| Run | Fake game's packets | Other app (nslookup) |
|---|---|---|
| Before marking | DSCP 0 (384 of 384 copies) | — |
| Marked | DSCP 46 (642 of 642) | DSCP 0 (18 of 18) |

A/B: four marked and four plain runs of 6 seconds, alternating, all in one capture.

| Run kind | On the wire | Median round trip (ms) | p99 (ms) |
|---|---|---|---|
| Plain | DSCP 0 in all 4 runs (768 copies each) | 7.47, 7.48, 7.53, 7.60 | 10.58, 11.42, 11.98, 152.32 |
| Marked | DSCP 46 in all 4 runs (768 copies each) | 7.36, 7.50, 7.61, 7.68 | 10.63, 11.36, 11.87, 12.06 |

- Every run right after a removal was back to DSCP 0, so the policy ends cleanly for new connections. No loss in any run.
- The one p99 of 152 ms was a plain run. A marked run in the first test had one of 162 ms. These are spikes on the way to 1.1.1.1, with or without the mark.
- On this idle network the mark neither helps nor hurts, as expected: there was no queue for it to jump. Its value shows only when something else fills the uplink, and on Wi-Fi. A filled uplink was tested later, in short bursts (next section): this router does not send the marked packets first, and capping the upload is what helps.
- The stray cleanup (`--net-test clean`, as Exit does) removed a policy made without a journal: "Removed 1 network priority setting left from an earlier boost."

## Upload caps for apps held back

An app the boost holds back still sends. A cloud backup, a photo sync or a seeding torrent fills a home's uplink by itself, and the game's packets then queue or are dropped behind it, whatever the router does with DSCP. While the boost holds an app back, a QoS policy caps that app's uploads (`NetPriority.SyncCaps`, called from `GamingMode.SyncUploadCaps` when apps are held back at the start and when a game is found later):

- One policy per exe path, in the same ActiveStore as the game's mark. `ThrottleRateAction` comes from a shared budget: 1,000,000 bit/s for one app, 1,000,000 ÷ n for n apps, at least 250,000 (`NetPriority.CapRate`). When the number of capped apps changes, the caps that stay are made again at the new rate. Named "Light Feather - cap - <exe> <hash of the path>", so two apps with the same exe name get two policies. The name is journaled (`Snapshot.QosCaps`) before the policy is made. At most 24 caps.
- Which exes: one with a process held back (not the light "you keep it running" level) and no process running free: kept, needed by the game or in use. Never the game, a game launcher, an exe under the Windows folder, or a host many apps share (WebView2, CefSharp, Qt WebEngine, Java, Python, Node, .NET, consoles). A cap on a shared host would reach every app that uses it, kept ones too.
- A cap is lifted when its app is no longer held back (the game turned out to need it), and every cap ends with the boost (`NetPriority.EndAll`). The stray cleanup covers caps too: they share the name prefix.
- The dry run lists the apps that would be capped.
- The cap throttles only what the app sends: Windows' policy QoS has no inbound throttle. What an app downloads is left to the router.

### Measured

Fake game: `FrameBench online`, 64 packets a second to 1.1.1.1 for 6 seconds. Background upload: `FrameBench upload` from a renamed copy (`Uploader.exe`), two HTTPS connections posting random data to Cloudflare's speed test, for 12 seconds per run. "PC sending" is the network adapter's own byte counter during the ping, so it counts everything the PC sent. The uploader's counter counts bytes handed to the socket, which runs ahead of the wire. The home's upload, about 4 Mbit/s, was full for 12 seconds at a time, about 40 MB in all.

Round three, one run each:

| Run | Game packets lost | Median round trip (ms) | p99 (ms) |
|---|---|---|---|
| No upload | 0.0% | 7.54 | 10.69 |
| Upload | 18.5% | 7.36 | 10.04 |
| Upload, game marked DSCP 46 | 19.5% | 7.60 | 12.28 |
| Upload capped, game still marked | 0.0% | 7.78 | 12.49 |

Round four, capped and uncapped alternating:

| Run | PC sending (Mbit/s) | Game packets lost | Median (ms) | p99 (ms) |
|---|---|---|---|---|
| No upload | 0.05 | 0.0% | 7.46 | 10.50 |
| Upload 1 | 4.16 | 14.8% | 7.45 | 28.68 |
| Capped 1 | 1.23 | 0.0% | 7.56 | 10.36 |
| Upload 2 | 4.17 | 12.5% | 7.49 | 10.17 |
| Capped 2 | 1.07 | 0.0% | 7.36 | 11.19 |
| Upload 3 | 3.71 | 8.6% | 7.30 | 10.69 |
| Capped 3 | 1.05 | 0.0% | 7.47 | 21.71 |
| No upload (something else on the PC sent 1.57 Mbit/s) | 1.57 | 5.5% | 7.48 | 14.06 |

The cap made while the upload was already running, with its two connections open since the start:

- PC sending, each second: 6.2, 3.4, 3.9, 4.2, 4.1, 4.4, 4.0, 4.4, then the cap at 9.1 s, then 1.0 every second to the end (1.3 once).
- Game packets lost: 14.4% in the 5 seconds before the cap, 0.0% in the 5 seconds after.

What this shows:

- On this connection a full uplink does not raise the game's round trip; it drops the game's packets: 9 to 20% of them in every uncapped run. In a game that is rubber-banding and shots that do not register.
- The DSCP mark did not help: the router and the ISP do not send marked packets first on the way out.
- The cap removed the loss in all four capped runs and holds the app to 1 Mbit/s on the wire. It takes effect within a second, also on connections opened before it.
- The last plain run lost 5.5% to 1.57 Mbit/s sent by some other app on the PC: an app that is not held back is not capped.

The shared budget, checked with `--net-test share` (round eight): two apps held back got 500,000 bit/s each; with one of them released, the other's cap was made again at 1,000,000; with none, no policy was left.

## A real online game: DDNet (round seven)

DDNet 20.2.1 (DDraceNetwork, an open-source online platformer): the portable Windows zip from ddnet.org, 63.8 MB, SHA-256 `92cebdd9ef12d6c72b06771d99aeb39bbd0f8b1d07092df7c28f0477b172a8f9`, exe unsigned, run from a scratch folder with its settings kept there (`storage.cfg`). On an empty official server about 64 ms away. DDNet's `ping` console command measures the round trip over the game's own connection to the server. `FrameBench ddnet --pipe` sends one every 100 ms through DDNet's input pipe (`cl_input_fifo`) and reads each answer from DDNet's log (`logfile`), one ping at a time; one not answered within a second counts as lost. Background upload: `Uploader.exe` as above, 2.8 to 2.9 Mbit/s uncapped, about all the line's upload. Light Feather's detector scored DDNet 85 (a game from 60); its dry run named it the game.

| 20-second window | Upload (Mbit/s) | Pings lost, cycle 1 | Pings lost, cycle 2 |
| --- | --- | --- | --- |
| Idle | — | 3.1% (5 of 159) | 2.5% (4 of 163) |
| Upload | 2.9 / 2.8 | 7.6% (9 of 118) | 15.7% (13 of 83) |
| Upload, Light Feather's mark on | 2.9 / 2.9 | 17.5% (14 of 80) | 27.6% (16 of 58) |
| Upload capped, mark on | 1.5 / 1.3 | 1.7% (3 of 172) | 2.4% (4 of 169) |
| Upload capped | 0.8 / 1.2 | 4.1% (6 of 145) | 2.3% (4 of 172) |

Idle again afterwards: 2.5% (4 of 163).

- The median round trip was 64.3 to 64.5 ms in every window, upload or not, and the p99 at most 66.5 ms. As with the fake game, this connection drops what does not fit instead of queueing it: the upload cost DDNet its packets, not its ping.
- Fewer pings went out in the lossy windows because each lost one waited a second.
- The cap brought the loss back to the idle level in all four capped windows.
- The mark changed nothing on the wire: DDNet marks its own packets DSCP 46 (it sets `IP_TOS` 0xB8 on its socket). Before Light Feather marked anything, all 360 of its packets to the server were DSCP 46; the server's 370 replies came back DSCP 0. The windows with the mark on lost more than the ones without, but the packets were the same, so that difference is the upload's own spread between windows.
- DDNet started while the mark was on also sent DSCP 46 (374 packets).
- DDNet writes file-type and `ddnet://` entries under `HKCU\Software\Classes` at every start on Windows. None existed before; the test removed all six afterwards.

## A socket that was open before the mark (round eight)

`FrameBench online`, which sets no DSCP itself, sent from one UDP socket for 30 seconds while the mark was made and removed. Before the mark: DSCP 0 on 454 of 454 packets. Marked while that socket was open: DSCP 46 on 452 of 452. After the mark was removed: DSCP 0 on 452 of 452. The second run gave the same, 452 each. So a game already running when the boost starts gets the mark on its open connection at once, and loses it at once.

## The slow-link tip

The dev machine's Killer E2600 is a gigabit adapter linked at 100 Mbps. That usually means a cable with only two of its four pairs working, an old cable, or a 100 Mbps router port. It caps any internet plan faster than 100 Mbps and every transfer to the home network. Light Feather reports it as a tip (`NetPriority.SlowLinkTip`) instead of touching the adapter: renegotiating the link drops the connection for seconds.

## Left out on purpose

- Nagle and `TcpAckFrequency` tweaks: per-interface registry values that take effect only when the adapter restarts, and most games use UDP anyway.
- `NetworkThrottlingIndex`: limits packet processing only while multimedia playback runs, and has no measured effect on current Windows.
- Interrupt moderation and other adapter settings: changing them restarts the adapter, which drops a game in progress.
- Throttling every other app: a QoS throttle on everything else would also slow voice chat and the game's own launcher. Only apps the boost holds back are capped (above).
