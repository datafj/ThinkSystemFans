# ThinkSystem Fans reference

A Windows x64 WPF monitor and experimental supervised fan controller for the Lenovo ST550. See the [quick start](../README.md) for launch and exit instructions.

## First run

- Double-click `scripts\Demo.cmd` for a simulated dashboard with an hour of history. This mode makes no hardware requests.
- Double-click `dist\ThinkSystemFans.exe` and approve the Windows administrator prompt. **A stable, cleanly exited session resumes adaptive control automatically**, including watchdog recovery. Otherwise the app starts read-only. To skip automatic control for one launch, use `& .\dist\ThinkSystemFans.exe --read-only`. Cancelling elevation leaves the app read-only with potentially limited sensor access. Demo mode and the service client never start fan control.
- Closing the window hides it in the tray and keeps control running. Click the tray temperature to reopen it. **Exit** ends monitoring and stops the watchdog without changing fan duty or requesting an XCC restart. **Manual duty can persist without supervision even as temperatures rise.** To request automatic cooling, use **Restore XCC automatic** before exiting.
- Check temperatures and fan feedback against XCC. Requested duty shows commands sent by this session. Read-only mode cannot establish who currently owns fan control.
- Select a row in Main, Drives or Fan feedback to graph that sensor. Select the last hour, 24 hours or the configured retention window in History. The dashboard remembers each temperature tab's selection during refreshes.
- Settings controls fan response, polling, recovery and history retention. Save settings writes `%LOCALAPPDATA%\ThinkSystemFans\adaptive.json`. The last successfully requested duty and its automatic startup eligibility are stored separately in `duty.json` in the same folder.
- Standalone monitoring writes daily JSON Lines logs under `%LOCALAPPDATA%\ThinkSystemFans\History`. The default sampling interval is 10 seconds. Slow hardware calls can extend it.

### Configurable intervals and steps

| Setting | Default | Range |
|---|---:|---:|
| Temperature polling | 10 s | 5–60 s |
| Watchdog timeout | 25 s | 15–180 s |
| Hot warning delay | 30 s | 5–300 s |
| Cooling reduction | 1% | 1–100% of full duty |
| Cooling margin | 2 °C | 0–10 °C |
| Warm confirmation time | 30 s | 0–300 s |
| Wait between increases | 180 s | 10–600 s |
| History retention | 7 days | 1–30 days |

Keep the watchdog timeout at least 10 seconds longer than the poll interval. Slower polling delays detection of temperature changes. Shortening history retention removes older daily files on the next write. The chart uses a rolling time window.

### Profiles and temperature colors

Open **Profiles** to edit CPU, DIMM, PCH, Ambient, Exhaust, SSD, HDD and GPU thresholds. Enter whole degrees Celsius from 1 to 125 with Warm below Hot. **Save profiles** writes the thresholds to the same `adaptive.json` as Settings, updates the dashboard immediately and applies them on the next control sample. **Reset defaults** stages the values below. **Discard changes** restores the saved values. Saving either page preserves unsaved edits on the other.

Cards and current readings use the Warm Temp and Hot Temp columns. Hover over a value for its status and thresholds. Values below Warm use teal, Warm uses red and Hot uses dark red. Gray means there is no valid reading or no assigned band, including unclassified drives.

The defaults below are suggested warnings. Check them against the specifications for your devices. Adaptive control uses the dashboard thresholds except for Exhaust, which affects display colors only.

| Sensor | Warm from | Hot from | Reference for the recommendation |
|---|---:|---:|---|
| CPU | 65 °C | 75 °C | [Xeon Silver 4208](https://www.intel.com/content/www/us/en/products/sku/193390/intel-xeon-silver-4208-processor-11m-cache-2-10-ghz/specifications.html) specifies a 78 °C case temperature. Sensor location can differ. |
| DIMM | 70 °C | 80 °C | [Micron DDR4 RDIMM](https://datasheet.datasheetarchive.com/originals/dk/DKDS-31/603798.pdf#page=17) normal range up to 85 °C |
| PCH | 65 °C | 75 °C | [Intel C620 sensor-based control targets](https://www.intel.com/content/dam/www/public/us/en/documents/guides/c620-series-chipset-thermal-guide.pdf#page=12) |
| Exhaust | 45 °C | 65 °C | Display preferences only |
| HDD | 45 °C | 55 °C | [Seagate Exos X22](https://www.seagate.com/content/dam/seagate/migrated-assets/www-content/product-content/enterprise-hdd-fam/exos-x22-channel/en-us/docs/203811900a.pdf#page=28) operating range up to 60 °C |
| SSD | 60 °C | 70 °C | [Micron client NVMe example](https://sg.micron.com/content/dam/micron/global/public/products/data-sheet/ssd/2500-nvme-ssd-tech-prod-spec.pdf#page=6) |
| GPU | 75 °C | 85 °C | [NVIDIA thermal specifications example](https://www.nvidia.com/content/dam/en-zz/Solutions/design-visualization/solutions/resources/documents1/PB-08118-001_v03_TeslaM10-Product-Brief_12-16.pdf#page=10). Actual limits vary by GPU. |
| Ambient inlet | 28 °C | 35 °C | [ASHRAE air cooling guidance](https://ashrae.org/file%20library/technical%20resources/bookstore/supplemental%20files/therm-gdlns-5th-r-e-refcard.pdf#page=2) recommends up to 27 °C and lists 35 °C for the A2 upper bound before altitude adjustments. |

### One-shot diagnostics

Make sure no other fan controller or firmware update is running. From the project folder, run these PowerShell commands to collect a read-only sensor report and display it.

```powershell
& .\dist\ThinkSystemFans.exe --check-sensors | Out-Null
Get-Content .\artifacts\sensors.json
```

The monitor matches XCC sensor labels to Windows processor socket designations and physical memory slot labels. It skips empty CPU and DIMM positions, including gaps between installed modules. An installed device with a missing or failed sensor stays visible with a warning. If Windows cannot identify all positions in a group, the monitor retains that group's XCC records. CPU sockets, DIMM slots and XCC fan records are discovered when monitoring or a control session starts. Restart the monitor after changing processors, memory or fans. Verify that all installed fans appear in Fan feedback, since a fan omitted entirely from XCC records cannot be detected by its tachometer.

Each poll checks Windows for NVIDIA display and 3D controllers. If present, the app reads temperatures using the System32 nvidia-smi utility. An inventory error or a mismatch between detected GPUs and reported temperatures blocks control. Other GPU vendors do not have a dedicated Windows temperature probe.

### Drive temperatures

The app excludes drives that Windows identifies as USB before checking temperatures. They do not appear on the Drives tab or in new history samples, and they do not participate in adaptive control.

Starting adaptive control requires complete drive readings. During control, the app waits up to 3.5 seconds for a drive scan and discards late results. It continues checking server temperatures and fan feedback while storage is unavailable.

If the inventory query fails or a drive temperature is missing, **Sensor retry** prevents speed reductions. Warm and Hot readings still take effect. After 60 seconds of incomplete readings, **Sensor fallback** requests 100% and stays in adaptive control. A storage timeout alone does not restart XCC. Once readings return, the full cooling interval must pass before speed can decrease.

Hottest SSD and Hottest HDD show the highest current valid reading, its Windows device ID and the number reporting out of the number detected. Hover over a drive row for the model and any error. Windows supplies the media type. Unclassified physical drives appear as Drive in the table and history and do not affect either card.

The monitor excludes Windows virtual, file-backed virtual and Storage Spaces disks before polling. It also recognizes the ThinkSystem M.2 VD model presented as SATA. These virtual volumes do not enter the dashboard, new history or fan checks. Temperatures of physical members hidden by a RAID controller remain unknown. Physical disks on a RAID bus stay in the list even when their temperature is unavailable.

The app polls up to three disks concurrently. Each disk gets a temperature check regardless of its position in the Windows inventory. The app queries Windows device temperature descriptors first. With administrator privileges it then tries read-only SMART attribute 194 through SCSI pass-through for matching ATA HDDs, followed by Windows storage reliability counters if needed. A controller may withhold readings or expose only a virtual disk. A dash indicates that no valid reading is available. SSD and HDD readings have separate Warm and Hot thresholds. A missing temperature on an enumerated non-USB drive blocks activation. Verify physical coverage separately.

For a drive-only diagnostic run `& .\dist\ThinkSystemFans.exe --check-drives | Out-Null` in PowerShell and inspect `artifacts\drives.json`. This command does not contact XCC.

## Supervised control

**Experimental. Live writes, watchdog recovery and actual cooling have not been validated on the server.** Never run unattended, alongside another controller, during firmware maintenance or when interruption of XCC is unacceptable. A persistent manual override can survive process exit. A Windows watchdog cannot protect against a frozen OS, power transitions, a blocked IPMI provider or simultaneous process failure.

The elevated standalone app reads the Lenovo model from Windows and the controller firmware revision from IPMI. The header displays both. The Lenovo override command is unchanged. Confirm it is supported on the detected model and firmware before manual activation. Detection alone cannot establish compatibility. Automatic startup requires the model and firmware from the last stable session. Legacy duty files are recognized on the original ThinkSystem ST550 with XCC 10.40. The app cross-checks identified sockets and slots against Windows processor and memory counts. It requires a temperature for every installed CPU and DIMM, Ambient and PCH temperatures, system fan feedback and valid readings from every reported tachometer. The counts and slot numbers can vary. Duplicate labels, unconfirmed slots, missing readings and failed recognized sensors block activation.

### Adaptive response

Manual activation requires confirmation for fan commands and XCC recovery. Normal elevated launches resume without a second confirmation when the last two control samples were at the same duty, between half and one and a half polling intervals apart, both Stable or Minimum, and the watchdog acknowledged a clean Exit within the watchdog timeout after the last sample. The first upgrade can use matching standalone history when there is no duty file. An explicit restore, fault or crash during control prevents automatic resumption. The last successfully requested duty remains available for manual activation.

Automatic startup runs the same hardware, sensor and watchdog checks before issuing fan commands. Check cooling coverage first. An installed device missing entirely from telemetry can go undetected. The controller checks every sample, including while it waits between duty changes.

Use **Settings** during control to edit the response. Click a slider track, drag its handle or use the arrow keys. **Save settings** applies changes on the next reading without resetting the Hot timer. Raising the minimum above the current duty raises the next request. Lowering it allows gradual reductions.

- Start at the higher of the last saved duty and the configured minimum (0–100%, default 20%). With no valid save, manual activation starts at the minimum. Hot always takes priority. **Requests below 20% are unverified on this server. Fans may stall or stop.** A fan fault during control requests 100% and displays a warning.
- **Warm** increases duty by five points by default, capped at 100%. The same sensor must stay Warm for 30 seconds, and 180 seconds must have passed since startup or the last duty change. These timers run concurrently. Each sensor has its own confirmation timer. A reading below Warm clears it. Set Warm confirmation time to zero to skip confirmation. On upgrade, the old 60-second default becomes 180 seconds. Other saved waits are preserved.
- **Hot** immediately requests 100%, overriding all delays. If readings remain Hot for the Hot warning delay (default 30 seconds), the dashboard shows a warning and the app sends a tray notification. Fans remain at 100% while Hot. A sample with no Hot readings clears this timer.
- **Cooling margin** sets how far below Warm each control temperature must stay before the fans slow down. With Warm at 40 °C and a 2 °C margin, 39 °C holds the current duty and 38 °C or lower counts toward cooling. All sensors with control thresholds must meet their own targets for the cool time (default five minutes). Each normal reduction restarts the timer. A sampling gap over one and a half polling intervals resets both cooling and Warm confirmation.
- **Recovering** remembers the duty before Hot for this control session. After the full cool time, duty drops by 5 percentage points, then by another 5 each minute while temperatures stay cool. An interruption restarts the cool time. Another Hot reading immediately requests 100% without replacing the original target. Recovery stops at the higher of the previous duty and the configured minimum. Normal reductions wait a full cool interval after that.
- Exhaust is shown on the dashboard and recorded in history. Its value, availability and presence have no effect on adaptive control. Unclassified non-USB drives count as Hot at 48 °C.
- Each poll re-enumerates physical disks and NVIDIA GPUs. When those lists change, valid readings are checked against their usual thresholds before control continues. The cool-down interval starts over. A Hot reading still takes immediate priority. Missing GPU temperatures follow the same 60-second rule as missing drive readings. A missing board temperature prevents reductions and prompts a retry within five seconds. Two consecutive incomplete board readings, lost required sensors or invalid fan feedback request 100% while monitoring continues.

The dashboard and sample log identify the sensor behind a Warm or Hot decision. The controller starts each session with fresh timers.

During control, a failed monitoring cycle or a sample older than 18 seconds requests 100% and a fresh measurement on the next poll. A dashboard freeze alone does not trigger recovery.

The watchdog must report ready first. The only automatic XCC restart triggers are an unexpected app process exit, a watchdog timeout (default 25 seconds) and three consecutive failed attempts to write fan duty. The controller waits half a second between attempts. Confirming **Restore XCC automatic** also requests a cold restart. This can disconnect its console. The restore button works only for this app's active session. A normal **Exit** waits for the watchdog to acknowledge shutdown. It cannot cancel recovery already underway. **Verify automatic fan behavior independently**, including after a reported successful request. If a restart is unconfirmed, check cooling immediately. Never assume the override was cleared.

## Optional read-only Windows service

Installation is opt-in. Exit the desktop app and stop any other controller first. Inspect the published files before installing. Run `scripts\Install-Monitor.ps1` from an elevated PowerShell prompt. It copies the self-contained build to a fresh Program Files directory and registers the monitor for automatic startup under LocalSystem. Run this command as an ordinary user to see the dashboard.

```powershell
& "$env:ProgramFiles\ThinkSystemFans\ThinkSystemFans.exe" --client
```

The installer copies the current monitoring intervals and history retention into the service’s own `monitor.json` if settings exist. Later changes in the dashboard affect the desktop app. To change service polling or retention after installation, edit that file as administrator and restart the service. The service writes its own History folder beside the installed executable and sends live snapshots through a local, output-only named pipe. The client loads service history at startup. **Exit** in the client asks Windows to stop the monitor service and may require administrator approval. To resume monitoring, run `Start-Service ThinkSystemFans` as administrator. Manual control requires stopping the service and launching the standalone app. To unregister the service from elevated PowerShell, run `Stop-Service ThinkSystemFans` then `sc.exe delete ThinkSystemFans`. The installed files and history remain for inspection.

## Build and offline tests

Run the commands below from the repository root. The project file stays there so you can use standard `dotnet` commands.

| Folder | Contents |
|---|---|
| `src/` | App startup, fan control, hardware access, storage, Windows service and dashboard |
| `tests/` | Offline tests compiled into the app for `--self-test` |
| `assets/` | Application icon |
| `scripts/` | Demo launcher and optional service installer |
| `docs/` | Reference guide and README screenshot |
| `artifacts/` | Local build files, diagnostic reports and test previews |
| `dist/` | Published app and runtime files |

Use the .NET 10 SDK on Windows x64. NuGet restores Microsoft.Management.Infrastructure for local CIM requests, System.Management for hardware inventory and storage, System.ServiceProcess.ServiceController and runtime packs. The UI uses built-in WPF controls and charts drawn with WPF geometry.

```powershell
.\Build.cmd
& .\dist\ThinkSystemFans.exe --self-test | Out-Null
Get-Content .\artifacts\test-result.txt
```

The offline suite checks decoding, adaptive response, settings validation, history selection, multiple CPUs, fan and sensor failures, step-down behavior, a separate mock watchdog process and a rendered dashboard. It writes previews and `test-result.txt` under `artifacts\` in the working directory. It does not exercise WMI, service installation or XCC recovery.

## Sharing the source

Share the repository link or a source archive of the committed files. Keep `artifacts\`, `dist\`, hardware reports, history and local settings private. Each user builds the app locally with `Build.cmd`.
