# PingTool

A small Windows desktop tool that watches whether hosts answer, how fast, and what changed when they stop.

It started as a one-address ping window. It now watches several targets at once, with ping, TCP, web and DNS probes, tells you **where** a fault most likely is, keeps a timeline of the whole session, and can save a report you can send to someone who does not have the tool.

## Features

- **Several targets at once**, each with its own statistics, graph and alerts.
- **Four kinds of probe** (see [Targets](#targets)): ping, TCP port, web request, DNS lookup.
- **Live numbers**: last result, min / average / max, jitter (the mean difference between two replies that follow each other: a lost ping breaks the chain), loss, and the *recent* picture (p50 / p95 / p99, jitter and loss over the last 60 pings, so an old spike does not hide an improvement).
- **Live graph** of the last 180 pings, or **all targets on one graph** to compare them on the same time scale.
- **"Where is the fault?"** compares the targets side by side: everything down (this PC or its link), local targets up but every Internet target down (router or ISP), only some targets down, and so on. It is a hint from the pattern, and says so.
- **Alerts** (sound and notification) when a target goes down, becomes degraded (too slow or losing too many pings) and recovers. The two limits are set in the window.
- **Incidents**: outages and slowdowns as periods (when they started, how long, how many pings failed, the most frequent cause, how often it came back), not as a long list of failed probes. In the incident window, a click on a column header sorts by that column (again to reverse; dates, durations and counts are compared as values), and the window can be enlarged, with a bar between the list and the route text.
- **Network path at each outage**: when a target goes down, the route to it is traced and compared with the route seen while it was healthy, so a changed or silent router is named.
- **One service, several probes**: targets with the same host name are read together as one service, with nothing to declare, and the **Service** box of **Name and limits of this host...** gathers targets that share it whatever their host names (an alias, a CDN, one name for the port and another for the page; kept per address in `settings.json` and with a profile, like the name): `dns://example.com`, `example.com` (ping), `tcp://example.com:443` and `https://example.com/` are four sides of the same thing, and a target typed as the address that name resolved to counts as "reached by address". Under the general comparison, a line says what the pattern suggests, worded as a hint and not a proof: the name does not resolve while the same address answers (DNS, not the server); the name does not resolve so the other probes fail too; the server answers none of them; the host answers ping but the port does not open; the port opens but the web request fails (the application, not the network); the network is fine but the web response is slow. Nothing is said when every target is down (that points at this PC or its link), and a service with a single kind of probe has no line. The same lines are in the report, and in the tooltip of the diagnosis box.
- **Diagnose my connection**: the first entry of the profile list (and `PingTool.exe --diagnose`) fills the list with the default gateway and DNS servers read from the active network card, plus 1.1.1.1, 8.8.8.8, a name lookup and a public web address, so that the report can say whether the fault is on the PC's side, the router, the provider or the Internet, without typing any address. Without a gateway (not connected) only the Internet references are listed, and it says so. On an IPv6-only connection (an IPv6 gateway, no IPv4 one, no IPv4 DNS server) the IPv6 gateway and DNS servers are used, with the zone of a link-local address kept, and the two literal references are IPv6 addresses (2606:4700:4700::1111, 2001:4860:4860::8888) instead of 1.1.1.1 and 8.8.8.8; this was written from the card data and a simulated list, not tried on a real IPv6-only network.
- **Network changes of this PC**: while monitoring, a change of the PC's own network (a Wi-Fi access point, a VPN connecting, a cable unplugged, a wake from sleep: new address, new gateway, a card appearing or going away) is noted with its time, drawn as a cyan dotted line on the session timeline and listed in the HTML report, so a cut that starts at that moment is not blamed on the provider. The Wi-Fi itself is read too, every 5 seconds, through the Windows WLAN service (the name of the network, the access point and the signal quality): a connection, a disconnection, a move to another network, a move to **another access point of the same network** (which changes neither address nor gateway) and a signal that becomes weak (under 25 %, back at 35 %) are noted among the same events, so a cut that starts at that moment can be told from a fault at the provider. A PC without Wi-Fi, or without the WLAN service, says nothing; a reading that fails for another reason is said once. The signal is not drawn as a curve. Virtual adapters (Docker, Hyper-V, WSL) count too.
- **Availability summary in the report**: at the top of the HTML report, per target, the availability (the share of the period not spent in an outage, never rounded up), the number of outages, the total, average and longest, and the ping loss; further down, a **loss by hour** grid (a row per day, a square per clock hour, from green to red) that shows when the cuts happen ("mostly between 7 and 11 pm").
- **A name and limits for each target**: right-click a target, then **Name and limits of this host...** gives it a readable name ("Box", "Office VPN", shown in the list, the alerts, the graph legend and the report, with the address beside it in the report) and, if you want, its own *slow above*, *loss at least* and *down after* values in place of the global ones (a router at 2 ms and a server overseas at 180 ms do not share the same normal). The name applies at once, the limits from the next Start. They are kept per address in `settings.json` (`TargetOptions`) and go with a profile when you save it; the report has a **Limits** column.
- **Trace route on demand**: right-click a target in the list, then **Trace route to this host** (the address must have been resolved once, so start pinging first).
- **Each router followed over time** (per target, off by default): tick **Follow each router on the way** in **Name and limits of this host...** and, from the next Start, every router between this PC and that target gets one probe every 10 seconds. The route window and the HTML report then show a table per hop (probes sent, loss, median, 95th percentile) and say from which hop on the loss is found. A hop is only pointed at when its loss is also found on the target (at least 30 probes, 3 of them lost, 2 %): a router that loses replies on its own is limiting them, not failing. A target that does not answer ping gets the table without that verdict. It also works in a run without a window (`--headless`), for the targets that have the option.
- **Session timeline**: the *whole* session of a target in one picture with a time axis, with outages (red stripes) and slowdowns (plain orange tint) shaded, so that the two are told apart without relying on colour, and a summary of when it was slowest and when it lost the most. The vertical scale follows the 98th percentile of the columns, not the single worst reply: one 3-second spike does not flatten the rest of a long night; the columns above the scale are cut at the top, marked with a small orange triangle, and the axis and the summary give the true peak. The chart can be reached with Tab and describes itself to a screen reader: the summary, then the incidents of that target in order (kind, start, length) and the network changes.
- **Readable failures**: a short word on the big result ("Timeout", "No host", "Refused", "HTTP 503", "TLS", "Frag"...) and the full explanation on hover, instead of one generic "Timeout".
- **Automatic log** (optional, **Save the log to disk**): every ping appended to a daily CSV per host in `%APPDATA%\PingTool\logs` (change the folder with `LogFolder` in `settings.json`), written every 5 seconds, so a night of monitoring survives a crash, which loses at most the last few seconds (the pings still waiting in memory). A file open in a spreadsheet is retried, never a reason to stop. If the folder stays unwritable for hours (the queue keeps the latest 20 000 pings), the pings that had to be thrown away are counted and PingTool says how many and from when to when, instead of leaving a log that looks complete.
- **Open a log**: **Open a log...** reads back one or several log files (the CSV of the export, or the daily files of **Save the log to disk**) and shows the whole night again: session timeline, incidents, and the HTML report, for a session that is over (application closed or crashed). The incidents are detected again from the pings with the default limits, since a log does not record the ones used at the time.
- **Export**: a timestamped CSV log, and a **self-contained HTML report** (one file, no script, graphs drawn inline) for an ISP or an IT team.
- **Schedule a measurement**: right-click the host list, **Schedule a measurement...**: a task of the Windows Task Scheduler (folder `PingTool`) that runs PingTool without a window at a time of day, on the days you tick, for the hours you give, with a saved profile (its targets and limits) or the saved list, and writes `pingtool-<date>.html` in the folder you choose (the exit code says whether an incident was seen, `0` none, `1` some). It runs when you are logged on. Tick **Send a one-line summary to the webhooks at the end** to be told of the result where you get your alerts (off by default; the summary says the incidents and the **name** of the report file: the report itself stays on the PC, so choose a synchronised folder if you want to read it elsewhere). By hand: `PingTool.exe --headless --duration 8h --report C:\r\night-{date}.html --profile "Night watch" --send-summary` (`{date}` becomes the start, `yyyyMMdd-HHmm`).
- **Maintenance windows**: times when a fault is expected (a router restart, a provider's night works). In `settings.json`: `"Maintenance": ["Sat,Sun 00:00-06:00", "Mon-Fri 02:00-03:30", "22:00-02:00"]` (days optional, every day then; `Mon-Fri` or `Sat-Mon` are ranges; a window across midnight belongs to the day it starts). In a window no alert is raised (sound, balloon, webhooks) - the incident is recorded all the same, marked **planned maintenance** in the report, which then adds a table of the availability **without** those incidents. A fault still going on when the window ends is told then. The measures, the log and the incidents are never removed. A window that cannot be read is said at start-up and ignored.
- **Compare two periods**: **Open a log...**, then **Compare with another log...** and pick a second log (one file or several): a night before and a night after a new router, a cable, a provider. A window asks, together: which one is the "before"; whether to take **only a part of each log** (from and to, to the minute: a night out of a week); the targets that are in one log only, which you can **pair by hand** (a router that was replaced has another address: say which target of the other log is the same device as which of yours; the page says that it is your pairing); and whether to **hide the names and addresses** of the targets. The page (HTML, opened in your browser) pairs the targets **by address** (and the pairs you made) and gives, for each, the pings, the time measured, availability, outages, time down, longest outage, loss, and the average, median, p95 and p99 latency of both periods, with the change and whether it is **better**, **worse** or **about the same** (under 10 % or under 2 ms, 0.5 point of loss, 5 s of outage); when the two periods do not last as long, outages and time down are compared for the same time measured, and their change is given per day. A "Read with care" box says when the comparison may mislead: a period under an hour or much longer than the other, different hours of the day, a target in one log only, few pings, holes in the log (PingTool closed, PC asleep), and that the logs record neither the probe settings nor the limits nor what you changed. Unless you hide them, the file carries the target names as they are in the logs; hidden, every target is target-1, target-2... (and the logs are "the log you opened" and "the other log"), the key is shown to you after saving and is not in the file.
- **Mark an event**: while monitoring, right-click the host list and choose **Mark an event...** to note something done by hand (a router restarted, a cable changed, a download started): a short text (120 characters), a time (now, or earlier) and either all targets or the selected one (its name then starts the note). The note is a line on the timeline and a **Notes** table in the report, so that you can see whether the intervention changed the figures. A note for one target is a line on the timeline of that target only (a note for all targets is on every timeline). With **Save the log to disk** on, the note is also written into the daily log file of its target (of every target for a note that applies to all), and the CSV export carries it: as a remark row (`# note {...}`, the other four columns empty) that a reader without notes skips like any remark, and that **Open a log** brings back on the timeline and in the report. Without the log files, a note lasts as long as the run. The text is yours: the hiding box masks target names and addresses in it, but not other words.
- **Report for a provider**: in a report, each outage has its **likely side**, read from what the other targets did at that moment: *beyond the router* (every Internet target failed while your router, or every target of your local network, went on answering), *local network* (the router or every local target failed), *that target or its path*, or *cannot tell*. It takes the router (or another local device) and at least two Internet targets: **Diagnose my connection** adds them. When you save a report, tick **For a provider** to list only the outages beyond the router, outside the maintenance windows, with their dates and the route taken when each began; the report says how many other incidents were left out, and its availability figures still count them all. It is a hint, not a proof: the link of the router itself cannot be told from the provider's network.
- **Hide what identifies your network**: before saving a report (from the window or from **Open a log...**), tick what to hide from its reader: target names and addresses, IP addresses (routes and network changes too), the names of this PC's network cards, the computer name. Each thing gets one pseudonym used everywhere (`target-1`, `public-ip-2`, `local-ip-1`, `network-card-1`; private and public addresses stay told apart), so incidents and routes stay linked, and the report says what was hidden. After saving, a box shows you what each pseudonym stands for; that key is not in the file. Nothing ticked = the full report. In the save box, the second file type is an **archive (zip)** for someone who will look at the numbers themselves: `report.html`, `measures.csv` (every ping, as the CSV export writes it) and `probe-settings.txt` (the probe settings and the limits), all under the same pseudonyms, and nothing else of your settings (no webhook address, no log folder). **Preview** shows the report in your browser with the boxes as they are, before anything is saved. With `--headless`, `--hide targets,ips,cards,computer` (or `--hide all`) masks the report the same way; the key is written to the error output at the end, never in the report.
- **Profiles**: save a set of targets and monitoring settings (interval, timeout, size, limits, alerts, the names and limits of the targets; not the window mode, nor **Save the log to disk**) under a name (a quick check, a long watch, the office network, a hotel wifi) and switch with one click. **Export profiles** writes them all to a `.json` file; **Import profiles** reads one (yours from another PC, or a colleague's). The file is checked on import: numbers are pulled into range, targets the address box would refuse are left out, and you are told which of your profiles would be replaced before anything changes (profiles with the same name, case ignored). **Import profiles** also reads a **list of targets** from a spreadsheet or a text file (`.csv`, `.tsv`, `.txt`): one per line, `address, name, slow above (ms), loss (%), down after, service`, only the address being needed (it says the kind of probe: `tcp://nas:445`, `https://example.com/`). Commas, semicolons or tabs; a first line of headings beginning with `address` and lines beginning with `#` are skipped; put an address that holds the separator between double quotes. The list becomes a profile named after the file (100 targets at most), after you have been shown what was read and each line left out, with the reason.
- **Compact mode**: a small always-on-top window that minimizes to the notification area. While PingTool monitors, the icon there carries the **worst state of the targets** (green disc: all up, orange triangle: one is degraded, red square: one is down), and hovering it says how many.
- Settings, recent addresses and profiles are remembered between launches.

## Targets

Type an address in the box and press **Enter** (or **Start**). The text before `://` chooses the probe:

| You type | What is checked | What the time means |
| --- | --- | --- |
| `google.ca`, `8.8.8.8` | Ping (ICMP echo) | Round-trip time |
| `tcp://example.com:443` | Can a TCP connection be opened to that port? | Time to connect |
| `http://host/path`, `https://host/path` | Does the web server answer? `4xx` / `5xx` count as failures; a redirect counts as an answer | Time until the response headers arrive, on a new connection each time |
| `dns://example.com` | Does the name resolve? | Time of the lookup |

Use **Add address** to build a list of several targets, then **Start** to probe them all in parallel.

### Web address options

A web address can end with options after a `#` (never sent to the server):

| Option | Effect |
| --- | --- |
| `https://example.com/#contains=Welcome` | the page must contain that text (case ignored, first 64 KB read). A maintenance page, an error page that answers `200`, or the login page of a captive portal (hotel Wi-Fi: a redirect) is then a **failure** (`Content` or `Redirect`) instead of a success. Write spaces as `%20` |
| `https://example.com/#cert=30` | a **notice** (balloon, webhook, report) when the TLS certificate expires in less than 30 days; default 14, `0` = never. A reminder a day while it lasts. An expired or untrusted certificate is a `TLS` failure as before |
| `https://example.com/#contains=Welcome&cert=7` | both |
| `https://example.com/#status=200` | the status must be exactly that (failure `Status` otherwise). A `404` or `302` that you expect is then a success; without this option any `4xx`/`5xx` is a failure |
| `https://example.com/#final=example.com/home` | the redirects are followed (5 at most) and the page they end on must be at that host and path (failure `Final URL`: a login page, a captive portal, a wrong site). The status of that last page is the one judged |
| `https://example.com/#family=6` (also `tcp://example.com:443#family=6`) | probe **one IP family** only (`4` or `6`) of a name, the name staying the one used for the request and the certificate. Add one entry per family (`#family=4` and `#family=6`), or both at once by typing `#family=both` in the address box (or on the command line): the two rows sit side by side in the list, and when one family fails or is slow while the other answers normally, the diagnosis says so; the report also lists the stretches of time when only one family answered. A name that has **no record** of that family (no AAAA, for instance) is a `No record` result, not a network failure, and the diagnosis stays silent about it. Needs a host name, not an IP address. The certificate end date is watched on these entries too (`#cert=`, https). |
| `dns://example.com#server=1.1.1.1,8.8.8.8` | not a web option: asks **those resolvers** (IP addresses, up to 4) at once and compares what they answer; the time is the slowest one's. A resolver that fails or stays silent is a **failure** `Resolver` that names it. Resolvers that answer **differently** (the order does not count) raise a notice listing each one's records, since a CDN answers differently from place to place; add `&same` to make a difference a failure `Different`. `&type=AAAA` (or `MX`, `NS`, `TXT`, `CNAME`; default `A`) picks the record; `&change` adds a notice when the answer is not the one of the previous probe. Without `#server`, the DNS servers of the active network card are asked. Plain `dns://name` still uses the system resolver |
| `https://example.com/health#json=status=ok` | the body must be JSON with that value at that dotted path (`a.b.0.c`, array indexes allowed; case ignored; without `=value`, the value must just exist and not be `null`). Failure `JSON` otherwise. At most 64 KB are read, and the body is never stored or shown: a message only says the path was missing or the value differs. Can be combined with the others |

A mistyped option is refused with a message rather than silently ignored.

## Alerts

For each target, PingTool looks at the last 10 pings:

- **Down**: 3 pings in a row failed (the **Down after** box sets that number). **Back up** at the first reply; the notification says how long the outage lasted ("back up after 2 min 14 s").
- **Degraded**: a full window of 10 pings shows at least the *loss* limit (default 30 %) or at least the *slow* limit as an average (default 150 ms) with at least two pings that slow. One isolated spike, however high, does not trigger it. With **MOS below** set (default 0 = not used), a window whose voice quality (MOS, 1 to 4.5, worked out from the average, the jitter and the loss of those 10 pings) falls under that value counts as degraded too, which catches a link that loses a few pings and jitters without reaching the loss limit; the notification then says so. About 4 is good, under 3.6 callers notice.
- **Recovered**: loss back to 10 % or less (one lost ping in ten still counts) and the average at 80 % of the slow limit or less (and, when **MOS below** is set, the MOS at 0.1 above it, or only halfway to the best the model gives (about 4.4) for a limit close to it, which a link could not otherwise reach), so a target hovering at the limit does not flap.

The thresholds are the boxes **Slow above (ms)**, **Loss at least (%)**, **Down after** and **MOS below**. The list has a **MOS** column (voice quality of the last 60 pings, once there are 10 replies), and the report a **MOS** column and, when the limit is set, a line saying so under *Degraded when*. The MOS limit is global: a target cannot have one of its own. The MOS is an estimate worked out from the pings, not the measure of a call: a ping times the round trip, so the one-way delay the model needs is taken as half of the average (the way there and the way back are supposed to take the same time), and the jitter is the one measured on the round trips.

## Webhooks

Besides the sound and the balloon, each alert (down, degraded, recovered, back up) can be posted to up to 5 webhooks, so that you hear about an outage on your phone or in your team's channel when nobody is at the PC. Put the addresses in `settings.json` (close PingTool first):

```json
"Webhooks": [ "https://hooks.slack.com/services/…", "https://ntfy.sh/my-private-topic" ]
```

The format follows the address: **Slack** (`{"text": …}`), **Discord** (`{"content": …}`), **ntfy** (plain text, with a priority), anything else a small JSON that carries `text`, `host`, `event` (`down`, `up`, `degraded`, `recovered`), `outageSeconds`, `time`, `source` and `version` (this suits Mattermost and most other receivers). A **Teams workflow** (an address on `logic.azure.com` or `powerplatform.com`, from the template "Send webhook alerts to a chat or channel") reads an Adaptive Card from `attachments`, so for those addresses the same JSON also carries a `message` with that card; a flow of your own that reads `text` keeps working. The alert text is the one of the balloon, with the length of the outage once the host is back.

- **Group the alerts of one outage** (optional, off by default): a dropped connection takes many targets down at once, and one balloon, one sound and one webhook message each is a burst. Put `"AlertGroupSeconds": 10` (1 to 120; `0` = off) in `settings.json`: the "down" alerts that come within that many seconds of the first are held and told as **one** (`4 targets are down: a, b, c, d`), and the "back up" alerts likewise (`4 targets are back up: ... (the longest outage: 2 min 14 s)`), the webhooks receiving that summary as a notice instead of one message per target. A single target is told as always, only after the wait, and degraded or recovered alerts are never held. Targets of a service you declared (**Name and limits of this host...**, Service) are shown together (`4 targets are down: Mail (a, b), c, d`). When a group of two or more was told as down, one more alert says `All 4 targets of the outage are back up (it lasted 2 min 14 s)` once every one of them has returned, even in a later window. The box **Tell the targets of one outage as one alert** under the log box turns this on (10 s, or the `AlertGroupSeconds` of `settings.json`) and off at any time; the window grew by one row for it. Every target keeps its own incident, log line and report row: only the alerts are merged. The wait is a delay of the alert, so keep it short.
- **It never holds up the monitoring**: alerts are queued and sent in the background, with a 5 s time limit and 2 retries (after 1 s, then 4 s) on network errors, timeouts, `429` and `5xx`. A `4xx` means a wrong address and is not retried. If a receiver stays down, at most 100 alerts are kept per webhook, the oldest going first. If it asks for a longer pause (`Retry-After`), the next alerts wait until it is over.
- **Only `http://` and `https://` addresses**, distinct, at most 5: others are ignored and a message at start-up says how many (never which, see below). Use `https://` unless the receiver is on your own network.
- **A webhook address is a secret** (whoever has it can post to your channel). PingTool never shows it: messages name the host only. Type it in `settings.json` as it is: the next time PingTool saves its settings (when it closes, for instance), it is replaced by a `dpapi:…` entry, encrypted by Windows for your user account. A copy of the file (a backup, a synchronised folder) is of no use to another user or on another PC: there, PingTool says at start-up that the address cannot be decrypted, keeps the entry, and you put the address again. To change an address, replace its `dpapi:…` entry. A PingTool older than 1.21.502 does not read these entries.
- When an alert cannot be delivered after the retries, one balloon says so for that webhook, once per run.
- It follows the **Alert on outage / slowdown / recovery** box: unticked, nothing is sent either.
- **`PingTool.exe --test-webhooks`** sends a test message to every webhook, shows the result of each and exits (up to about 20 s if a receiver does not answer). The exit code is `0` only when at least one webhook is set, none was left out of `settings.json` for being malformed, and every one answered; `2` otherwise, so a script or a deployment can rely on it.

## Settings

| Setting | Range | Default |
| --- | --- | --- |
| Interval between probes (start to start, whatever the answer took) | 100 – 60 000 ms | 1 000 ms |
| Timeout | 100 – 10 000 ms | 1 000 ms |
| Packet size (ping only) | 1 – 65 500 bytes | 32 bytes |
| Slow above | 1 – 10 000 ms | 150 ms |
| Loss at least | 1 – 100 % | 30 % |
| MOS below | 0 (not used) or 1.0 – 4.5 | 0 |
| Down after | 1 – 20 failed pings in a row | 3 |

They are saved in `%APPDATA%\PingTool\settings.json`. A hand-edited file is checked on load: out-of-range numbers are pulled to the nearest limit, and blank or duplicate entries in the lists are dropped. Trailing commas, `//` and `/* */` comments and property names in any case (`intervalMs`) are accepted; comments are not kept when PingTool saves the file again. A damaged file does not stop the program: it is kept aside (`settings.json.bad-<date-time>`, never overwritten), PingTool starts with defaults and says so, so the file can be fixed instead of lost. A file that cannot be opened at all (locked, no permission) is left alone and reported.

Up to 20 profiles and the 10 most recent addresses are kept.

## Command line

```powershell
PingTool.exe --start --minimized 8.8.8.8 router.lan tcp://example.com:443
```

| Option | Effect |
| --- | --- |
| `--start` | start monitoring as soon as the window is up |
| `--minimized` | start hidden in the notification area (double-click the icon to open the window; alerts still show as balloons). It only hides the window: it does not start the monitoring, add `--start` for that (as in the example above) |
| `--interval <ms>` | time between probes, 100 to 60 000 |
| `--headless` | **no window**: probe for `--duration`, write the report, exit (see below) |
| `--duration <time>` | with `--headless`: how long to probe, `5s` to `30d` (`30s`, `10m`, `8h`, `2d`) |
| `--report <file>` | with `--headless`: the HTML report to write (the folder is created if needed) |
| `--send-summary` | with `--headless`: at the end, send the summary and the name of the report file to the webhooks of `settings.json` (never the report itself) |
| `--hide <what>` | with `--report`: hide `targets`, `ips`, `cards`, `computer` (comma list) or `all` from the report; the key of the pseudonyms goes to the error output |
| `--diagnose` | monitor the default gateway, the DNS servers and a few Internet references |
| `--test-webhooks` | send a test alert to the webhooks of `settings.json`, show the result and exit |
| `--wifi-check` | show what PingTool reads of the Wi-Fi connection (network, access point, signal) and exit: put it next to `netsh wlan show interfaces` to check the reading on a laptop |
| `--help` | show the options |

Targets are written as in the address box and replace the saved list **for that launch only**; what the command line imposes is not saved, so a shortcut never overwrites the list built in the window. A mistyped option or target is reported in a box and nothing starts. To monitor from logon, put a shortcut with these arguments in the Startup folder (`shell:startup`).

### Without a window (Task Scheduler, scripts)

```powershell
PingTool.exe --headless --duration 8h --report C:\reports\night.html 8.8.8.8 router.lan tcp://example.com:443
```

It probes with the same probes, monitor, incident detection and report as the window (the interval, timeout, limits, names and webhooks come from your `settings.json`; `--interval` and the targets win for this run), then writes the report and exits. The targets are the ones given, or `--diagnose`, or else the list saved in the window. The report is also **refreshed every 10 minutes** while it runs, so a process killed in the night still leaves one.

| Exit code | Meaning |
| --- | --- |
| `0` | no incident: no outage and no slowdown |
| `1` | at least one outage or slowdown (a target went down, or was slow or lossy beyond its limits) |
| `2` | it could not run: a wrong option or target, no probe made, or the report could not be written |

The summary goes to the standard output and any problem to the error output (redirect them with `>` and `2>` in a script); nothing is ever shown in a box, so a scheduled run never waits for a click. A `down` alert still goes to the webhooks while it runs.

## Requirements

- Windows.
- The [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (the program is framework-dependent).

## Build

```sh
dotnet build -c Release
dotnet publish PingTool/PingTool.csproj -c Release -r win-x64 --self-contained false
```

The published folder holds `PingTool.exe` and the few files next to it (`PingTool.dll` and the `.json` files that describe it); copy the whole folder anywhere. On Linux or macOS the project can be *built* (not run) by adding `-p:EnableWindowsTargeting=true`.

## Versions

The version number lives in one place, `<Version>` in `PingTool/PingTool.csproj`, and is shown in the window title (`PingTool v1.7.2`). A build made with `-p:SourceRevisionId=<commit>` also carries the commit it came from (`1.7.2+077830b`), which shows in the file properties of `PingTool.exe`. Releases are tagged `vX.Y.Z`, and each tag gets a [GitHub Release](https://github.com/dealtime101/PingTool/releases) with the zip (`PingTool-X.Y.Z-win-x64.zip`) and its SHA-256, built by a GitHub Actions workflow (`.github/workflows/release.yml`) from the tagged commit.

## Things worth knowing

- **DNS probe**: it goes through the operating system's resolver, cache included, so a name looked up a moment ago answers in 0 ms. It catches a resolver that stopped answering, not a specific DNS server.
- **Web probe**: it sends a real `GET` (the body is not read) and does not follow redirects. A certificate that cannot be validated is a failure ("TLS").
- **Network path**: it uses ICMP with a growing TTL. Many routers do not answer such probes, so a silent hop does not prove a fault at that spot; routers also rate-limit these replies, so each hop gets 3 probes and is called silent only if all 3 went unanswered (the 3 leave together, so a silent hop costs one second: a path that is really dead costs about 3 seconds to trace during an incident, and up to 20 in the route window, which does not give up early). On a load-balanced path a distance can be answered by several routers: all those seen are listed ("10.0.0.1 (also 10.0.0.2)"), and a hop is reported as changed only when the routers seen now and when healthy have none in common. If the probe itself cannot be sent (no permission, ICMP blocked on this PC), the trace says so instead of blaming the network. For `tcp://` and `http(s)://` targets a firewall that drops ICMP leaves the trace silent. IPv6 paths have not been tried.
- **Error file**: an error nobody caught is written to `%APPDATA%\PingTool\crash.log` (the time, the version and the exception with its stack trace; about 1 MB, the previous 1 MB in `crash.log.1`). A series of identical errors is written once and then only counted. The file is the one to attach to a bug report: it is not sent anywhere, and the folder of your user profile is written as `%USERPROFILE%` in it, but read it before sharing it - an error message can quote a path or a name you typed.
- **Log size**: the log behind the CSV export and the session timeline keeps the latest 100 000 measurements (about 27 hours at one ping per second) and starts again at each **Start**. Once older measurements have been let go, an export warns that the file is incomplete (and from when it starts) and carries the same remark itself, as a line starting with `#` under the header (**Open a log** skips it), and the timeline says how many are missing; tick **Save the log to disk** before Start to keep everything.
- **Language**: the windows, their boxes, menus and tooltips, and the sentences about the measures (the line of figures, the legend and summary of the graph, the alerts, the incidents, the diagnosis of the targets, a route), the HTML reports and the last line of a run without a window follow the display language of Windows: French when it is French, English otherwise. The texts are in `Loc.cs`, `LocUi.cs` and `LocReport.cs`, one key each, an English and a French text; adding a language is one more column. In a diagnostic report the numbers and dates are written the same way in every language (decimal point, `2026-12-15 11:40:00 -05:00`). What stays in English on purpose: the CSV files, the status and the detail of a failure and the warning about a certificate (the same on every PC, so that a log can be searched), and the help and errors of the command line. The reasons given when an address, a profile name, a profiles file or the settings file is refused, and the help of the address box (`Loc` keys `pt.*`, `pr.*`, `px.*`, `st.*`, `dg.*` in `LocParse.cs`), follow the language like the rest.
- **Packet size** applies to ping only.
- **CSV**: a field that a spreadsheet would run as a formula (it starts with `=`, `+`, `-` or `@`, even after spaces or invisible characters) is prefixed with an apostrophe. A few other programs show that apostrophe.

## Project status

Early releases (1.x). The probes, statistics, alert logic, timeline, report and settings handling are covered by automated checks that are kept outside this repository; there is no test project in the repository yet.

## License

MIT. See [LICENSE.txt](LICENSE.txt).
