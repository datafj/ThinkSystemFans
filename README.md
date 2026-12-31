# ThinkSystem Fans

Monitor temperatures and adaptively control fan speed on a Lenovo ThinkSystem machine running Windows x64.

![Dashboard with simulated readings](docs/preview.png)

[Detailed guide, diagnostics, service setup, and build instructions](docs/REFERENCE.md)

## Get started

ThinkSystem Fans is distributed as source code only.

1. Install the [.NET 10 SDK for Windows x64](https://dotnet.microsoft.com/download/dotnet/10.0).
2. Download and extract the source ZIP or clone the repository.
3. Double-click `Build.cmd` in the project folder. The first build downloads dependencies.
4. Open `dist\ThinkSystemFans.exe` and approve the administrator prompt.

On **Dashboard**, select a sensor or fan to see its history. Use **Profiles** to set Warm and Hot temperatures and **Settings** to adjust fan speeds, timing, and history retention.

## Adaptive fan control

This app automatically adjusts fan speed based on temperature readings.

> **A note on cooling**
>
> Raw IPMI fan commands may behave differently across servers and firmware versions. If temperatures keep rising unexpectedly, select **Restore XCC automatic** to restart XCC and check that automatic fan control resumes. If cooling remains inadequate, shut down the server. Verify cooling when you power back on.

- Fans slow down gradually once all control temperatures stay at least **2°C below Warm** by default. Closer to Warm, the fans hold their speed.
- By default, one sensor must stay **Warm** for 30 seconds before fans speed up. The app waits at least 180 seconds between increases.
- **Hot** temperatures immediately request 100% fan speed. If temperatures stay Hot for 30 seconds by default, the app displays a warning and keeps fans at 100%.
- After a Hot event, the app waits for the configured cool time, then reduces duty by 5 percentage points per minute toward the previous speed. Normal reductions resume from there.
- If drive or GPU temperatures become unavailable, fans can speed up but cannot slow down. After 60 seconds the app requests 100% until readings return.
- During adaptive control, the app requests an automatic XCC restart only if the app process exits unexpectedly, the watchdog times out, or three consecutive fan-speed commands fail.

## Closing the app

- **×** hides the window. The app keeps running in the system tray.
- **Exit** stops monitoring and fan control. **Fans may stay at the last manual speed even as temperatures rise.**
- To return control to the server, choose **Restore XCC automatic** before exiting. This requests an XCC restart. Verify that automatic cooling resumes.

## License

[MIT License](LICENSE) © 2026 Feng Jiang
